using System.Text.Json;
using ClientTune.Core;
using Xunit;

namespace ClientTune.Tests;

public class QuarantineTests
{
    private static (TempFixture F, PathPolicy Policy, QuarantineStore Store, CleanReport Report) CleanClientLogs(int count = 2)
    {
        var f = new TempFixture();
        string[] contents = { "old-a", "old-b", "old-c" };
        string[] names = { "a", "b", "c" };
        for (int i = 0; i < count; i++) f.Add($@"LeagueClient\{names[i]}.log", contents[i]);
        var policy = TestKit.Policy(f);
        var store = new QuarantineStore(Path.Combine(f.BaseDir, "q"), policy, new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id == "logs.leagueclient");
        var report = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());
        Assert.Equal(1, report.Succeeded);
        Assert.NotNull(report.QuarantineSessionId);
        return (f, policy, store, report);
    }

    [Fact]
    public void Restore_Conflict_Skip_NeverOverwritesNewFile()
    {
        var (f, _, store, report) = CleanClientLogs(1);
        using var _f = f;
        string original = f.P(@"LeagueClient\a.log");
        File.WriteAllText(original, "NEW-CONTENT");
        var session = Assert.Single(store.ListSessions());
        string payload = Path.Combine(store.RootPath, "sessions", session.SessionId, session.Entries[0].QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar));

        var skip = store.Restore(report.QuarantineSessionId!, new RestoreOptions { ConflictPolicy = RestoreConflictPolicy.Skip });
        Assert.True(skip.HasConflicts, "outcome=" + skip.Results[0].Outcome + " restoredPath=" + skip.Results[0].RestoredPath + " original=" + original + " manifestOriginal=" + session.Entries[0].OriginalPath + " content=" + File.ReadAllText(original) + " exists=" + File.Exists(original));
        Assert.Equal(RestoreOutcome.SkippedConflict, Assert.Single(skip.Results).Outcome);
        Assert.Equal("NEW-CONTENT", File.ReadAllText(original));
        Assert.True(File.Exists(payload));
        Assert.Equal("old-a", File.ReadAllText(payload));
        Assert.Null(store.ListSessions().Single().Entries[0].RestoredAt);

        var alt = store.Restore(report.QuarantineSessionId!, new RestoreOptions { ConflictPolicy = RestoreConflictPolicy.AlternatePath });
        var res = Assert.Single(alt.Results);
        Assert.Equal(RestoreOutcome.RestoredToAlternate, res.Outcome);
        Assert.NotNull(res.RestoredPath);
        Assert.NotEqual(original, res.RestoredPath, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(".restored-", Path.GetFileName(res.RestoredPath));
        Assert.EndsWith(".log", res.RestoredPath);
        Assert.Equal("old-a", File.ReadAllText(res.RestoredPath!));
        Assert.Equal("NEW-CONTENT", File.ReadAllText(original));
        Assert.NotNull(store.ListSessions().Single().Entries[0].RestoredAt);
        Assert.False(File.Exists(payload));
    }

    [Fact]
    public void Restore_TamperedQuarantineFile_IsRefused_AndLeavesBothSidesUntouched()
    {
        var (f, _, store, report) = CleanClientLogs(2);
        using var _f = f;
        var session = Assert.Single(store.ListSessions());
        var victim = session.Entries[0];
        string payload = Path.Combine(store.RootPath, "sessions", session.SessionId, victim.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar));
        File.AppendAllText(payload, "TAMPERED");
        var r = store.Restore(report.QuarantineSessionId!, new RestoreOptions());
        var victimResult = r.Results.Single(x => x.EntryId == victim.EntryId);
        Assert.Equal(RestoreOutcome.RefusedTampered, victimResult.Outcome);
        Assert.False(File.Exists(victim.OriginalPath));
        Assert.True(File.Exists(payload));
        // 未被篡改的其他条目仍可正常恢复。
        var other = r.Results.Single(x => x.EntryId != victim.EntryId);
        Assert.Equal(RestoreOutcome.Restored, other.Outcome);
        Assert.True(File.Exists(other.OriginalPath));
        Assert.Contains(store.Verify(session.SessionId).Problems, p => p.Contains("SHA-256") || p.Contains("大小"));
    }

    [Fact]
    public void Restore_RootValidatorFailure_RefusesEveryEntry()
    {
        var (f, _, store, report) = CleanClientLogs(2);
        using var _f = f;
        var r = store.Restore(report.QuarantineSessionId!, new RestoreOptions { RootValidator = _ => false });
        Assert.Equal(2, r.Results.Count);
        Assert.All(r.Results, x => Assert.Equal(RestoreOutcome.RefusedInvalid, x.Outcome));
        Assert.False(File.Exists(f.P(@"LeagueClient\a.log")));
        Assert.False(File.Exists(f.P(@"LeagueClient\b.log")));
    }

    private static void WriteRawManifest(string qroot, string sessionId, object manifest)
    {
        string dir = Path.Combine(qroot, "sessions", sessionId);
        Directory.CreateDirectory(Path.Combine(dir, "payload"));
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }

    private static object MakeManifest(string gameRoot, string originalPath, string relPath, int schema = 1, string kind = "file", string? sha = null) => new
    {
        schemaVersion = schema,
        operationId = Guid.NewGuid().ToString(),
        createdAt = DateTimeOffset.UnixEpoch,
        machineRootVolume = "C:",
        gameRoot,
        entries = new[]
        {
            new { entryId = "e1", itemId = "logs.leagueclient", displayName = "x", tier = 0, originalPath, quarantineRelativePath = relPath, kind, bytes = 1L, sha256 = sha ?? new string('a', 64), restorable = true, restoredAt = (DateTimeOffset?)null },
        },
    };

    [Theory]
    [InlineData("../../outside.txt")]
    [InlineData("payload/../../outside.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\evil.txt")]
    [InlineData("other/file.txt")]
    [InlineData("payload/../file.txt")]
    public void MaliciousQuarantineRelativePath_IsRejected(string rel)
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var store = new QuarantineStore(Path.Combine(f.BaseDir, "q"), policy, new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        WriteRawManifest(store.RootPath, "evil", MakeManifest(f.Root, f.P(@"LeagueClient\a.log"), rel));
        var ex = Assert.Throws<QuarantineFormatException>(() => store.Restore("evil", new RestoreOptions()));
        Assert.NotNull(ex.Message);
        Assert.False(File.Exists(f.P(@"LeagueClient\a.log")));
        Assert.NotNull(Assert.Single(store.ListSessions()).Error);
    }

    [Fact]
    public void MaliciousOriginalPath_AndUnsupportedSchema_AreRejected()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        string qroot = Path.Combine(f.BaseDir, "q");
        var store = new QuarantineStore(qroot, policy, new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        WriteRawManifest(qroot, "relative-original", MakeManifest(f.Root, @"LeagueClient\evil.txt", "payload/x.txt"));
        var ex1 = Assert.Throws<QuarantineFormatException>(() => store.Restore("relative-original", new RestoreOptions()));
        Assert.Contains("绝对路径", ex1.Message);
        WriteRawManifest(qroot, "traversal-original", MakeManifest(f.Root, f.Root + @"\..\evil.txt", "payload/x.txt"));
        Assert.Throws<QuarantineFormatException>(() => store.Restore("traversal-original", new RestoreOptions()));
        WriteRawManifest(qroot, "bad-schema", MakeManifest(f.Root, f.P(@"LeagueClient\a.log"), "payload/x.txt", schema: 2));
        var ex3 = Assert.Throws<QuarantineFormatException>(() => store.Restore("bad-schema", new RestoreOptions()));
        Assert.Contains("不兼容", ex3.Message);
        Assert.Throws<QuarantineFormatException>(() => store.Restore("../../outside", new RestoreOptions()));
        Assert.Throws<QuarantineFormatException>(() => store.Restore("no-such-session", new RestoreOptions()));
    }

    [Fact]
    public void Clear_IsExplicitOnly_AndPermanentlyDeletesSessions()
    {
        var (f, policy, store, report) = CleanClientLogs(2);
        using var _f = f;
        string sessionId = report.QuarantineSessionId!;
        string sessionDir = Path.Combine(store.RootPath, "sessions", sessionId);
        var before = Assert.Single(store.ListSessions());
        Assert.True(Directory.Exists(sessionDir));

        // 恢复预演与校验均不会删除隔离文件。
        store.Verify(sessionId);
        Assert.True(Directory.Exists(sessionDir));

        var cleared = store.DeleteSession(sessionId);
        Assert.Equal(1, cleared.DeletedSessions);
        Assert.Equal(before.Entries.Count, cleared.DeletedEntries);
        Assert.Equal(report.FreedBytes, cleared.DeletedBytes);
        Assert.False(Directory.Exists(sessionDir));
        Assert.Empty(store.ListSessions());
        Assert.Equal(0, store.ClearAll().DeletedSessions);

        // 再次清理并整库清空。
        File.WriteAllText(f.P(@"LeagueClient\a.log"), "again");
        File.WriteAllText(f.P(@"LeagueClient\b.log"), "again-b");
        var again = TestKit.Run(TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id == "logs.leagueclient"), store, policy, new FakeGuard(), time: new FixedTimeProvider());
        Assert.Equal(1, again.Succeeded);
        Assert.Single(store.ListSessions());
        var all = store.ClearAll();
        Assert.Equal(1, all.DeletedSessions);
        Assert.True(all.DeletedEntries >= 2);
        Assert.Empty(store.ListSessions());
        Assert.Empty(Directory.GetDirectories(Path.Combine(store.RootPath, "sessions")));
        // 只有清除会永久删除：原位置文件仍不在，无法再恢复。
        Assert.False(File.Exists(f.P(@"LeagueClient\a.log")));
    }

    [Fact]
    public void ClearAll_DoesNotFollowReparseLinks()
    {
        var (f, _, store, _) = CleanClientLogs(1);
        using var _f = f;
        string outside = Path.Combine(f.BaseDir, "outside-precious");
        Directory.CreateDirectory(outside);
        string precious = Path.Combine(outside, "precious.txt");
        File.WriteAllText(precious, "do-not-delete");
        string sessions = Path.Combine(store.RootPath, "sessions");
        string link = Path.Combine(sessions, "link-session");
        if (!TempFixture.TryCreateJunction(link, outside)) return;
        store.ClearAll();
        Assert.True(File.Exists(precious));
        Assert.Equal("do-not-delete", File.ReadAllText(precious));
        Assert.False(Directory.Exists(link));
        Assert.Empty(store.ListSessions());
    }
}

