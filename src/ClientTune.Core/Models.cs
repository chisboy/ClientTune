namespace ClientTune.Core;

public enum RiskTier { LogsAndTemp = 0, CachesAndBackups = 1, TencentAddons = 2, ExecutableOrExternal = 3 }

public enum CleanActionKind
{
    DeleteContentsKeepDirectory = 0,
    DeleteDirectoryTree = 1,
    DeleteMatchingFiles = 2,
    MoveSingleFile = 3,
    MoveSingleDirectory = 4,
    ReplaceWithPlaceholder = 5,
    /// <summary>只移走目录树中的文件，保留目录结构（WeGame 日志型条目）。</summary>
    DeleteFilesRecursiveKeepTree = 6,
}

public enum ItemState
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
    SkippedProtected = 3,
    SkippedOutOfRoot = 4,
    SkippedOccupied = 5,
    SkippedReparsePoint = 6,
    SkippedMissing = 7,
    SkippedNotAllowed = 8,
    Cancelled = 9,
}

public static class FailureCategories
{
    public const string Occupied = "Occupied";
    public const string PermissionDenied = "PermissionDenied";
    public const string Other = "Other";
}

public sealed record CleanItemDefinition(
    string Id, string DisplayName, string Description, RiskTier Tier,
    CleanActionKind Kind, string RelativePath, string? SearchPattern,
    bool AppliesToNationalClient, bool VersionSensitive,
    string Source, string Consequence, string[]? PreserveNames = null,
    bool IsProtected = false, bool External = false)
{
    /// <summary>仅 Tier 0/1 且非受保护/研究项的条目允许默认勾选。</summary>
    public bool DefaultSelected => !IsProtected && Tier <= RiskTier.CachesAndBackups;
    public bool IsRisky => Tier >= RiskTier.TencentAddons;
}

public sealed record RootCandidate(string Path, string Source);

public sealed record RootEvidence(bool HasLeagueClientExe, bool HasGameExe, bool HasFinalDir, bool HasLauncherEntry, string[] Failures)
{
    public bool Passed => HasLeagueClientExe && HasGameExe && HasFinalDir && HasLauncherEntry;
    public string LauncherEntryKind { get; init; } = "";
    /// <summary>平台标识：lol = 英雄联盟根；wegame = WeGame 根。前四个布尔字段按平台各自映射到四重特征。</summary>
    public string Platform { get; init; } = "lol";
}

public sealed record DetectedRoot(string Path, RootEvidence Evidence, string Source);

public sealed record RootDetectionResult(IReadOnlyList<DetectedRoot> Candidates, DetectedRoot? Best, bool IsTie);

public sealed record ScannedItem(
    CleanItemDefinition Definition, string FullPath, long Bytes, int FileCount, bool Exists,
    bool Supported = true, bool PermissionLimited = false, string? Note = null)
{
    public string DisplayPath { get; init; } = "";
}

public sealed record PlannedEntry(CleanItemDefinition Definition, IReadOnlyList<string> TargetPaths, long Bytes, int FileCount)
{
    public string TargetPath => TargetPaths.Count > 0 ? TargetPaths[0] : string.Empty;
}

public sealed record CleanPlan(string RootPath, IReadOnlyList<PlannedEntry> Entries, RiskTier MaxTier)
{
    public long TotalBytes => Entries.Sum(e => e.Bytes);
    public int TotalFiles => Entries.Sum(e => e.FileCount);
    public bool ContainsRisky => Entries.Any(e => e.Definition.IsRisky);
}

public sealed record ItemResult(string ItemId, string Path, ItemState State, long Bytes, string? FailureCategory, string? Message, string? QuarantineEntryId)
{
    public bool IsItemLevel { get; init; } = true;
}

public sealed record CleanReport(
    string OperationId, DateTimeOffset StartedAt, DateTimeOffset FinishedAt,
    long Attempted, long Succeeded, long Failed, long FreedBytes,
    IReadOnlyList<ItemResult> Results, bool Cancelled,
    string? QuarantineSessionId = null, string? QuarantineRoot = null)
{
    public long SkippedProtected => Results.LongCount(r => r.State == ItemState.SkippedProtected);
    public long SkippedOutOfRoot => Results.LongCount(r => r.State == ItemState.SkippedOutOfRoot);
    public long SkippedOccupied => Results.LongCount(r => r.State == ItemState.SkippedOccupied);
    public long SkippedReparsePoint => Results.LongCount(r => r.State == ItemState.SkippedReparsePoint);
    public long SkippedMissing => Results.LongCount(r => r.State == ItemState.SkippedMissing);
    public long SkippedNotAllowed => Results.LongCount(r => r.State == ItemState.SkippedNotAllowed);
    public long CancelledItems => Results.LongCount(r => r.State == ItemState.Cancelled);
    public long PermissionDeniedFailures => Results.LongCount(r => r.IsItemLevel && r.FailureCategory == FailureCategories.PermissionDenied);
    public long OccupiedFailures => Results.LongCount(r => r.IsItemLevel && r.FailureCategory == FailureCategories.Occupied);
    public long OtherFailures => Results.LongCount(r => r.IsItemLevel && r.FailureCategory == FailureCategories.Other);
    public IReadOnlyList<ItemResult> FailedItems => Results.Where(r => r.IsItemLevel && r.State == ItemState.Failed).ToList();
    public IReadOnlyList<ItemResult> SkippedRows => Results.Where(r => !r.IsItemLevel).ToList();
    public long TotalSkipped => SkippedProtected + SkippedOutOfRoot + SkippedOccupied + SkippedReparsePoint + SkippedMissing + SkippedNotAllowed;
}

public sealed record ScanProgress(int Completed, int Total, string? CurrentItemId);

public sealed record ExecutionProgress(int Index, int Total, string ItemId, ItemState? State, long BytesMoved);

public sealed record RunningProcessInfo(string Name, int Id, string? ExecutablePath);

public sealed record ProtectionVerdict(bool Allowed, ItemState DenyState, string Code, string Message)
{
    public static ProtectionVerdict Allow() => new(true, ItemState.Pending, "ALLOWED", string.Empty);
    public static ProtectionVerdict Deny(ItemState state, string code, string message) => new(false, state, code, message);
}

public sealed class AppSettings
{
    public string? LastRootPath { get; set; }
    public string? QuarantineDirectory { get; set; }
    public bool LoggingEnabled { get; set; } = true;
}
