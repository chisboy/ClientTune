namespace ClientTune.Core;

public sealed class QuarantineFormatException : Exception
{
    public QuarantineFormatException(string message) : base(message) { }
}

public sealed class QuarantineBusyException : Exception
{
    public QuarantineBusyException(string message) : base(message) { }
}

public enum RestoreConflictPolicy { Skip = 0, AlternatePath = 1 }

public enum RestoreOutcome
{
    Restored = 0,
    RestoredToAlternate = 1,
    SkippedConflict = 2,
    RefusedTampered = 3,
    RefusedInvalid = 4,
    RefusedMissing = 5,
    Failed = 6,
    Cancelled = 7,
    AlreadyRestored = 8,
}

public sealed class RestoreOptions
{
    public RestoreConflictPolicy ConflictPolicy { get; set; } = RestoreConflictPolicy.Skip;
    public Func<string, bool>? RootValidator { get; set; }
}

public sealed record RestoreEntryResult(string EntryId, string ItemId, string OriginalPath, string? RestoredPath, RestoreOutcome Outcome, string? Message)
{
    public string? FailureCategory { get; init; }
}

public sealed record QuarantineRestoreReport(string SessionId, IReadOnlyList<RestoreEntryResult> Results, bool Cancelled)
{
    public int RestoredCount => Results.Count(r => r.Outcome is RestoreOutcome.Restored or RestoreOutcome.RestoredToAlternate);
    public bool HasConflicts => Results.Any(r => r.Outcome == RestoreOutcome.SkippedConflict);
    public bool HasFailures => Results.Any(r => r.Outcome is RestoreOutcome.Failed or RestoreOutcome.RefusedTampered or RestoreOutcome.RefusedInvalid or RestoreOutcome.RefusedMissing);
}

public sealed record QuarantineClearReport(string Scope, long DeletedEntries, long DeletedBytes, int DeletedSessions);

public sealed record QuarantineVerifyReport(string SessionId, int Checked, int Ok, IReadOnlyList<string> Problems);

public sealed record QuarantineEntrySummary(
    string EntryId, string ItemId, string DisplayName, int Tier, string OriginalPath, string QuarantineRelativePath,
    string Kind, long Bytes, string Sha256, bool Restorable, DateTimeOffset? RestoredAt);

public sealed record QuarantineSessionSummary(string SessionId, string OperationId, DateTimeOffset CreatedAt, string GameRoot, IReadOnlyList<QuarantineEntrySummary> Entries, string? Error = null)
{
    public long TotalBytes => Entries.Sum(e => e.Bytes);
    public long PendingBytes => Entries.Where(e => e.RestoredAt == null).Sum(e => e.Bytes);
    public int PendingCount => Entries.Count(e => e.RestoredAt == null);
}

public sealed class QuarantineManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string OperationId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public string MachineRootVolume { get; set; } = string.Empty;
    public string GameRoot { get; set; } = string.Empty;
    public List<QuarantineEntry> Entries { get; set; } = new();
}

public sealed class QuarantineEntry
{
    public string EntryId { get; set; } = Guid.NewGuid().ToString();
    public string ItemId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int Tier { get; set; }
    public string OriginalPath { get; set; } = string.Empty;
    public string QuarantineRelativePath { get; set; } = string.Empty;
    public string Kind { get; set; } = "file";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public bool Restorable { get; set; } = true;
    public DateTimeOffset? RestoredAt { get; set; }
}

public sealed class CleanExecutionOptions
{
    public required QuarantineStore Store { get; init; }
    public IProcessGuard? ProcessGuard { get; init; }
    public IOperationLog Log { get; init; } = NullOperationLog.Instance;
}

