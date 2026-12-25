using System.Security;

namespace ClientTune.Infrastructure;

/// <summary>清理某个程序生成物失败的原因；路径仅用于本机提示，不写入日志。</summary>
public sealed record CleanupIssue(string Path, string Message);

/// <summary>清理日志与记录缓存的结果：只统计本次实际删除的文件，未改动或未找到的不计入。</summary>
public sealed record AppRecordCleanupResult(int RemovedFiles, long RemovedBytes, IReadOnlyList<string> RemovedPaths, IReadOnlyList<CleanupIssue> Issues)
{
    public bool HasFailures => Issues.Count > 0;
    public bool RemovedAnything => RemovedFiles > 0;
}

internal sealed class CleanupAccumulator
{
    public int Files { get; private set; }
    public long Bytes { get; private set; }
    public List<string> Paths { get; } = new();
    public List<CleanupIssue> Issues { get; } = new();

    public void Absorb(AppRecordCleanupResult result)
    {
        Files += result.RemovedFiles;
        Bytes += result.RemovedBytes;
        Paths.AddRange(result.RemovedPaths);
        Issues.AddRange(result.Issues);
    }

    public AppRecordCleanupResult ToResult() => new(Files, Bytes, Paths.ToArray(), Issues.ToArray());

    /// <summary>只删除精确命名的程序文件；不存在不算失败，被占用、只读或权限不足时记录并继续处理其余目标。</summary>
    public void TryDeleteFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return;
            long bytes = file.Length;
            file.Delete();
            Files++;
            Bytes += bytes;
            Paths.Add(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Issues.Add(new CleanupIssue(path, ex.Message));
        }
    }
}

/// <summary>仅清理 ClientTune 生成的本地日志与记录缓存：操作日志及轮转、诊断报告、最近执行报告、旧版本遗留的操作历史。采用固定文件名/报告命名模式的白名单；保留 settings.json、隔离区（Quarantine）、自定义保管位置、游戏文件及未知文件。不递归进入未知目录；诊断目录为重解析点时跳过；活动日志通过与 FileOperationLog 相同的写入锁清除，避免写回已删除文件。</summary>
public sealed class AppRecordCleaner
{
    private static readonly string[] ReportPatterns = { "ClientTune-diagnostics-*.txt", "LoL-Component-Trimmer-diagnostics-*.txt" };
    private static readonly string[] RecordTempPatterns = { "last-report.json.tmp-*", "history.json.tmp-*" };
    private readonly FileOperationLog _log;

    public AppRecordCleaner(FileOperationLog log) => _log = log;

    /// <summary>清理当前数据目录、当前活动日志/诊断目录，以及同一父目录下旧品牌数据目录中的已知生成物。</summary>
    public AppRecordCleanupResult Clean(string dataDirectory, string logFilePath, string diagnosticsDirectory)
    {
        var result = new CleanupAccumulator();
        string dataRoot = FullPath(dataDirectory);
        string diagnosticsRoot = FullPath(diagnosticsDirectory);
        string? logDirectory = Path.GetDirectoryName(logFilePath);
        string logRoot = string.IsNullOrWhiteSpace(logDirectory) ? dataRoot : FullPath(logDirectory);

        CleanRootRecords(dataRoot, result);
        if (IsDedicatedDirectory(diagnosticsRoot, dataRoot)) CleanDiagnosticReports(diagnosticsRoot, result);
        else result.Issues.Add(new CleanupIssue(diagnosticsRoot, "诊断报告目录不在本程序专用目录范围内，已跳过。"));

        // 仅当当前目录确实名为 ClientTune 时才查找同级旧品牌目录，避免测试或自定义目录误触其他位置。
        if (string.Equals(Path.GetFileName(dataRoot), AppPaths.LocalRootName, StringComparison.OrdinalIgnoreCase))
        {
            string? parent = Path.GetDirectoryName(dataRoot);
            if (!string.IsNullOrEmpty(parent))
            {
                string legacyRoot = Path.Combine(parent, AppPaths.LegacyLocalRootName);
                if (Directory.Exists(legacyRoot)) CleanLegacyRoot(legacyRoot, result);
            }
        }

        // 活动日志最后清：即使其他线程刚写入一条，也会在获取同一把锁后被本次清除覆盖，不留下半清状态。
        result.Absorb(_log.ClearLogFiles());
        TryRemoveEmptyDirectory(logRoot);
        return result.ToResult();
    }

    private static string FullPath(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full) ?? string.Empty;
        return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    /// <summary>报告目录必须独立于盘符根与数据根，且不包含数据根，防止错误注入导致按目录误删设置或隔离区。</summary>
    private static bool IsDedicatedDirectory(string directory, string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(dataRoot)) return false;
        string root = Path.GetPathRoot(directory) ?? string.Empty;
        if (string.Equals(directory, root, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(directory, dataRoot, StringComparison.OrdinalIgnoreCase)) return false;
        string prefix = directory + Path.DirectorySeparatorChar;
        return !dataRoot.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void CleanRootRecords(string root, CleanupAccumulator result)
    {
        if (!Directory.Exists(root)) return;
        foreach (string name in new[] { "last-report.json", "history.json" }) result.TryDeleteFile(Path.Combine(root, name));
        foreach (string pattern in RecordTempPatterns) DeleteMatchingFiles(root, pattern, result);
    }

    private static void CleanLegacyRoot(string root, CleanupAccumulator result)
    {
        CleanRootRecords(root, result);
        string logs = Path.Combine(root, "logs");
        result.TryDeleteFile(Path.Combine(logs, "app.log.1"));
        result.TryDeleteFile(Path.Combine(logs, "app.log"));
        TryRemoveEmptyDirectory(logs);
        string diagnostics = Path.Combine(root, "diagnostics");
        if (IsDedicatedDirectory(diagnostics, root)) CleanDiagnosticReports(diagnostics, result);
    }

    private static void CleanDiagnosticReports(string directory, CleanupAccumulator result)
    {
        if (!Directory.Exists(directory)) return;
        if (IsReparsePoint(directory)) { result.Issues.Add(new CleanupIssue(directory, "诊断报告目录是重解析点，已跳过。")); return; }
        foreach (string pattern in ReportPatterns) DeleteMatchingFiles(directory, pattern, result);
        TryRemoveEmptyDirectory(directory);
    }

    private static void DeleteMatchingFiles(string directory, string pattern, CleanupAccumulator result)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)) result.TryDeleteFile(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            result.Issues.Add(new CleanupIssue(Path.Combine(directory, pattern), ex.Message));
        }
    }

    private static bool IsReparsePoint(string directory)
    {
        try { return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { return true; }
    }

    private static void TryRemoveEmptyDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !IsReparsePoint(directory)) Directory.Delete(directory, recursive: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException) { /* 只顺手移除空目录；数据文件已删，不把空目录残留视作记录残留。 */ }
    }
}
