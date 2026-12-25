using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClientTune.Core;

namespace ClientTune.Infrastructure;

public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly string _path;
    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public JsonSettingsStore(string? path = null) => _path = path ?? AppPaths.SettingsFile;

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings();
            string json = File.ReadAllText(_path, Encoding.UTF8);
            return JsonSerializer.Deserialize<AppSettings>(json, Opts) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new AppSettings(); }
    }

    public void Save(AppSettings settings)
    {
        string? dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Opts), new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            throw;
        }
    }
}

/// <summary>本地滚动日志：仅记录阶段、条目 Id、结果与错误码；不记录文件内容、账号信息，不写入游戏目录。</summary>
public sealed class FileOperationLog : IOperationLog
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly string _path;
    private readonly object _gate = new();
    private bool _directoryReady;
    private const long MaxBytes = 2 * 1024 * 1024;

    /// <summary>可在设置页运行时开关；关闭后不再写入。</summary>
    public bool Enabled { get; set; }

    public FileOperationLog(string? path = null, bool enabled = true)
    {
        _path = path ?? AppPaths.LogFile;
        Enabled = enabled;
    }

    public void Info(string stage, string message, string? itemId = null) => Write("INFO", stage, message, itemId, null);

    public void Error(string stage, string message, string? itemId = null, string? errorCode = null) => Write("ERROR", stage, message, itemId, errorCode);

    private void Write(string level, string stage, string message, string? itemId, string? errorCode)
    {
        if (!Enabled) return;
        // 单行结构化记录：异常中的换行折叠为空格，保证轮转日志可被本地诊断逐行解析。
        string safeMessage = message.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        string safeItem = (itemId ?? "-").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] stage={stage} item={safeItem} code={(errorCode ?? "-")} {safeMessage}";
        lock (_gate)
        {
            AppendLine(line);
        }
    }

    /// <summary>调用方已持有 _gate。目录只确保一次；若运行中被外部删除，捕获后重置标记并重试一次。</summary>
    private void AppendLine(string line)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !_directoryReady)
                {
                    Directory.CreateDirectory(dir);
                    _directoryReady = true;
                }
                var fi = new FileInfo(_path);
                if (fi.Exists && fi.Length > MaxBytes)
                {
                    string old = _path + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(_path, old);
                }
                File.AppendAllText(_path, line + Environment.NewLine, Utf8NoBom);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 日志失败不得影响业务；首次失败可能是目录被外部移除，重置标记后重试一次。
                if (!_directoryReady || attempt == 1) return;
                _directoryReady = false;
            }
        }
    }

    /// <summary>仅清除本实例写出的当前日志与上一份轮转日志；与 Write 共用同一把锁。保留日志开关，清理本身不追加记录。</summary>
    public AppRecordCleanupResult ClearLogFiles()
    {
        lock (_gate)
        {
            var result = new CleanupAccumulator();
            result.TryDeleteFile(_path + ".1");
            result.TryDeleteFile(_path);
            return result.ToResult();
        }
    }
}

/// <summary>隔离区位置策略：用户指定 → 程序所在目录下的默认文件夹 → %LOCALAPPDATA% 回退。仅在真正执行写操作时探测可写性。</summary>
public sealed class QuarantineLocator
{
    private readonly WindowsEnvironment _env = new();

    public string LocalDefault => AppPaths.LocalQuarantineDefault;

    /// <summary>默认保存位置：程序所在目录（exe 所在文件夹）下的 ClientTune-Quarantine，不跟随游戏盘符。</summary>
    public string ProgramDirectoryCandidate() => AppPaths.ProgramQuarantineDefault;

    /// <summary>旧方法名保留为兼容别名；自 0.1.0 起默认位置为程序所在目录，不再使用游戏同卷盘符根目录。</summary>
    public string SameVolumeCandidate(string gameRoot) => ProgramDirectoryCandidate();

    /// <summary>只用于展示/预演：不创建目录、不探测写入。</summary>
    public string ResolveForDisplay(string gameRoot, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.QuarantineDirectory) && TryNormalize(settings.QuarantineDirectory, out string custom)) return custom;
        return ProgramDirectoryCandidate();
    }

    /// <summary>执行时使用：按顺序探测可写性，返回实际使用的隔离区根。</summary>
    public string ResolveForExecution(string gameRoot, AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.QuarantineDirectory) && TryNormalize(settings.QuarantineDirectory, out string custom))
        {
            if (IsUsable(custom)) return custom;
            if (LooksLikeReparse(custom)) throw new IOException("自定义隔离区是重解析点，无法使用：" + custom);
        }
        string preferred = ProgramDirectoryCandidate();
        if (!string.Equals(preferred, LocalDefault, StringComparison.OrdinalIgnoreCase) && !LooksLikeReparse(preferred) && IsUsable(preferred)) return preferred;
        string local = LocalDefault;
        if (IsUsable(local)) return local;
        throw new IOException("隔离区不可写：已尝试程序目录（" + preferred + "）和本地应用数据目录（" + local + "）。若程序位于 Program Files 等受保护位置，请以管理员身份运行，或指定可写的自定义位置。");
    }

    private static bool TryNormalize(string raw, out string normalized)
    {
        normalized = string.Empty;
        try
        {
            if (raw.Split('\\', '/').Any(s => s == "..")) return false;
            if (raw.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            string full = Path.GetFullPath(raw.Trim()).TrimEnd('\\');
            if (string.Equals(full, Path.GetPathRoot(full)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
            normalized = full;
            return true;
        }
        catch (Exception) { return false; }
    }

    private static bool LooksLikeReparse(string path)
    {
        try
        {
            for (string? cur = path; !string.IsNullOrEmpty(cur); cur = Path.GetDirectoryName(cur))
            {
                if (Directory.Exists(cur) && (File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) return true;
            }
        }
        catch (Exception) { }
        return false;
    }

    private static bool IsUsable(string dir)
    {
        try
        {
            if (File.Exists(dir)) return false;
            Directory.CreateDirectory(dir);
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
            string probe = Path.Combine(dir, ".write-probe-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { fs.WriteByte(0); }
            }
            finally
            {
                try { if (File.Exists(probe)) File.Delete(probe); } catch (Exception) { }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { return false; }
    }

    /// <summary>恢复时定位可能包含会话的隔离区根（用户指定、当前程序目录默认、旧版各固定盘根目录候选、本地默认）。旧候选仅用于找回历史文件，不再作为新清理保存位置。</summary>
    public IReadOnlyList<string> EnumerateKnownRoots(AppSettings settings, string? lastRoot)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.QuarantineDirectory) && TryNormalize(settings.QuarantineDirectory, out string custom)) roots.Add(custom);
        roots.Add(ProgramDirectoryCandidate());
        // 旧版默认保管目录仅用于找回历史文件；新清理只写入 ClientTune-Quarantine。
        roots.Add(AppPaths.LegacyProgramQuarantineDefault);
        var drives = new List<string>();
        if (!string.IsNullOrEmpty(lastRoot)) { string? d = Path.GetPathRoot(lastRoot); if (!string.IsNullOrEmpty(d)) drives.Add(d); }
        try { foreach (var di in DriveInfo.GetDrives()) { if (di.DriveType == DriveType.Fixed && di.IsReady) drives.Add(di.RootDirectory.FullName); } } catch (Exception) { }
        foreach (var d in drives.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string cand = Path.Combine(d, "LoL-Component-Trimmer-Quarantine");
            if (!roots.Contains(cand, StringComparer.OrdinalIgnoreCase)) roots.Add(cand);
        }
        roots.Add(LocalDefault);
        roots.Add(AppPaths.LegacyLocalQuarantineDefault);
        return roots.Where(r => Directory.Exists(Path.Combine(r, "sessions"))).ToList();
    }
}

