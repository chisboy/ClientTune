using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClientTune.Core;

/// <summary>隔离区：会话目录 + manifest.json + payload；单写者互斥量；恢复时校验 SHA-256 且不覆盖；清除是唯一永久删除入口。</summary>
public sealed class QuarantineStore : IQuarantineStore
{
    public const int CurrentSchemaVersion = 1;
    public const long MaxManifestBytes = 64L * 1024 * 1024;
    public const string DefaultLockName = @"Global\ClientTune.Quarantine";

    internal static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions JsonOpts = ManifestJsonOptions;

    private static readonly char[] InvalidRelativePathChars = { '\0', '*', '?' };
    private static readonly Regex Sha256Pattern = new("^[0-9a-f]{64}$", RegexOptions.Compiled);
    private static readonly Regex SessionIdPattern = new("^[A-Za-z0-9._-]+$", RegexOptions.Compiled);

    private readonly IPathPolicy _policy;
    private readonly TimeProvider _time;
    private readonly string _lockName;
    private readonly Func<string, bool>? _rootValidator;

    public string RootPath { get; }

    public QuarantineStore(string rootPath, IPathPolicy policy, TimeProvider? time = null, string? lockName = null, Func<string, bool>? rootValidator = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("隔离区路径不能为空", nameof(rootPath));
        string full = Path.GetFullPath(rootPath.Trim().Trim('"')).TrimEnd('\\');
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new ArgumentException("隔离区不能位于 UNC 路径", nameof(rootPath));
        string? driveRoot = Path.GetPathRoot(full);
        if (string.Equals(full, driveRoot?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("隔离区不能是盘符根", nameof(rootPath));
        if (full.Split('\\', '/').Any(s => s == "..")) throw new ArgumentException("隔离区路径不能包含 ..", nameof(rootPath));
        RootPath = full;
        _policy = policy;
        _time = time ?? TimeProvider.System;
        _lockName = lockName ?? DefaultLockName;
        // 默认使用四重硬特征校验作为恢复前的根验证器；调用方仍可显式覆盖。
        _rootValidator = rootValidator ?? (r => new RootDetector(_policy, Array.Empty<IRootCandidateSource>()).ValidateRoot(r).Passed || new WeGameRootDetector(_policy, Array.Empty<IRootCandidateSource>()).ValidateRoot(r).Passed);
    }

    private string SessionsDir => Path.Combine(RootPath, "sessions");

    // ---------------------------------------------------------------- 互斥量

    public IDisposable AcquireWriterLock()
    {
        Mutex? mutex = TryCreateMutex(_lockName);
        if (mutex == null) throw new QuarantineBusyException("无法创建隔离区互斥量");
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            acquired = true; // 上一个持有者异常退出，互斥量已归当前线程所有。
        }
        if (!acquired)
        {
            mutex.Dispose();
            throw new QuarantineBusyException("隔离区正被另一个实例写入（互斥量已被占用）");
        }
        return new LockReleaser(mutex);
    }

    private static Mutex? TryCreateMutex(string name)
    {
        try { return new Mutex(false, name); }
        catch (UnauthorizedAccessException)
        {
            try { return new Mutex(false, "Local\\ClientTune.Quarantine"); }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { return null; }
        }
        catch (IOException) { return null; }
    }

    private sealed class LockReleaser : IDisposable
    {
        private Mutex? _mutex;
        public LockReleaser(Mutex mutex) => _mutex = mutex;
        public void Dispose()
        {
            var m = Interlocked.Exchange(ref _mutex, null);
            if (m == null) return;
            try { m.ReleaseMutex(); } catch (ApplicationException) { }
            m.Dispose();
        }
    }

    // ---------------------------------------------------------------- 哈希

    public static string HashFile(string path, CancellationToken ct = default)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
        // 每个文件需哈希两次（隔离前源、隔离后目标）；缓冲区从共享池借用，避免反复分配 64 KiB 大对象数组。
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int read;
            while ((read = fs.Read(buffer, 0, 65536)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, read);
            }
            return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // ---------------------------------------------------------------- 会话创建（执行器使用）

    internal sealed class SessionHandle
    {
        public required string SessionId { get; init; }
        public required string SessionDir { get; init; }
        public required string PayloadDir { get; init; }
        public required QuarantineManifest Manifest { get; init; }
    }

    internal SessionHandle CreateSession(string gameRoot, string operationId, DateTimeOffset now)
    {
        if (_policy.IsReparsePoint(RootPath)) throw new QuarantineFormatException("隔离区根是重解析点，拒绝使用");
        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(SessionsDir);
        if (_policy.IsReparsePoint(SessionsDir)) throw new QuarantineFormatException("隔离区 sessions 目录是重解析点，拒绝使用");
        string stamp = now.ToString("yyyy-MM-ddTHH-mm-ss");
        string shortId = operationId.Length >= 8 ? operationId[..8] : operationId;
        string baseName = $"{stamp}_{shortId}";
        string dir = Path.Combine(SessionsDir, baseName);
        int suffix = 1;
        while (Directory.Exists(dir)) dir = Path.Combine(SessionsDir, $"{baseName}_{++suffix}");
        Directory.CreateDirectory(dir);
        string payload = Path.Combine(dir, "payload");
        Directory.CreateDirectory(payload);
        var manifest = new QuarantineManifest
        {
            SchemaVersion = CurrentSchemaVersion,
            OperationId = operationId,
            CreatedAt = now,
            MachineRootVolume = Path.GetPathRoot(gameRoot) ?? string.Empty,
            GameRoot = gameRoot,
            Entries = new List<QuarantineEntry>(),
        };
        SaveManifestAtomic(dir, manifest);
        return new SessionHandle { SessionId = Path.GetFileName(dir), SessionDir = dir, PayloadDir = payload, Manifest = manifest };
    }

    internal static void SaveManifestAtomic(string sessionDir, QuarantineManifest manifest)
    {
        // 直接写 UTF-8 字节，避免先生成 UTF-16 字符串再转码；结果与 Unicode 编码器输出逐字节一致。
        WriteManifestBytes(sessionDir, JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOpts));
    }

    /// <summary>执行会话的增量写入路径：产物与全量 SaveManifestAtomic 字节一致，仅复用未变条目的序列化结果。</summary>
    internal static void SaveManifestAtomic(string sessionDir, QuarantineManifest manifest, ManifestWriteCache cache)
        => WriteManifestBytes(sessionDir, cache.Compose());

    private static void WriteManifestBytes(string sessionDir, byte[] json)
    {
        string manifestPath = Path.Combine(sessionDir, "manifest.json");
        string tmp = Path.Combine(sessionDir, $"manifest.json.tmp-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllBytes(tmp, json);
            File.Move(tmp, manifestPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    // ---------------------------------------------------------------- 清单读取与校验

    private QuarantineManifest LoadManifest(string sessionDir)
    {
        string path = Path.Combine(sessionDir, "manifest.json");
        if (_policy.IsReparsePoint(path)) throw new QuarantineFormatException("清单是重解析点，拒绝读取");
        string json;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) throw new QuarantineFormatException("清单不存在");
            if (fi.Length > MaxManifestBytes) throw new QuarantineFormatException("清单超出大小上限");
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            json = sr.ReadToEnd();
        }
        catch (QuarantineFormatException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            throw new QuarantineFormatException("清单读取失败：" + ex.Message);
        }
        QuarantineManifest? m;
        try { m = JsonSerializer.Deserialize<QuarantineManifest>(json, JsonOpts); }
        catch (JsonException ex) { throw new QuarantineFormatException("清单无法解析：" + ex.Message); }
        if (m == null) throw new QuarantineFormatException("清单为空");
        if (m.SchemaVersion != CurrentSchemaVersion) throw new QuarantineFormatException($"清单版本不兼容：{m.SchemaVersion}（支持 {CurrentSchemaVersion}）");
        if (string.IsNullOrWhiteSpace(m.GameRoot) || _policy.NormalizeRoot(m.GameRoot) == null) throw new QuarantineFormatException("清单中的 gameRoot 无效");
        m.Entries ??= new List<QuarantineEntry>();
        foreach (var e in m.Entries) ValidateEntry(e, sessionDir);
        return m;
    }

    private static void ValidateEntry(QuarantineEntry e, string sessionDir)
    {
        if (e == null) throw new QuarantineFormatException("清单包含空条目");
        if (string.IsNullOrWhiteSpace(e.EntryId) || string.IsNullOrWhiteSpace(e.ItemId)) throw new QuarantineFormatException("清单条目缺少 Id");
        if (e.Kind != "file" && e.Kind != "directory") throw new QuarantineFormatException($"清单条目 {e.EntryId} 的 kind 非法");
        if (e.Bytes < 0) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的 bytes 非法");
        string rel = e.QuarantineRelativePath ?? string.Empty;
        if (rel.Length == 0 || Path.IsPathRooted(rel) || rel.StartsWith("/", StringComparison.Ordinal) || rel.StartsWith("\\", StringComparison.Ordinal) || rel.Contains(':'))
            throw new QuarantineFormatException($"清单条目 {e.EntryId} 的隔离相对路径必须是相对路径");
        if (rel.IndexOfAny(InvalidRelativePathChars) >= 0) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的隔离相对路径含非法字符");
        var segs = rel.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length < 2 || segs.Any(s => s == ".." || s == ".") || !string.Equals(segs[0], "payload", StringComparison.OrdinalIgnoreCase))
            throw new QuarantineFormatException($"清单条目 {e.EntryId} 的隔离相对路径穿越或不在 payload 下");
        string payloadDir = Path.GetFullPath(Path.Combine(sessionDir, "payload"));
        string resolved = Path.GetFullPath(Path.Combine(sessionDir, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathPolicy.IsSameOrInside(resolved, payloadDir) || string.Equals(resolved.TrimEnd('\\'), payloadDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new QuarantineFormatException($"清单条目 {e.EntryId} 的隔离路径越出隔离区");
        if (string.IsNullOrWhiteSpace(e.OriginalPath) || !Path.IsPathFullyQualified(e.OriginalPath)) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的原始路径不是绝对路径");
        if (e.OriginalPath.StartsWith(@"\\?", StringComparison.Ordinal) || e.OriginalPath.StartsWith(@"\\", StringComparison.Ordinal)) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的原始路径为设备/UNC 路径");
        if (!string.Equals(Path.GetFullPath(e.OriginalPath).TrimEnd('\\'), e.OriginalPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的原始路径未规范化");
        if (e.OriginalPath.Split('\\', '/').Any(s => s == "..")) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的原始路径包含穿越片段");
        if (Path.GetPathRoot(e.OriginalPath) == e.OriginalPath) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的原始路径是盘符根");
        if (e.Kind == "file")
        {
            if (string.IsNullOrEmpty(e.Sha256) || !Sha256Pattern.IsMatch(e.Sha256)) throw new QuarantineFormatException($"清单条目 {e.EntryId} 的 SHA-256 格式非法");
        }
    }

    // ---------------------------------------------------------------- 会话列表

    public IReadOnlyList<QuarantineSessionSummary> ListSessions()
    {
        var result = new List<QuarantineSessionSummary>();
        if (!Directory.Exists(SessionsDir) || _policy.IsReparsePoint(SessionsDir)) return result;
        IEnumerable<string> dirs;
        try { dirs = Directory.GetDirectories(SessionsDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return result; }
        foreach (var dir in dirs)
        {
            string id = Path.GetFileName(dir);
            if (_policy.IsReparsePoint(dir))
            {
                result.Add(new QuarantineSessionSummary(id, string.Empty, DateTimeOffset.MinValue, string.Empty, Array.Empty<QuarantineEntrySummary>(), "会话目录是重解析点，已忽略"));
                continue;
            }
            try
            {
                var m = LoadManifest(dir);
                var entries = m.Entries.Select(e => new QuarantineEntrySummary(e.EntryId, e.ItemId, e.DisplayName, e.Tier, e.OriginalPath, e.QuarantineRelativePath, e.Kind, e.Bytes, e.Sha256, e.Restorable, e.RestoredAt)).ToList();
                result.Add(new QuarantineSessionSummary(id, m.OperationId, m.CreatedAt, m.GameRoot, entries));
            }
            catch (QuarantineFormatException ex)
            {
                result.Add(new QuarantineSessionSummary(id, string.Empty, DateTimeOffset.MinValue, string.Empty, Array.Empty<QuarantineEntrySummary>(), ex.Message));
            }
        }
        return result;
    }

    // ---------------------------------------------------------------- 恢复

    public QuarantineRestoreReport Restore(string sessionId, RestoreOptions options, CancellationToken ct = default)
        => RestoreCore(sessionId, null, options, ct);

    public QuarantineRestoreReport RestoreEntry(string sessionId, string entryId, RestoreOptions options, CancellationToken ct = default)
        => RestoreCore(sessionId, entryId, options, ct);

    private QuarantineRestoreReport RestoreCore(string sessionId, string? entryId, RestoreOptions options, CancellationToken ct)
    {
        options ??= new RestoreOptions();
        string sessionDir = ResolveSessionDir(sessionId);
        using var writerLock = AcquireWriterLock();
        if (_policy.IsReparsePoint(sessionDir)) throw new QuarantineFormatException("会话目录是重解析点，拒绝还原");
        var manifest = LoadManifest(sessionDir);
        var results = new List<RestoreEntryResult>();
        string? gameRoot = _policy.NormalizeRoot(manifest.GameRoot);
        var validator = options.RootValidator ?? _rootValidator;
        bool rootOk = gameRoot != null && Directory.Exists(gameRoot) && !_policy.IsReparsePoint(gameRoot) && (validator == null || SafeValidate(validator, gameRoot));
        var targets = manifest.Entries.Where(e => entryId == null || string.Equals(e.EntryId, entryId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (entryId != null && targets.Count == 0) targets = new List<QuarantineEntry> { new() { EntryId = entryId, OriginalPath = string.Empty, Kind = "file" } };
        if (!rootOk)
        {
            foreach (var e in targets)
                results.Add(new RestoreEntryResult(e.EntryId, e.ItemId, e.OriginalPath, null, RestoreOutcome.RefusedInvalid, "游戏根未通过校验或不存在，拒绝还原"));
            return new QuarantineRestoreReport(sessionId, results, false);
        }
        bool cancelled = false;
        foreach (var entry in targets)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                results.Add(new RestoreEntryResult(entry.EntryId, entry.ItemId, entry.OriginalPath, null, RestoreOutcome.Cancelled, "已取消"));
                continue;
            }
            if (targets.Count == 1 && string.IsNullOrEmpty(entry.ItemId) && entryId != null)
            {
                results.Clear();
                results.Add(new RestoreEntryResult(entry.EntryId, string.Empty, string.Empty, null, RestoreOutcome.RefusedInvalid, "条目不存在"));
                continue;
            }
            if (entry.RestoredAt != null)
            {
                results.Add(new RestoreEntryResult(entry.EntryId, entry.ItemId, entry.OriginalPath, null, RestoreOutcome.AlreadyRestored, "该条目已还原"));
                continue;
            }
            var res = RestoreOne(sessionDir, gameRoot!, entry, options, ct);
            if (res.Outcome is RestoreOutcome.Restored or RestoreOutcome.RestoredToAlternate)
            {
                entry.RestoredAt = _time.GetLocalNow();
                try
                {
                    SaveManifestAtomic(sessionDir, manifest);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 清单写入失败时回滚：尽量把已移回的文件放回隔离区，保持状态一致。
                    try { MoveBackToQuarantine(res.RestoredPath!, Path.Combine(sessionDir, entry.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar)), entry.Kind); } catch (Exception) { }
                    entry.RestoredAt = null;
                    results.Add(new RestoreEntryResult(entry.EntryId, entry.ItemId, entry.OriginalPath, null, RestoreOutcome.Failed, "清单写入失败，已回退：" + ex.Message));
                    continue;
                }
            }
            results.Add(res);
        }
        return new QuarantineRestoreReport(sessionId, results, cancelled);
    }

    private static bool SafeValidate(Func<string, bool> validator, string root)
    {
        try { return validator(root); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
    }

    private string ResolveSessionDir(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !SessionIdPattern.IsMatch(sessionId) || sessionId == "." || sessionId == "..")
            throw new QuarantineFormatException("会话标识非法");
        string dir = Path.Combine(SessionsDir, sessionId);
        if (!Directory.Exists(dir)) throw new QuarantineFormatException($"隔离会话不存在：{sessionId}");
        return dir;
    }

    private RestoreEntryResult RestoreOne(string sessionDir, string gameRoot, QuarantineEntry entry, RestoreOptions options, CancellationToken ct)
    {
        RestoreEntryResult Fail(RestoreOutcome outcome, string message, string? category = null)
            => new(entry.EntryId, entry.ItemId, entry.OriginalPath, null, outcome, message) { FailureCategory = category };

        bool isDir = entry.Kind == "directory";
        string payloadRoot = Path.Combine(sessionDir, "payload");
        string source = Path.GetFullPath(Path.Combine(sessionDir, entry.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!PathPolicy.IsSameOrInside(source, payloadRoot)) return Fail(RestoreOutcome.RefusedInvalid, "隔离路径越界");
        if (_policy.IsReparsePoint(source)) return Fail(RestoreOutcome.RefusedInvalid, "隔离内容是重解析点，拒绝处理");
        if (isDir)
        {
            if (!Directory.Exists(source)) return Fail(RestoreOutcome.RefusedMissing, "隔离的空目录记录不存在");
        }
        else
        {
            if (!File.Exists(source)) return Fail(RestoreOutcome.RefusedMissing, "隔离文件不存在");
            try
            {
                var fi = new FileInfo(source);
                if (fi.Length != entry.Bytes) return Fail(RestoreOutcome.RefusedTampered, "隔离文件大小与清单不一致，拒绝还原");
                string hash = HashFile(source, ct);
                if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return Fail(RestoreOutcome.RefusedTampered, "隔离文件 SHA-256 与清单不一致（可能被修改），拒绝还原");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Fail(RestoreOutcome.Failed, "读取隔离文件失败：" + ex.Message, ex is UnauthorizedAccessException ? FailureCategories.PermissionDenied : FailureCategories.Other);
            }
        }

        string original = entry.OriginalPath;
        bool underRoot = PathPolicy.IsSameOrInside(original, gameRoot) && !string.Equals(original, gameRoot, StringComparison.OrdinalIgnoreCase);
        string? parent = Path.GetDirectoryName(original);
        if (underRoot)
        {
            // 校验游戏根到目标父目录之间已存在的各级目录，均不得是重解析点。
            string relParent = Path.GetRelativePath(gameRoot, parent ?? gameRoot);
            string cur = gameRoot;
            if (relParent != ".")
            {
                foreach (var seg in relParent.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    cur = Path.Combine(cur, seg);
                    if (!Directory.Exists(cur)) break;
                    if (_policy.IsReparsePoint(cur)) return Fail(RestoreOutcome.RefusedInvalid, $"还原路径上的目录是重解析点：{cur}");
                }
            }
        }
        else
        {
            if (entry.Tier < 3) return Fail(RestoreOutcome.RefusedInvalid, "原路径不在游戏根内且不是 Tier 3 外部组件");
            var def = new ItemCatalog().Find(PathPolicy.YxqNetHelperId);
            var allowed = def == null ? Array.Empty<string>() : _policy.GetTargetPaths(def, gameRoot);
            if (allowed.Count != 1 || !PathPolicy.IsSameOrInside(original, allowed[0])) return Fail(RestoreOutcome.RefusedInvalid, "外部组件的原路径不在允许的外部目录内");
            // Tier 3 外部组件：重新确认外部根的父目录存在且不是重解析点（组件自身目录可能已被整体移入隔离区）。
            string externalRootParent = Path.GetDirectoryName(allowed[0].TrimEnd(Path.DirectorySeparatorChar)) ?? string.Empty;
            if (externalRootParent.Length == 0 || !Directory.Exists(externalRootParent) || _policy.IsReparsePoint(externalRootParent)) return Fail(RestoreOutcome.RefusedInvalid, "Tier 3 外部路径的目标父目录不存在或是重解析点");
            if (Directory.Exists(allowed[0]) && _policy.IsReparsePoint(allowed[0])) return Fail(RestoreOutcome.RefusedInvalid, "Tier 3 外部组件的目标目录是重解析点");
        }

        string target = original;
        bool conflict = File.Exists(target) || Directory.Exists(target);
        bool alternated = false;
        if (conflict)
        {
            if (options.ConflictPolicy == RestoreConflictPolicy.Skip) return Fail(RestoreOutcome.SkippedConflict, "原位置已存在同名文件或目录，未覆盖");
            string? alt = BuildAlternatePath(original, isDir, _time.GetLocalNow());
            if (alt == null) return Fail(RestoreOutcome.Failed, "无法生成备用还原路径");
            target = alt;
            alternated = true;
        }

        try
        {
            if (parent != null && !Directory.Exists(parent)) Directory.CreateDirectory(parent);
            if (isDir)
            {
                Directory.CreateDirectory(target);
            }
            else
            {
                string? srcRoot = Path.GetPathRoot(source);
                string? dstRoot = Path.GetPathRoot(target);
                if (string.Equals(srcRoot, dstRoot, StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(source, target);
                }
                else
                {
                    File.Copy(source, target, overwrite: false);
                    bool ok;
                    try
                    {
                        var fi = new FileInfo(target);
                        ok = fi.Length == entry.Bytes && string.Equals(HashFile(target, ct), entry.Sha256, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception) { try { File.Delete(target); } catch (Exception) { } throw; }
                    if (!ok)
                    {
                        try { File.Delete(target); } catch (Exception) { }
                        return Fail(RestoreOutcome.Failed, "还原到目标卷后校验失败，已保留隔离副本");
                    }
                    File.Delete(source);
                }
            }
        }
        catch (UnauthorizedAccessException ex) { return Fail(RestoreOutcome.Failed, "权限不足：" + ex.Message, FailureCategories.PermissionDenied); }
        catch (IOException ex)
        {
            int code = ex.HResult & 0xFFFF;
            bool occupied = code == 32 || code == 33;
            return Fail(RestoreOutcome.Failed, (occupied ? "目标位置被占用：" : "IO 错误：") + ex.Message, occupied ? FailureCategories.Occupied : FailureCategories.Other);
        }
        return new RestoreEntryResult(entry.EntryId, entry.ItemId, entry.OriginalPath, target, alternated ? RestoreOutcome.RestoredToAlternate : RestoreOutcome.Restored, alternated ? "原位置已存在，已还原到备用路径" : null);
    }

    private static string? BuildAlternatePath(string original, bool isDir, DateTimeOffset now)
    {
        string? parent = Path.GetDirectoryName(original);
        if (parent == null) return null;
        string stamp = now.ToString("yyyyMMdd-HHmmss");
        string baseName = isDir ? Path.GetFileName(original) : Path.GetFileNameWithoutExtension(original);
        string ext = isDir ? string.Empty : Path.GetExtension(original);
        for (int n = 0; n < 1000; n++)
        {
            string suffix = n == 0 ? string.Empty : $"-{n}";
            string candidate = Path.Combine(parent, $"{baseName}.restored-{stamp}{suffix}{ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static void MoveBackToQuarantine(string restoredPath, string quarantinePath, string kind)
    {
        if (kind == "directory") { if (Directory.Exists(restoredPath) && !Directory.Exists(quarantinePath)) Directory.Move(restoredPath, quarantinePath); return; }
        if (File.Exists(restoredPath) && !File.Exists(quarantinePath))
        {
            string? parent = Path.GetDirectoryName(quarantinePath);
            if (parent != null) Directory.CreateDirectory(parent);
            File.Move(restoredPath, quarantinePath);
        }
    }

    // ---------------------------------------------------------------- 清除（唯一永久删除入口）

    public QuarantineClearReport DeleteSession(string sessionId)
    {
        using var writerLock = AcquireWriterLock();
        string dir = ResolveSessionDir(sessionId);
        if (_policy.IsReparsePoint(dir)) throw new QuarantineFormatException("会话目录是重解析点，拒绝删除");
        long entries = 0, bytes = 0;
        try
        {
            var m = LoadManifest(dir);
            foreach (var e in m.Entries.Where(e => e.RestoredAt == null)) { entries++; bytes += e.Bytes; }
        }
        catch (QuarantineFormatException) { entries = 0; bytes = 0; }
        DeleteTreeNoFollow(dir);
        return new QuarantineClearReport(sessionId, entries, bytes, 1);
    }

    public QuarantineClearReport ClearAll()
    {
        using var writerLock = AcquireWriterLock();
        if (!Directory.Exists(SessionsDir) || _policy.IsReparsePoint(SessionsDir)) return new QuarantineClearReport("all", 0, 0, 0);
        long entries = 0, bytes = 0; int sessions = 0;
        foreach (var dir in Directory.GetDirectories(SessionsDir).ToList())
        {
            if (_policy.IsReparsePoint(dir))
            {
                // 不穿透：仅删除链接本身。
                Directory.Delete(dir, false);
                continue;
            }
            try
            {
                var m = LoadManifest(dir);
                foreach (var e in m.Entries.Where(e => e.RestoredAt == null)) { entries++; bytes += e.Bytes; }
            }
            catch (QuarantineFormatException) { }
            DeleteTreeNoFollow(dir);
            sessions++;
        }
        return new QuarantineClearReport("all", entries, bytes, sessions);
    }

    private static void DeleteTreeNoFollow(string path)
    {
        FileAttributes attrs;
        try { attrs = File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            if ((attrs & FileAttributes.Directory) != 0) Directory.Delete(path, false); else File.Delete(path);
            return;
        }
        if ((attrs & FileAttributes.Directory) == 0)
        {
            if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return;
        }
        foreach (var child in Directory.GetFileSystemEntries(path).ToList()) DeleteTreeNoFollow(child);
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        Directory.Delete(path, false);
    }

    // ---------------------------------------------------------------- 校验

    public QuarantineVerifyReport Verify(string sessionId)
    {
        string sessionDir = ResolveSessionDir(sessionId);
        if (_policy.IsReparsePoint(sessionDir)) throw new QuarantineFormatException("会话目录是重解析点，拒绝校验");
        var manifest = LoadManifest(sessionDir);
        int checkedCount = 0, ok = 0;
        var problems = new List<string>();
        foreach (var e in manifest.Entries.Where(e => e.RestoredAt == null))
        {
            checkedCount++;
            string path = Path.GetFullPath(Path.Combine(sessionDir, e.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar)));
            try
            {
                if (e.Kind == "directory")
                {
                    if (Directory.Exists(path)) ok++; else problems.Add($"空目录记录缺失：{e.OriginalPath}");
                    continue;
                }
                if (!File.Exists(path)) { problems.Add($"隔离文件缺失：{e.OriginalPath}"); continue; }
                var fi = new FileInfo(path);
                if (fi.Length != e.Bytes) { problems.Add($"大小不一致：{e.OriginalPath}"); continue; }
                if (!string.Equals(HashFile(path), e.Sha256, StringComparison.OrdinalIgnoreCase)) { problems.Add($"SHA-256 不一致：{e.OriginalPath}"); continue; }
                ok++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"读取失败：{e.OriginalPath}（{ex.Message}）"); }
        }
        return new QuarantineVerifyReport(sessionId, checkedCount, ok, problems);
    }
}

