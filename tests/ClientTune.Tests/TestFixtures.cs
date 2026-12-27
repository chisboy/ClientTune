using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ClientTune.Core;
using ClientTune.Infrastructure;
using ClientTune.Infrastructure.Cli;
using ClientTune.Infrastructure.Tuning;

namespace ClientTune.Tests;

public sealed class FakeEnv : ISystemEnvironment
{
    public string ProgramFilesX86 { get; set; } = string.Empty;
    public string ProgramFiles { get; set; } = string.Empty;
    public string SystemDrive { get; set; } = string.Empty;
    public string LocalAppData { get; set; } = string.Empty;
}

public sealed class FixedTimeProvider : TimeProvider
{
    public DateTimeOffset Utc { get; set; } = new(2026, 5, 1, 4, 30, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Utc;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

public sealed class TempFixture : IDisposable
{
    public string BaseDir { get; }
    public string Root { get; }
    public FakeEnv Env { get; }

    public TempFixture(bool createGameSkeleton = true)
    {
        BaseDir = Path.Combine(Path.GetTempPath(), "ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(BaseDir);
        // 夹具目录名含中文与空格，用于验证全流程对非 ASCII 路径的支持。
        string cnRoot = Path.Combine(BaseDir, "英雄联盟 测试");
        Root = cnRoot;
        try { Directory.CreateDirectory(cnRoot); }
        catch (UnauthorizedAccessException)
        {
            // 个别受限测试宿主令牌无法直接创建非 ASCII 目录，改用 cmd mkdir；仍失败时退回 ASCII 名并继续其余断言。
            TryCmdMkdir(cnRoot);
            if (!Directory.Exists(cnRoot)) Root = Path.Combine(BaseDir, "LoL Test Root");
            Directory.CreateDirectory(Root);
        }
        Env = new FakeEnv
        {
            ProgramFilesX86 = Path.Combine(BaseDir, "Program Files (x86)"),
            ProgramFiles = Path.Combine(BaseDir, "Program Files"),
            SystemDrive = Path.GetPathRoot(BaseDir) ?? "C:\\",
            LocalAppData = Path.Combine(BaseDir, "localappdata"),
        };
        if (createGameSkeleton) CreateSkeleton(Root);
    }

    public static void CreateSkeleton(string r)
    {
        Write(r, @"LeagueClient\LeagueClient.exe", "MZ-LC");
        Write(r, @"Game\League of Legends.exe", "MZ-LOL");
        Directory.CreateDirectory(Path.Combine(r, @"Game\DATA\FINAL"));
        Write(r, @"TCLS\client.exe", "MZ-TCLS");
    }

    public static void Write(string root, string rel, string content = "x", bool readOnly = false)
    {
        string p = Path.Combine(root, rel);
        string? dir = Path.GetDirectoryName(p);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(p, content, new UTF8Encoding(false));
        if (readOnly) File.SetAttributes(p, File.GetAttributes(p) | FileAttributes.ReadOnly);
    }

    public void Add(string rel, string content = "x", bool readOnly = false) => Write(Root, rel, content, readOnly);

    public void Dir(string rel) => Directory.CreateDirectory(Path.Combine(Root, rel));

    public string P(string rel) => Path.Combine(Root, rel);

    public static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    /// <summary>目录快照：所有条目（含目录）的相对路径 + 文件哈希/属性。用于断言扫描/预演零写入。</summary>
    public static string Snapshot(string dir)
    {
        var sb = new StringBuilder();
        foreach (var e in Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            string rel = Path.GetRelativePath(dir, e);
            if (Directory.Exists(e)) { sb.Append("D|").Append(rel).AppendLine(); }
            // ReadOnly 在移入隔离区前按需清除且不写入清单；比较时屏蔽该位。
            else sb.Append("F|").Append(rel).Append('|').Append(new FileInfo(e).Length).Append('|').Append(Sha256(e)).Append('|').Append(File.GetAttributes(e) & ~FileAttributes.ReadOnly).AppendLine();
        }
        return sb.ToString();
    }

    public static bool TryCmdMkdir(string dir)
    {
        try
        {
            var psi = new ProcessStartInfo { FileName = "cmd.exe", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("/c"); psi.ArgumentList.Add("mkdir"); psi.ArgumentList.Add(dir);
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(10000);
            return p.HasExited && Directory.Exists(dir);
        }
        catch (Exception) { return false; }
    }

    public static bool TryCreateJunction(string link, string target)
    {
        try
        {
            var psi = new ProcessStartInfo { FileName = "cmd.exe", UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add("/c"); psi.ArgumentList.Add("mklink"); psi.ArgumentList.Add("/J"); psi.ArgumentList.Add(link); psi.ArgumentList.Add(target);
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(10000);
            return p.HasExited && p.ExitCode == 0 && Directory.Exists(link);
        }
        catch (Exception) { return false; }
    }

    private static void ClearReadOnly(string dir)
    {
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            try { var a = File.GetAttributes(f); if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, a & ~FileAttributes.ReadOnly); } catch (Exception) { }
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(BaseDir)) { ClearReadOnly(BaseDir); Directory.Delete(BaseDir, true); } } catch (Exception) { }
    }
}

public sealed class FakeSource : IRootCandidateSource
{
    private readonly string[] _paths;
    public FakeSource(params string[] paths) => _paths = paths;
    public string Name => "测试来源";
    public IEnumerable<RootCandidate> GetCandidates() => _paths.Select(p => new RootCandidate(p, Name));
}

public sealed class FakeGuard : IProcessGuard
{
    public List<RunningProcessInfo> Processes { get; } = new();
    public IReadOnlyList<RunningProcessInfo> ListRelatedProcesses() => Processes;
}

public sealed class SyncProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public SyncProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}

/// <summary>可注入属性读取失败的路径策略：对指定前缀下的路径返回“无法读取属性”。</summary>
public sealed class FaultyAttributePolicy : PathPolicy
{
    private readonly string _failPrefix;
    public FaultyAttributePolicy(ISystemEnvironment env, string failPrefix) : base(env) => _failPrefix = failPrefix;
    protected override FileAttributes? TryReadAttributes(string path)
    {
        if (path.StartsWith(_failPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        return base.TryReadAttributes(path);
    }
}

public static class TestKit
{
    public static readonly string[] Tier01Ids =
    {
        "logs.leagueclient", "logs.game", "logs.launcher", "logs.riotclient", "logs.riotlogin", "logs.cross", "tmp.tcls", "tmp.tcls_config",
        "cache.update", "cache.webview", "bak.tinydl", "bak.crashreporter", "bak.tcls",
        "logs.leagueclient_logs", "logs.tcls_tlog", "logs.riotclient_logs", "logs.cross_tlog", "logs.game_saved",
        "cache.leagueclient", "cache.riotclient", "cache.qbblink", "crash.leagueclient", "crash.riotclient",
    };

    public static PathPolicy Policy(TempFixture f) => new(f.Env);

    public static RootDetector Detector(PathPolicy policy, params IRootCandidateSource[] sources) => new(policy, sources);

    public static QuarantineStore Store(TempFixture f, string name = "quarantine")
        => new(Path.Combine(f.BaseDir, name), Policy(f), new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));

    public static CleanPlan BuildPlan(IPathPolicy policy, Scanner scanner, string root, Func<CleanItemDefinition, bool> filter)
    {
        var scanned = scanner.ScanAsync(root, new ItemCatalog().Items).GetAwaiter().GetResult();
        var entries = scanned.Where(s => s.Exists && s.Supported && filter(s.Definition))
            .Select(s => new PlannedEntry(s.Definition, policy.GetTargetPaths(s.Definition, root), s.Bytes, s.FileCount)).ToList();
        var max = entries.Count == 0 ? RiskTier.LogsAndTemp : entries.Max(e => e.Definition.Tier);
        return new CleanPlan(root, entries, max);
    }

    public static CleanReport Run(CleanPlan plan, QuarantineStore store, IPathPolicy policy, IProcessGuard? guard = null, CancellationToken ct = default, IProgress<ExecutionProgress>? progress = null, TimeProvider? time = null)
        => new CleanExecutor(policy, time).ExecuteAsync(plan, new CleanExecutionOptions { Store = store, ProcessGuard = guard, Log = NullOperationLog.Instance }, progress, ct).GetAwaiter().GetResult();

    public static SavedCli NewCli(TempFixture f, bool configureQuarantine = true, ICompatibilityFlagStore? compatibilityFlags = null, IFileAttributeStore? fileAttributes = null)
    {
        var policy = new PathPolicy(f.Env);
        var catalog = new ItemCatalog();
        var detector = new RootDetector(policy, Array.Empty<IRootCandidateSource>());
        var settings = new JsonSettingsStore(Path.Combine(f.BaseDir, "settings.json"));
        if (configureQuarantine) settings.Save(new AppSettings { QuarantineDirectory = Path.Combine(f.BaseDir, "cli-quarantine") });
        var log = new FileOperationLog(Path.Combine(f.BaseDir, "logs", "app.log"), true);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var services = new CliServices
        {
            Catalog = catalog, RootDetector = detector, Policy = policy, Scanner = new Scanner(policy), ProcessGuard = new FakeGuard(),
            SettingsStore = settings, Log = log, Locator = new QuarantineLocator(), Out = stdout, Error = stderr, LastReportPath = Path.Combine(f.BaseDir, "last-report.json"),
            CompatibilityFlags = compatibilityFlags, FileAttributeStore = fileAttributes,
        };
        return new SavedCli(new CliProcessor(services), stdout, stderr, settings, Path.Combine(f.BaseDir, "cli-quarantine"));
    }
}

public sealed record SavedCli(CliProcessor Processor, StringWriter Out, StringWriter Error, JsonSettingsStore SettingsStore, string QuarantineDir);
