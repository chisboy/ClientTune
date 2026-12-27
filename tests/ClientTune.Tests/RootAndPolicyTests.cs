using ClientTune.Core;
using Xunit;

namespace ClientTune.Tests;

public class RootDetectionTests
{
    [Fact]
    public void FourFeatures_AllPass_SubdirectoryIsResolvedUpward()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var detector = TestKit.Detector(policy);

        var evidence = detector.ValidateRoot(f.Root);
        Assert.True(evidence.Passed);
        Assert.Empty(evidence.Failures);
        Assert.Equal("TCLS", evidence.LauncherEntryKind);

        var fromSub = detector.TryResolve(f.P("LeagueClient"), "手动选择", out var subEvidence);
        Assert.NotNull(fromSub);
        Assert.Equal(f.Root, fromSub!.Path, StringComparer.OrdinalIgnoreCase);
        Assert.True(subEvidence.Passed);
        Assert.Contains("上溯", fromSub.Source);
        Assert.Equal(f.Root, detector.TryResolve(f.P(@"Game"), "手动选择", out _)!.Path, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void LauncherEntry_RiotAlternative_Passes_AndMissingBothFails()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var detector = TestKit.Detector(policy);
        File.Delete(f.P(@"TCLS\client.exe"));
        var ev = detector.ValidateRoot(f.Root);
        Assert.False(ev.Passed);
        Assert.True(ev.HasLauncherEntry == false);
        Assert.Contains(ev.Failures, m => m.Contains("TCLS\\client.exe"));

        f.Add(@"Riot Client\Riot Client.exe", "MZ-RIOT");
        ev = detector.ValidateRoot(f.Root);
        Assert.True(ev.Passed);
        Assert.Equal("Riot", ev.LauncherEntryKind);
    }

    [Theory]
    [InlineData(@"LeagueClient\LeagueClient.exe", "LeagueClient\\LeagueClient.exe")]
    [InlineData(@"Game\League of Legends.exe", "League of Legends.exe")]
    [InlineData(@"TCLS\client.exe", "TCLS\\client.exe")]
    public void MissingFeature_ReportsExactFailure(string relFile, string expectedInMessage)
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var detector = TestKit.Detector(policy);
        File.Delete(f.P(relFile));
        var ev = detector.ValidateRoot(f.Root);
        Assert.False(ev.Passed);
        Assert.Contains(ev.Failures, m => m.Contains(expectedInMessage));
    }

    [Fact]
    public void MissingFinalDirectory_IsReported()
    {
        using var f = new TempFixture();
        Directory.Delete(f.P(@"Game\DATA\FINAL"));
        var ev = TestKit.Detector(TestKit.Policy(f)).ValidateRoot(f.Root);
        Assert.False(ev.Passed);
        Assert.False(ev.HasFinalDir);
        Assert.Contains(ev.Failures, m => m.Contains("FINAL"));
    }

    [Fact]
    public void UnrelatedDirectory_IsRejected()
    {
        using var f = new TempFixture();
        string unrelated = Path.Combine(f.BaseDir, "unrelated");
        Directory.CreateDirectory(unrelated);
        File.WriteAllText(Path.Combine(unrelated, "readme.txt"), "x");
        var detector = TestKit.Detector(TestKit.Policy(f));
        Assert.False(detector.ValidateRoot(unrelated).Passed);
        Assert.Null(detector.TryResolve(unrelated, "手动", out var ev));
        Assert.Equal(4, ev.Failures.Length);
    }

    [Fact]
    public void MultipleValidRoots_RemainAmbiguous_RegardlessOfLogDirectories()
    {
        using var f = new TempFixture();
        string second = Path.Combine(f.BaseDir, "second");
        TempFixture.CreateSkeleton(second);
        var policy = TestKit.Policy(f);
        var detector = TestKit.Detector(policy, new FakeSource(f.Root, second));
        var first = detector.Detect();
        Assert.Equal(2, first.Candidates.Count);
        Assert.True(first.IsTie);
        Assert.NotNull(first.Best);
        var expectedOrder = first.Candidates.Select(c => c.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expectedOrder, first.Candidates.Select(c => c.Path));
        Assert.Equal(expectedOrder[0], first.Best!.Path, StringComparer.OrdinalIgnoreCase);

        Directory.CreateDirectory(Path.Combine(second, @"Game\Logs"));
        Directory.CreateDirectory(Path.Combine(second, @"TCLS\log"));
        var withLogs = detector.Detect();
        Assert.True(withLogs.IsTie);
        Assert.Equal(expectedOrder, withLogs.Candidates.Select(c => c.Path));
        Assert.Equal(expectedOrder[0], withLogs.Best!.Path, StringComparer.OrdinalIgnoreCase);

        var unique = TestKit.Detector(policy, new FakeSource(second)).Detect();
        Assert.False(unique.IsTie);
        Assert.Single(unique.Candidates);
        Assert.Equal(second, unique.Best!.Path, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void InvalidRootShapes_AreRejected()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        Assert.Null(policy.NormalizeRoot(@"\\server\share\League"));
        Assert.Null(policy.NormalizeRoot(@"C:"));
        Assert.Null(policy.NormalizeRoot(@"C:\Games\..\League"));
        Assert.Null(policy.NormalizeRoot(@"\\?\C:\Games\League"));
        Assert.Null(policy.NormalizeRoot(""));
        var ev = TestKit.Detector(policy).ValidateRoot(@"\\server\share\League");
        Assert.False(ev.Passed);
    }

    [Fact]
    public void ReparsePointRoot_IsRejected()
    {
        using var f = new TempFixture();
        string link = Path.Combine(f.BaseDir, "junction-root");
        if (!TempFixture.TryCreateJunction(link, f.Root)) return; // 环境不支持创建 junction 时跳过
        var detector = TestKit.Detector(TestKit.Policy(f));
        var ev = detector.ValidateRoot(link);
        Assert.False(ev.Passed);
        Assert.Contains(ev.Failures, m => m.Contains("重解析点"));
    }
}

public class PathPolicyTests
{
    private static readonly ItemCatalog Catalog = new();

    [Fact]
    public void Traversal_OutOfRoot_AndUndeclaredPaths_AreDenied()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var def = Catalog.Find("logs.leagueclient")!;
        Assert.True(policy.Evaluate(def, f.P(@"LeagueClient\a.log"), f.Root).Allowed);
        var traversal = policy.Evaluate(def, f.P(@"LeagueClient\..\..\outside.log"), f.Root);
        Assert.False(traversal.Allowed);
        Assert.Equal(ItemState.SkippedOutOfRoot, traversal.DenyState);
        var outside = policy.Evaluate(def, Path.Combine(f.BaseDir, "outside.log"), f.Root);
        Assert.False(outside.Allowed);
        Assert.Equal(ItemState.SkippedOutOfRoot, outside.DenyState);
        var other = policy.Evaluate(def, f.P(@"Cross\a.log"), f.Root);
        Assert.False(other.Allowed);
        var relative = policy.Evaluate(def, @"LeagueClient\a.log", f.Root);
        Assert.False(relative.Allowed);
        Assert.Equal(ItemState.SkippedOutOfRoot, relative.DenyState);
    }

    [Theory]
    [InlineData("evil.dll")]
    [InlineData("evil.exe")]
    [InlineData("evil.wad")]
    [InlineData("evil.wad.client")]
    [InlineData("evil.vfs")]
    [InlineData("ShaderCache.dx11.wad.client")]
    [InlineData("ShaderCache_build.log")]
    public void VetoTable_BlocksProtectedNames_EvenInsideWhitelistedDirectories(string fileName)
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var logsGame = Catalog.Find("logs.game")!;
        var verdict = policy.Evaluate(logsGame, f.P(@"Game\Logs\" + fileName), f.Root);
        Assert.False(verdict.Allowed);
        Assert.Equal(ItemState.SkippedProtected, verdict.DenyState);
        var clientLogs = Catalog.Find("logs.leagueclient")!;
        Assert.False(policy.Evaluate(clientLogs, f.P(@"LeagueClient\" + fileName), f.Root).Allowed);
    }

    [Fact]
    public void ExactBakExceptions_Pass_ButGenericWildcardsNeverDo()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var tiny = Catalog.Find("bak.tinydl")!;
        Assert.True(policy.Evaluate(tiny, f.P(@"Launcher\TinyDL.exe.bak"), f.Root).Allowed);
        Assert.False(policy.Evaluate(tiny, f.P(@"Launcher\Other.exe.bak"), f.Root).Allowed);
        Assert.False(policy.Evaluate(tiny, f.P(@"Launcher\TinyDL.exe"), f.Root).Allowed);
        var crash = Catalog.Find("bak.crashreporter")!;
        Assert.True(policy.Evaluate(crash, f.P(@"Launcher\crash_report_helper.dll.bak"), f.Root).Allowed);
        Assert.False(policy.Evaluate(crash, f.P(@"Launcher\crash_report_helper.dll"), f.Root).Allowed);
        var bak = Catalog.Find("bak.tcls")!;
        Assert.True(policy.Evaluate(bak, f.P(@"TCLS\old.bak"), f.Root).Allowed);
        Assert.True(policy.Evaluate(bak, f.P(@"TCLS\config\old.bak"), f.Root).Allowed);
        Assert.False(policy.Evaluate(bak, f.P(@"TCLS\config\deep\old.bak"), f.Root).Allowed);
        Assert.False(policy.Evaluate(bak, f.P(@"TCLS\config\client.exe"), f.Root).Allowed);
        // 未声明的通配放行不存在：把模式改为 *.exe 的伪造条目必须被拒。
        var fakeExe = new CleanItemDefinition("fake.exe", "x", "x", RiskTier.LogsAndTemp, CleanActionKind.DeleteMatchingFiles, "TCLS", "*.exe", true, false, "t", "t");
        var v = policy.Evaluate(fakeExe, f.P(@"TCLS\client.exe"), f.Root);
        Assert.False(v.Allowed);
        Assert.Equal(ItemState.SkippedNotAllowed, v.DenyState);
    }

    [Fact]
    public void Tier3NamedExceptions_PassOnlyByIdAndDeclaredScope()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        Assert.True(policy.Evaluate(Catalog.Find("risky.tpdownload")!, f.P(@"Game\TPDownload.dll"), f.Root).Allowed);
        Assert.True(policy.Evaluate(Catalog.Find("risky.qbblink_browser")!, f.P(@"TCLS\QBBlink\tgp_minibrowser.exe"), f.Root).Allowed);
        var wg = Catalog.Find("risky.wegame_launcher")!;
        Assert.True(policy.Evaluate(wg, f.P(@"WeGameLauncher"), f.Root).Allowed);
        Assert.True(policy.Evaluate(wg, f.P(@"WeGameLauncher\bin\launcher.exe"), f.Root).Allowed);
        Assert.False(policy.Evaluate(wg, f.P(@"LeagueClient\LeagueClient.exe"), f.Root).Allowed);
        // 同一受保护文件名，对未声明它的条目依然被否决。
        Assert.False(policy.Evaluate(Catalog.Find("logs.game")!, f.P(@"Game\TPDownload.dll"), f.Root).Allowed);
        var fakePlaceholder = new CleanItemDefinition("x", "x", "x", RiskTier.TencentAddons, CleanActionKind.ReplaceWithPlaceholder, "Cross", null, true, false, "t", "t");
        Assert.False(policy.Evaluate(fakePlaceholder, f.P(@"Cross\a.txt"), f.Root).Allowed);
    }

    [Fact]
    public void NeverTouchAreas_AreVetoedRegardlessOfWhitelist()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        CleanItemDefinition Def(string rel, string? pattern = null) => new("test.fake", "x", "x", RiskTier.LogsAndTemp, pattern == null ? CleanActionKind.DeleteContentsKeepDirectory : CleanActionKind.DeleteMatchingFiles, rel, pattern, true, false, "t", "t");
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(Def(@"Game\DATA\FINAL"), f.P(@"Game\DATA\FINAL"), f.Root).DenyState);
        Assert.Equal("NEVER_TOUCH", policy.Evaluate(Def(@"Game\DATA\FINAL"), f.P(@"Game\DATA\FINAL\x.bin"), f.Root).Code);
        foreach (var dir in new[] { @"TFT", @"LeagueClient\Plugins", @"Game\Config", @"Riot Client Data\Metadata", @"Launcher\qbblinktrial" })
        {
            var v = policy.Evaluate(Def(dir), f.P(dir + @"\file.txt"), f.Root);
            Assert.False(v.Allowed);
            Assert.Equal(ItemState.SkippedProtected, v.DenyState);
        }
        foreach (var rel in new[] { @"TCLS\TenProtect\x.log", @"TCLS\tenprotect\TP\x.log", @"TCLS\TenProtect\Tenio\x.log", @"LeagueClient\AntiCheatExpert\x.log", @"LeagueClient\Local Storage\x.log", @"LeagueClient\Cookies\x.log", @"Data\rail_files\x.log", @"Riot Client Data\User Data\config.log" })
        {
            string target = f.P(rel);
            string parent = Path.GetDirectoryName(target)!;
            string name = Path.GetFileName(target);
            var v = policy.Evaluate(Def(Path.GetRelativePath(f.Root, parent), "*.log"), target, f.Root);
            Assert.False(v.Allowed);
            Assert.Equal(ItemState.SkippedProtected, v.DenyState);
        }
    }

    [Fact]
    public void LoginLogDirectory_IsAllowed_WhileAccountConfigIsNot()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var def = Catalog.Find("logs.riotlogin")!;
        Assert.True(policy.Evaluate(def, f.P(@"Riot Client Data\User Data\Logs\login.log"), f.Root).Allowed);
        Assert.False(policy.Evaluate(def, f.P(@"Riot Client Data\User Data\config.dat"), f.Root).Allowed);
    }

    [Fact]
    public void ProtectedResearchItems_AreRemoved_WhileProtectionRulesRemain()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        Assert.Null(Catalog.Find("protected.tenprotect_tenio"));
        Assert.Null(Catalog.Find("protected.tenprotect_tphelper_tenio"));
        Assert.DoesNotContain(Catalog.Items, i => i.IsProtected);
        var research = new CleanItemDefinition("research.synthetic", "x", "x", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, @"TCLS\TenProtect\Tenio", null, true, false, "t", "t", null, true);
        Assert.True(research.IsProtected);
        Assert.False(research.DefaultSelected);
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(research, f.P(@"TCLS\TenProtect\Tenio"), f.Root).DenyState);
        var pathRule = new CleanItemDefinition("research.path", "x", "x", RiskTier.TencentAddons, CleanActionKind.DeleteContentsKeepDirectory, @"TCLS\TenProtect\Tenio", null, true, false, "t", "t");
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(pathRule, f.P(@"TCLS\TenProtect\Tenio"), f.Root).DenyState);
    }

    [Fact]
    public void ExternalComponent_OnlyAllowedUnderResolvedProgramFiles()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var def = Catalog.Find("risky.yxq_nethelper")!;
        Assert.True(def.External);
        string expected = Path.Combine(f.Env.ProgramFilesX86, "yxq_nethelper", "helper.exe");
        Assert.True(policy.Evaluate(def, expected, f.Root).Allowed);
        Assert.False(policy.Evaluate(def, Path.Combine(f.BaseDir, "elsewhere", "helper.exe"), f.Root).Allowed);
        var unrelated = new CleanItemDefinition("risky.other", "x", "x", RiskTier.ExecutableOrExternal, CleanActionKind.MoveSingleDirectory, "{ProgramFilesX86}\\other", null, true, false, "t", "t", null, false, true);
        Assert.False(policy.Evaluate(unrelated, Path.Combine(f.Env.ProgramFilesX86, "other", "a.exe"), f.Root).Allowed);
        // 同一外部路径换一个条目 Id 也不允许。
        var spoof = new CleanItemDefinition("logs.game", "x", "x", RiskTier.LogsAndTemp, CleanActionKind.MoveSingleDirectory, "{ProgramFilesX86}\\yxq_nethelper", null, true, false, "t", "t", null, false, true);
        Assert.False(policy.Evaluate(spoof, expected, f.Root).Allowed);
    }

    [Fact]
    public void Catalog_DefaultSelection_FollowsTierRules()
    {
        Assert.Equal(23, TestKit.Tier01Ids.Length);
        foreach (var id in TestKit.Tier01Ids)
        {
            var d = Catalog.Find(id);
            Assert.NotNull(d);
            Assert.True(d!.DefaultSelected, id + " 应默认选中");
            Assert.False(d.IsRisky);
        }
        foreach (var d in Catalog.Items.Where(i => i.Tier >= RiskTier.TencentAddons))
        {
            Assert.False(d.DefaultSelected, d.Id + " 不得默认选中");
            Assert.True(d.IsRisky);
        }
        Assert.Equal(13, Catalog.Items.Count(i => i.Tier == RiskTier.LogsAndTemp));
        Assert.Equal(10, Catalog.Items.Count(i => i.Tier == RiskTier.CachesAndBackups));
        Assert.Equal(10, Catalog.Items.Count(i => i.Tier == RiskTier.TencentAddons && !i.IsProtected));
        Assert.Equal(4, Catalog.Items.Count(i => i.Tier == RiskTier.ExecutableOrExternal));
        Assert.Equal(0, Catalog.Items.Count(i => i.IsProtected));
        Assert.Equal(37, Catalog.Items.Count);
        Assert.NotNull(Catalog.Find("addon.feedback"));
        Assert.Equal(CleanActionKind.MoveSingleDirectory, Catalog.Find("addon.feedback")!.Kind);
    }

    [Fact]
    public void NewTier01Entries_AreDeclaredAndKeepProtectedFilesVetoed()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var added = new Dictionary<string, string>
        {
            ["logs.leagueclient_logs"] = @"LeagueClient\Logs",
            ["logs.tcls_tlog"] = @"TCLS\TLog",
            ["logs.riotclient_logs"] = @"Riot Client\Logs",
            ["logs.cross_tlog"] = @"Cross\TLog",
            ["logs.game_saved"] = @"Game\Saved\Logs",
            ["cache.leagueclient"] = @"LeagueClient\Cache",
            ["cache.riotclient"] = @"Riot Client\Cache",
            ["cache.qbblink"] = @"TCLS\QBBlink\Cache",
            ["crash.leagueclient"] = @"LeagueClient\Crashpad\reports",
            ["crash.riotclient"] = @"Riot Client\Crashpad\reports",
        };
        foreach (var (id, rel) in added)
        {
            var def = Catalog.Find(id);
            Assert.NotNull(def);
            Assert.True(def!.DefaultSelected, id);
            Assert.False(def.IsProtected || def.IsRisky, id);
            Assert.Contains(def.Kind, new[] { CleanActionKind.DeleteFilesRecursiveKeepTree, CleanActionKind.DeleteDirectoryTree, CleanActionKind.DeleteContentsKeepDirectory });
            Assert.True(policy.Evaluate(def, Path.Combine(f.Root, rel, "sample.txt"), f.Root).Allowed, id);
            Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(def, Path.Combine(f.Root, rel, "protected.dll"), f.Root).DenyState);
        }
        // 新增日志/缓存条目未引入通配，不会扩大 *.log/*.tmp/*.bak 白名单。
        Assert.All(Catalog.Items.Where(i => added.ContainsKey(i.Id)), d => Assert.Null(d.SearchPattern));
    }
}
