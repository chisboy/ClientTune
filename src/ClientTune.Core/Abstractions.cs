namespace ClientTune.Core;

public interface IRootDetector
{
    RootDetectionResult Detect();
    RootEvidence ValidateRoot(string candidate);
    DetectedRoot? TryResolve(string candidate, string source, out RootEvidence evidence);
}

public interface IRootCandidateSource
{
    string Name { get; }
    IEnumerable<RootCandidate> GetCandidates();
}

public interface IProcessGuard
{
    IReadOnlyList<RunningProcessInfo> ListRelatedProcesses();
}

public interface IItemCatalog
{
    IReadOnlyList<CleanItemDefinition> Items { get; }
    CleanItemDefinition? Find(string id);
}

public interface IPathPolicy
{
    string? NormalizeRoot(string? path);
    bool IsUnderRoot(string fullPath, string root);
    bool IsReparsePoint(string path);
    FileAttributes? TryGetAttributes(string path);
    ProtectionVerdict Evaluate(CleanItemDefinition definition, string fullPath, string root);
    IReadOnlyList<string> GetTargetPaths(CleanItemDefinition definition, string root);
}

public interface IScanner
{
    Task<IReadOnlyList<ScannedItem>> ScanAsync(string root, IEnumerable<CleanItemDefinition> items, IProgress<ScanProgress>? progress = null, CancellationToken ct = default);
}

public interface ICleanExecutor
{
    Task<CleanReport> ExecuteAsync(CleanPlan plan, CleanExecutionOptions options, IProgress<ExecutionProgress>? progress = null, CancellationToken ct = default);
}

public interface IQuarantineStore
{
    string RootPath { get; }
    IReadOnlyList<QuarantineSessionSummary> ListSessions();
    QuarantineRestoreReport Restore(string sessionId, RestoreOptions options, CancellationToken ct = default);
    QuarantineRestoreReport RestoreEntry(string sessionId, string entryId, RestoreOptions options, CancellationToken ct = default);
    QuarantineClearReport DeleteSession(string sessionId);
    QuarantineClearReport ClearAll();
    QuarantineVerifyReport Verify(string sessionId);
}

public interface IPrivilegeService
{
    bool IsElevated { get; }
    bool TryRelaunchElevated(IReadOnlyList<string> arguments, out string? error);
}

public interface IOperationLog
{
    void Info(string stage, string message, string? itemId = null);
    void Error(string stage, string message, string? itemId = null, string? errorCode = null);
}

public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}

public interface ISystemEnvironment
{
    string ProgramFilesX86 { get; }
    string ProgramFiles { get; }
    string SystemDrive { get; }
    string LocalAppData { get; }
}

public sealed class NullOperationLog : IOperationLog
{
    public static readonly NullOperationLog Instance = new();
    public void Info(string stage, string message, string? itemId = null) { }
    public void Error(string stage, string message, string? itemId = null, string? errorCode = null) { }
}

