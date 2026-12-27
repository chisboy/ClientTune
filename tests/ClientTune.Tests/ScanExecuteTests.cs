using ClientTune.Core;
using Xunit;

namespace ClientTune.Tests;

public class ScannerTests
{
    [Fact]
    public void Scan_CountsNestedReadonlyFiles_IgnoresReparseLinks_AndWritesNothing()
    {
        using var f = new TempFixture();
        f.Add(@"Game\Logs\a.log", "1234567890");
        f.Add(@"Game\Logs\sub\b.log", "12345678901234567890", readOnly: true);
        f.Dir(@"Game\Logs\empty");
        f.Add(@"Game\Logs\keep.dll", "dll-contents");
        string external = Path.Combine(f.BaseDir, "external-big");
        Directory.CreateDirectory(external);
        File.WriteAllText(Path.Combine(external, "huge.log"), new string('x', 100000));
        TempFixture.TryCreateJunction(f.P(@"Game\Logs\link"), external);
        string before = TempFixture.Snapshot(f.BaseDir);

        var policy = TestKit.Policy(f);
        var scanner = new Scanner(policy);
        var scanned = scanner.ScanAsync(f.Root, new ItemCatalog().Items).GetAwaiter().GetResult();
        var logs = scanned.Single(s => s.Definition.Id == "logs.game");
        Assert.True(logs.Exists);
        Assert.Equal(2, logs.FileCount);
        Assert.Equal(30, logs.Bytes);
        Assert.False(logs.PermissionLimited);
        Assert.Equal(before, TempFixture.Snapshot(f.BaseDir));
        Assert.False(Directory.Exists(Path.Combine(f.BaseDir, "quarantine")));

        // 不存在的条目不计入存在；目录中的受保护研究项已移除，执行层仍拒绝合成受保护条目。
        Assert.False(scanned.Single(s => s.Definition.Id == "logs.launcher").Exists);
        f.Add(@"TCLS\TenProtect\Tenio\engine.bin", "engine");
        var again = scanner.ScanAsync(f.Root, new ItemCatalog().Items).GetAwaiter().GetResult();
        Assert.DoesNotContain(again, s => s.Definition.IsProtected);
        Assert.DoesNotContain(again, s => s.Definition.Id.StartsWith("protected.", StringComparison.Ordinal));
        var synthetic = new CleanItemDefinition("research.synthetic", "x", "x", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, @"TCLS\TenProtect\Tenio", null, true, false, "t", "t", null, true);
        var research = scanner.ScanAsync(f.Root, new[] { synthetic }).GetAwaiter().GetResult().Single();
        Assert.True(research.Exists);
        Assert.False(research.Supported);
    }

    [Fact]
    public void Scan_NonRecursivePatterns_AndEmptyDirectories()
    {
        using var f = new TempFixture();
        f.Add(@"LeagueClient\a.log", "111");
        f.Add(@"LeagueClient\b.log", "2222");
        f.Add(@"LeagueClient\sub\c.log", "should-not-count");
        f.Add(@"LeagueClient\d.txt", "txt");
        f.Add(@"TCLS\x.tmp", "t");
        f.Add(@"TCLS\y.bak", "b");
        f.Add(@"TCLS\config\z.bak", "bb");
        f.Add(@"TCLS\config\w.tmp", "ttt");
        f.Dir(@"Cross\Log");

        var scanned = new Scanner(TestKit.Policy(f)).ScanAsync(f.Root, new ItemCatalog().Items).GetAwaiter().GetResult();
        var clientLogs = scanned.Single(s => s.Definition.Id == "logs.leagueclient");
        Assert.Equal(2, clientLogs.FileCount);
        Assert.Equal(7, clientLogs.Bytes);
        var tmp = scanned.Single(s => s.Definition.Id == "tmp.tcls");
        Assert.Equal(1, tmp.FileCount);
        var bak = scanned.Single(s => s.Definition.Id == "bak.tcls");
        Assert.Equal(2, bak.FileCount);
        Assert.Equal(3, bak.Bytes);
        var cfgTmp = scanned.Single(s => s.Definition.Id == "tmp.tcls_config");
        Assert.Equal(1, cfgTmp.FileCount);
        Assert.False(scanned.Single(s => s.Definition.Id == "logs.cross").Exists);
    }

    [Fact]
    public void Scan_AttributeReadFailure_IsCounted_AsPermissionLimited()
    {
        using var f = new TempFixture();
        f.Add(@"Game\Logs\a.log", "12345");
        f.Add(@"Game\Logs\sub\b.log", "1234567");
        var policy = new FaultyAttributePolicy(f.Env, f.P(@"Game\Logs\sub"));
        var scanned = new Scanner(policy).ScanAsync(f.Root, new[] { new ItemCatalog().Find("logs.game")! }).GetAwaiter().GetResult();
        var logs = scanned[0];
        Assert.True(logs.PermissionLimited);
        Assert.Equal(1, logs.FileCount);
        Assert.Equal(5, logs.Bytes);
        Assert.Contains("属性读取失败", logs.Note);
    }

}

public class ExecuteTests
{
    private static TempFixture BuildRichFixture()
    {
        var f = new TempFixture();
        f.Add(@"LeagueClient\LeagueClient.log", "log-one");
        f.Add(@"LeagueClient\a.log", "log-two-data", readOnly: true);
        f.Add(@"LeagueClient\sub\nested.log", "nested-not-matched");
        f.Add(@"Game\Logs\game1.log", "game-log-1");
        f.Add(@"Game\Logs\sub\duo.log", "game-log-2");
        f.Dir(@"Game\Logs\empty");
        f.Add(@"tiny_cache\c.dat", "cache-contents");
        f.Add(@"tiny_cache\deep\d.bin", "deeper-cache");
        f.Dir(@"tiny_cache\emptydir");
        f.Add(@"Launcher\TinyDL.exe.bak", "old-downloader");
        f.Add(@"Launcher\crash_report_helper.dll.bak", "old-crash-helper");
        f.Add(@"TCLS\a.bak", "bak-a");
        f.Add(@"TCLS\config\b.bak", "bak-b");
        f.Add(@"TCLS\x.tmp", "tmp-x");
        f.Add(@"TCLS\keep.txt", "keep");
        f.Add(@"TCLS\config\keep.cfg", "cfg");
        f.Add(@"Cross\addon.txt", "addon-text");
        f.Add(@"Cross\addon.exe", "MZ-ADDON");
        f.Add(@"Cross\sub\ShaderCache.dx11.wad.client", "WAD");
        f.Add(@"Cross\nested\x.dat", "nested-addon");
        f.Add(@"LeagueClient\FeedBack\feedback.exe", "MZ-FEEDBACK");
        return f;
    }

    [Fact]
    public void Execute_Tier01_RoundTrip_RestoresHashesAndStructure()
    {
        using var f = BuildRichFixture();
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var guard = new FakeGuard();
        string snapshotBefore = TempFixture.Snapshot(f.Root);
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Tier <= RiskTier.CachesAndBackups);

        Assert.Equal(7, plan.Entries.Count);
        var report = TestKit.Run(plan, store, policy, guard, time: new FixedTimeProvider());

        Assert.False(report.Cancelled);
        Assert.Equal(0, report.Failed);
        Assert.Equal(plan.Entries.Count, report.Succeeded);
        Assert.Equal(plan.Entries.Count, report.Attempted);
        Assert.Equal(plan.TotalBytes, report.FreedBytes);
        Assert.Equal(0, report.SkippedProtected);

        // 原位置：匹配项消失，未匹配项与无关项保留。
        Assert.False(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.False(File.Exists(f.P(@"LeagueClient\a.log")));
        Assert.True(File.Exists(f.P(@"LeagueClient\sub\nested.log")));
        Assert.True(File.Exists(f.P(@"LeagueClient\LeagueClient.exe")));
        Assert.True(Directory.Exists(f.P(@"Game\Logs")));
        Assert.False(File.Exists(f.P(@"Game\Logs\game1.log")));
        Assert.False(File.Exists(f.P(@"Game\Logs\sub\duo.log")));
        Assert.False(Directory.Exists(f.P(@"Game\Logs\empty")));
        Assert.False(Directory.Exists(f.P(@"tiny_cache")));
        Assert.False(File.Exists(f.P(@"Launcher\TinyDL.exe.bak")));
        Assert.False(File.Exists(f.P(@"Launcher\crash_report_helper.dll.bak")));
        Assert.False(File.Exists(f.P(@"TCLS\a.bak")));
        Assert.False(File.Exists(f.P(@"TCLS\config\b.bak")));
        Assert.False(File.Exists(f.P(@"TCLS\x.tmp")));
        Assert.True(File.Exists(f.P(@"TCLS\keep.txt")));
        Assert.True(File.Exists(f.P(@"TCLS\config\keep.cfg")));
        Assert.True(Directory.Exists(f.P(@"Game\DATA\FINAL")));
        // Tier2/3 文件完全未动。
        Assert.True(File.Exists(f.P(@"Cross\addon.txt")));
        Assert.True(File.Exists(f.P(@"LeagueClient\FeedBack\feedback.exe")));

        // 隔离区：会话目录、清单与哈希全部一致。
        Assert.NotNull(report.QuarantineSessionId);
        string sessionDir = Path.Combine(store.RootPath, "sessions", report.QuarantineSessionId!);
        Assert.True(File.Exists(Path.Combine(sessionDir, "manifest.json")));
        var sessions = store.ListSessions();
        var session = Assert.Single(sessions);
        Assert.Equal(report.OperationId, session.OperationId);
        Assert.Equal(f.Root, session.GameRoot, StringComparer.OrdinalIgnoreCase);
        Assert.Null(session.Error);
        int fileEntries = 0;
        foreach (var e in session.Entries)
        {
            string payload = Path.Combine(sessionDir, e.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (e.Kind == "directory") { Assert.True(Directory.Exists(payload)); continue; }
            fileEntries++;
            Assert.True(File.Exists(payload));
            Assert.Equal(e.Bytes, new FileInfo(payload).Length);
            Assert.Equal(e.Sha256, TempFixture.Sha256(payload));
            Assert.Matches("^[0-9a-f]{64}$", e.Sha256);
        }
        Assert.Equal(plan.TotalFiles, fileEntries);
        Assert.Contains(session.Entries, e => e.Kind == "directory" && e.OriginalPath.EndsWith(@"Game\Logs\empty", StringComparison.OrdinalIgnoreCase));
        var verify = store.Verify(session.SessionId);
        Assert.Empty(verify.Problems);
        Assert.Equal(verify.Checked, verify.Ok);

        // 全量恢复：内容、哈希与目录结构回到原样。
        var restore = store.Restore(session.SessionId, new RestoreOptions { RootValidator = r => TestKit.Detector(policy).ValidateRoot(r).Passed });
        Assert.False(restore.HasConflicts);
        Assert.Empty(restore.Results.Where(r => r.Outcome is not (RestoreOutcome.Restored or RestoreOutcome.RestoredToAlternate)));
        Assert.Equal(session.Entries.Count, restore.RestoredCount);
        foreach (var e in session.Entries) Assert.Equal(e.OriginalPath, restore.Results.Single(x => x.EntryId == e.EntryId).RestoredPath);
        Assert.True(Directory.Exists(f.P(@"Game\Logs\empty")));
        Assert.Equal(snapshotBefore, TempFixture.Snapshot(f.Root));
        var second = store.Restore(session.SessionId, new RestoreOptions());
        Assert.All(second.Results, r => Assert.Equal(RestoreOutcome.AlreadyRestored, r.Outcome));
    }

    [Fact]
    public void Execute_Tier2_CountsProtectedSkips_AndOnlyMovesAllowedFiles()
    {
        using var f = BuildRichFixture();
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id == "addon.cross");
        var report = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());

        Assert.Equal(1, report.Succeeded);
        Assert.Equal(0, report.Failed);
        Assert.Equal(2, report.SkippedProtected);
        Assert.Equal(2, report.Results.Count(r => !r.IsItemLevel && r.State == ItemState.SkippedProtected));
        Assert.True(File.Exists(f.P(@"Cross\addon.exe")));
        Assert.True(File.Exists(f.P(@"Cross\sub\ShaderCache.dx11.wad.client")));
        Assert.False(File.Exists(f.P(@"Cross\addon.txt")));
        Assert.False(File.Exists(f.P(@"Cross\nested\x.dat")));
        var session = Assert.Single(store.ListSessions());
        Assert.Equal(2, session.Entries.Count(e => e.Kind == "file"));
        Assert.Contains(session.Entries, e => e.OriginalPath.EndsWith(@"Cross\addon.txt", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(22, report.FreedBytes); // "addon-text"(10) + "nested-addon"(12)
    }

    [Fact]
    public void Execute_Tier3_BlockedWhenRelatedProcessIsRunning()
    {
        using var f = BuildRichFixture();
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var guard = new FakeGuard();
        guard.Processes.Add(new RunningProcessInfo("LeagueClient", 4242, null));
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id is "addon.cross" or "addon.feedback");
        var report = TestKit.Run(plan, store, policy, guard, time: new FixedTimeProvider());
        Assert.Equal(0, report.Succeeded);
        Assert.Equal(0, report.Failed);
        Assert.Equal(plan.Entries.Count, report.SkippedNotAllowed);
        Assert.True(File.Exists(f.P(@"Cross\addon.txt")));
        Assert.True(File.Exists(f.P(@"LeagueClient\FeedBack\feedback.exe")));
        Assert.Empty(store.ListSessions());
        Assert.False(Directory.Exists(store.RootPath));
    }

    [Fact]
    public void Execute_OccupiedFile_IsSkipped_OthersContinue()
    {
        using var f = BuildRichFixture();
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id == "logs.leagueclient");
        using (var hold = new FileStream(f.P(@"LeagueClient\LeagueClient.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var report = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());
            Assert.Equal(1, report.Succeeded);
            Assert.Equal(0, report.Failed);
            Assert.Equal(1, report.SkippedOccupied);
            Assert.True(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
            Assert.False(File.Exists(f.P(@"LeagueClient\a.log")));
            Assert.Equal(12, report.FreedBytes);
            var session = Assert.Single(store.ListSessions());
            var moved = Assert.Single(session.Entries);
            string payload = Path.Combine(store.RootPath, "sessions", session.SessionId, moved.QuarantineRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal("log-two-data", File.ReadAllText(payload));
        }
    }

    [Fact]
    public void Execute_PreCancelled_DoesNothing_AndCancellationMidwayStopsNewMoves()
    {
        using var f = BuildRichFixture();
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id is "logs.leagueclient" or "logs.game" or "tmp.tcls");
        Assert.Equal(3, plan.Entries.Count);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = TestKit.Run(plan, store, policy, new FakeGuard(), cts.Token, time: new FixedTimeProvider());
        Assert.True(cancelled.Cancelled);
        Assert.Equal(0, cancelled.Succeeded);
        Assert.Equal(0, cancelled.FreedBytes);
        Assert.Equal(3, cancelled.CancelledItems);
        Assert.True(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.False(Directory.Exists(store.RootPath));

        using var cts2 = new CancellationTokenSource();
        var progress = new SyncProgress<ExecutionProgress>(p => { if (p.Index == 1) cts2.Cancel(); });
        var partial = TestKit.Run(plan, store, policy, new FakeGuard(), cts2.Token, progress, time: new FixedTimeProvider());
        Assert.True(partial.Cancelled);
        Assert.Equal(1, partial.Succeeded);
        Assert.Equal(2, partial.CancelledItems);
        Assert.False(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
        Assert.True(File.Exists(f.P(@"Game\Logs\game1.log")));
        Assert.True(File.Exists(f.P(@"TCLS\x.tmp")));
        Assert.Equal(19, partial.FreedBytes);
    }

    [Fact]
    public void Execute_SecondWriter_IsRejectedByMutex_AndSucceedsAfterRelease()
    {
        using var f = BuildRichFixture();
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id == "logs.leagueclient");
        // 由独立持有者线程占用互斥量，模拟另一个正在写入的实例（命名互斥量具有线程亲和性）。
        using var gate = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var holder = Task.Run(() => { using (store.AcquireWriterLock()) { gate.Set(); release.Wait(TimeSpan.FromSeconds(30)); } });
        gate.Wait();
        try
        {
            var busy = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());
            Assert.True(busy.Succeeded == 0, $"succeeded={busy.Succeeded} failed={busy.Failed} cancelled={busy.Cancelled} results=" + string.Join(" | ", busy.Results.Select(r => r.ItemId + ":" + r.State + ":" + r.Message)) + $" storeRoot={store.RootPath}");
            Assert.Equal(1, busy.Failed);
            Assert.Contains("另一个实例", busy.FailedItems[0].Message);
            Assert.True(File.Exists(f.P(@"LeagueClient\LeagueClient.log")));
            var other = Task.Run(() => { try { using var l = store.AcquireWriterLock(); return false; } catch (QuarantineBusyException) { return true; } });
            Assert.True(other.GetAwaiter().GetResult());
        }
        finally { release.Set(); holder.GetAwaiter().GetResult(); }
        var ok = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());
        Assert.Equal(1, ok.Succeeded);
    }

    [Fact]
    public void Execute_ExternalComponent_MovesAndRestores()
    {
        using var f = new TempFixture();
        string extDir = Path.Combine(f.Env.ProgramFilesX86, "yxq_nethelper");
        Directory.CreateDirectory(Path.Combine(extDir, "bin"));
        File.WriteAllText(Path.Combine(extDir, "helper.exe"), "HELPER");
        File.WriteAllText(Path.Combine(extDir, "bin", "data.bin"), "DATA");
        Directory.CreateDirectory(Path.Combine(extDir, "empty"));
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var guard = new FakeGuard();
        var scanned = new Scanner(policy).ScanAsync(f.Root, new ItemCatalog().Items).GetAwaiter().GetResult();
        var ext = scanned.Single(s => s.Definition.Id == "risky.yxq_nethelper");
        Assert.True(ext.Exists);
        Assert.Equal(2, ext.FileCount);
        Assert.False(ext.Definition.DefaultSelected);
        var plan = new CleanPlan(f.Root, new[] { new PlannedEntry(ext.Definition, policy.GetTargetPaths(ext.Definition, f.Root), ext.Bytes, ext.FileCount) }, RiskTier.ExecutableOrExternal);
        var report = TestKit.Run(plan, store, policy, guard, time: new FixedTimeProvider());
        Assert.Equal(1, report.Succeeded);
        Assert.False(Directory.Exists(extDir));
        // 游戏根被移除后，恢复应被拒绝。
        string aside = Path.Combine(f.BaseDir, "root-moved-aside");
        Directory.Move(f.Root, aside);
        var refused = store.Restore(report.QuarantineSessionId!, new RestoreOptions());
        Assert.All(refused.Results, r => Assert.Equal(RestoreOutcome.RefusedInvalid, r.Outcome));
        Directory.CreateDirectory(f.Root);
        // 根重新出现但不通过四重校验 → 依然拒绝。
        var refused2 = store.Restore(report.QuarantineSessionId!, new RestoreOptions());
        Assert.All(refused2.Results, r => Assert.Equal(RestoreOutcome.RefusedInvalid, r.Outcome));
        Directory.Delete(f.Root);
        Directory.Move(aside, f.Root);
        var restored = store.Restore(report.QuarantineSessionId!, new RestoreOptions { RootValidator = r => TestKit.Detector(policy).ValidateRoot(r).Passed });
        int entryCount = store.ListSessions().Single(s => s.SessionId == report.QuarantineSessionId).Entries.Count;
        Assert.True(restored.RestoredCount == entryCount, $"restored={restored.RestoredCount}/{entryCount}; " + string.Join(" || ", restored.Results.Select(r => r.ItemId + ":" + r.Outcome + ":" + r.Message)));
        Assert.Equal("HELPER", File.ReadAllText(Path.Combine(extDir, "helper.exe")));
        Assert.Equal("DATA", File.ReadAllText(Path.Combine(extDir, "bin", "data.bin")));
        Assert.True(Directory.Exists(Path.Combine(extDir, "empty")));
    }
}
