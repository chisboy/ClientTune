using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ClientTune.Core;

namespace ClientTune.Infrastructure;

/// <summary>一条已解析的本地操作日志，仅含阶段、级别、条目 Id、错误码与消息，不含文件内容。</summary>
public sealed record OperationLogEntry(DateTimeOffset Timestamp, string Level, string Stage, string Item, string Code, string Message);

/// <summary>日志快照：统计涵盖当前文件与上一份轮转文件，Recent 为最近的若干条（旧→新）。</summary>
public sealed record OperationLogSnapshot(string Path, long TotalBytes, int TotalEntries, int InfoCount, int ErrorCount, DateTimeOffset? LastAt, IReadOnlyList<OperationLogEntry> Recent, string? ReadError)
{
    public bool HasEntries => TotalEntries > 0;
}

/// <summary>导出本地诊断报告时由界面提供的上下文；不联网、不上传。</summary>
public sealed record DiagnosticReportContext(string ProgramName, string Version, bool IsElevated, string? OverviewText = null, string? DataDirectory = null);

/// <summary>本地记录与排查：只读解析 FileOperationLog 写出的文本（含 .1 轮转日志），供设置页筛选与本机诊断报告使用。以共享模式读取，不阻止正在运行的操作写日志；本读取器永不清除或修改日志，显式清理由 AppRecordCleaner 与 FileOperationLog.ClearLogFiles 负责。</summary>
public static class OperationLogDiagnostics
{
    private static readonly Regex LinePattern = new(@"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[(?<level>[A-Z]+)\] stage=(?<stage>\S+) item=(?<item>.*?) code=(?<code>\S+) (?<message>.*)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] TimestampFormats = { "yyyy-MM-dd HH:mm:ss.fff zzz", "yyyy-MM-dd HH:mm:ss.fff zz", "yyyy-MM-dd HH:mm:ss.fff" };

    public static OperationLogSnapshot Read(string? path = null, int maxRecent = 200)
    {
        string actual = path ?? AppPaths.LogFile;
        var recent = new Queue<OperationLogEntry>();
        long totalBytes = 0;
        int total = 0, info = 0, error = 0;
        DateTimeOffset? last = null;
        string? readError = null;
        foreach (string file in new[] { actual + ".1", actual })
        {
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists) continue;
                totalBytes += fi.Length;
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                while (reader.ReadLine() is { } line)
                {
                    var m = LinePattern.Match(line);
                    if (!m.Success || !DateTimeOffset.TryParseExact(m.Groups["ts"].Value, TimestampFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)) continue;
                    string level = m.Groups["level"].Value;
                    var entry = new OperationLogEntry(at, level, m.Groups["stage"].Value, m.Groups["item"].Value, m.Groups["code"].Value, m.Groups["message"].Value);
                    total++;
                    if (level == "ERROR") error++; else info++;
                    if (last == null || at > last.Value) last = at;
                    if (maxRecent <= 0) continue;
                    recent.Enqueue(entry);
                    while (recent.Count > maxRecent) recent.Dequeue();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                readError = ex.Message;
            }
        }
        return new OperationLogSnapshot(actual, totalBytes, total, info, error, last, recent.ToList(), readError);
    }

    /// <summary>生成纯文本自检摘要：程序、系统、权限、目录、概览、日志统计、最近错误与记录；仅保存到调用方指定的本机目录。</summary>
    public static string ExportReport(DiagnosticReportContext context, OperationLogSnapshot snapshot, string? diagnosticsDirectory = null, DateTimeOffset? now = null)
    {
        DateTimeOffset at = now ?? DateTimeOffset.Now;
        string dir = diagnosticsDirectory ?? AppPaths.DiagnosticsDirectory;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{SanitizeFileName(context.ProgramName)}-diagnostics-{at:yyyyMMdd-HHmmss-fff}.txt");
        File.WriteAllText(path, BuildReport(context, snapshot, at), new UTF8Encoding(false));
        return path;
    }

    public static string BuildReport(DiagnosticReportContext context, OperationLogSnapshot snapshot, DateTimeOffset at)
    {
        var sb = new StringBuilder();
        sb.AppendLine(context.ProgramName + " 本地诊断报告");
        sb.AppendLine("生成时间：" + at.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        sb.AppendLine("程序版本：" + context.ProgramName + " " + context.Version);
        sb.AppendLine("运行环境：" + RuntimeInformation.OSDescription + " · " + RuntimeInformation.ProcessArchitecture + " · " + RuntimeInformation.FrameworkDescription);
        sb.AppendLine("当前权限：" + (context.IsElevated ? "已提升（管理员）" : "普通用户"));
        if (!string.IsNullOrWhiteSpace(context.OverviewText)) sb.AppendLine("概览：" + context.OverviewText.Replace("\r", " ").Replace("\n", " "));
        sb.AppendLine("数据目录：" + (context.DataDirectory ?? AppPaths.LocalRoot));
        sb.AppendLine("日志文件：" + snapshot.Path);
        sb.AppendLine("日志大小：" + snapshot.TotalBytes + " 字节（含上一份轮转日志）");
        sb.AppendLine("日志统计：" + snapshot.TotalEntries + " 条，其中信息 " + snapshot.InfoCount + " 条、错误 " + snapshot.ErrorCount + " 条");
        sb.AppendLine("最后记录：" + (snapshot.LastAt?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) ?? "暂无"));
        if (!string.IsNullOrWhiteSpace(snapshot.ReadError)) sb.AppendLine("日志读取提示：" + snapshot.ReadError);
        sb.AppendLine("说明：本报告仅在本机生成，不含文件内容或登录凭据，不会上传。");
        sb.AppendLine();
        sb.AppendLine("==== 最近错误（最多 20 条，新的在前） ====");
        var errors = snapshot.Recent.Where(e => e.Level == "ERROR").Reverse().Take(20).ToList();
        if (errors.Count == 0) sb.AppendLine("（无错误记录）");
        foreach (var e in errors) sb.AppendLine(Format(e));
        sb.AppendLine();
        sb.AppendLine("==== 最近操作记录（最多 80 条，新的在前） ====");
        var rows = snapshot.Recent.Reverse().Take(80).ToList();
        if (rows.Count == 0) sb.AppendLine("（暂无记录；请开启本地日志并执行操作后重试）");
        foreach (var e in rows) sb.AppendLine(Format(e));
        return sb.ToString();
    }

    private static string Format(OperationLogEntry e)
        => e.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture) + " [" + e.Level + "] " + e.Stage + " · " + e.Message + (e.Item != "-" ? "（条目：" + e.Item + "）" : string.Empty) + (e.Code != "-" ? " [" + e.Code + "]" : string.Empty);

    private static string SanitizeFileName(string value)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
        return string.IsNullOrWhiteSpace(value) ? "ClientTune" : value.Trim();
    }
}
