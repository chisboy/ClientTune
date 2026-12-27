using System.Text.Json;
using ClientTune.Core;
using ClientTune.Infrastructure;
using ClientTune.Infrastructure.Cli;
using Xunit;

namespace ClientTune.Tests;

/// <summary>WeGame 双平台策略回归：目录识别、27 项白名单、活动日志保留、只删文件保留目录结构、隔离恢复与 CLI。</summary>
public class WeGameTests
{
    private static string MakeWeGameRoot(TempFixture f, string name = "WeGame 测试")
    {
        string wg = Path.Combine(f.BaseDir, name);
        Directory.CreateDirectory(wg);
        TempFixture.Write(wg, "wegame.exe", "MZ-WG");
        TempFixture.Write(wg, "wgcore.dll", "CORE");
        Directory.CreateDirectory(Path.Combine(wg, "apps"));
        Directory.CreateDirectory(Path.Combine(wg, "data"));
        return wg;
    }

    [Fact]
    public void Catalog_Has27WeGameItems_MixedTiers_UniqueIds()
    {
        var cat = new WeGameCatalog();
        Assert.Equal(27, cat.Items.Count);
        Assert.Equal(27, cat.Items.Select(i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(cat.Items, i =>
        {
            Assert.StartsWith("wegame.", i.Id);
            Assert.True(i.Tier <= RiskTier.TencentAddons);
            if (i.Tier >= RiskTier.TencentAddons)
            {
                Assert.False(i.DefaultSelected);
                Assert.True(i.IsRisky);
            }
            else
            {
                Assert.True(i.DefaultSelected);
                Assert.False(i.IsRisky);
            }
            Assert.True(i.Source.StartsWith("参考项目 A", StringComparison.Ordinal) || i.Source.StartsWith("ClientTune 清理策略分析", StringComparison.Ordinal), i.Id + " 来源说明缺失");
            Assert.NotNull(cat.Find(i.Id));
        });
        var pallas = cat.Find("wegame.pallas_log")!;
        Assert.Equal(CleanActionKind.DeleteFilesRecursiveKeepTree, pallas.Kind);
        Assert.Equal(@"apps\Pallas\log", pallas.RelativePath);
        Assert.Equal(CleanActionKind.DeleteDirectoryTree, cat.Find("wegame.json_db_backup")!.Kind);
        Assert.Equal(@"data\json_db\back_up\back_up", cat.Find("wegame.json_db_backup")!.RelativePath);
        Assert.Equal(10, cat.Items.Count(i => i.Kind == CleanActionKind.DeleteFilesRecursiveKeepTree));
        Assert.Equal(10, cat.Items.Count(i => i.Id.StartsWith("wegame.webview_", StringComparison.Ordinal)));
        var teniodl = cat.Find("wegame.tcls_teniodl")!;
        Assert.Equal(RiskTier.TencentAddons, teniodl.Tier);
        Assert.Equal(CleanActionKind.DeleteContentsKeepDirectory, teniodl.Kind);
        Assert.Equal(@"tcls\Tenio\TenioDL", teniodl.RelativePath);
        Assert.True(teniodl.VersionSensitive);
        Assert.False(teniodl.DefaultSelected);
        Assert.True(teniodl.IsRisky);
    }

    [Fact]
    public void NewWeGameEntries_ScanTLogAndWebViewExtensionCaches_WithProtectedFilesSkipped()
    {
        using var f = new TempFixture();
        string wg = MakeWeGameRoot(f);
        string webView = @"apps\Pallas\tp_deps\webview_user_data\EBWebView";
        TempFixture.Write(wg, @"apps\Pallas\TLog\p.log", "p");
        TempFixture.Write(wg, @"apps\Pallas\TLog\blocked.dll", "dll");
        TempFixture.Write(wg, @"apps\Rail\TLog\r.log", "r");
        TempFixture.Write(wg, @"apps\Cross\TLog\c.log", "c");
        TempFixture.Write(wg, webView + @"\Default\DawnCache\d.bin", "d");
        TempFixture.Write(wg, webView + @"\Default\DawnGraphiteCache\g.bin", "g");
        TempFixture.Write(wg, webView + @"\Default\DawnWebGPUCache\w.bin", "w");
        TempFixture.Write(wg, webView + @"\Default\Media Cache\m.bin", "m");

        var policy = new WeGamePathPolicy(f.Env);
        var scanner = new Scanner(policy);
        var cat = new WeGameCatalog();
        var scanned = scanner.ScanAsync(wg, cat.Items).GetAwaiter().GetResult();
        var ids = new[] { "wegame.pallas_tlog", "wegame.rail_tlog", "wegame.cross_tlog", "wegame.webview_dawn_cache", "wegame.webview_dawn_graphite_cache", "wegame.webview_dawn_webgpu_cache", "wegame.webview_media_cache" };
        foreach (string id in ids)
        {
            var item = scanned.Single(s => s.Definition.Id == id);
            Assert.True(item.Exists, id);
            Assert.True(item.Definition.DefaultSelected, id);
            Assert.False(item.Definition.IsProtected || item.Definition.IsRisky, id);
        }
        var pallasTlog = scanned.Single(s => s.Definition.Id == "wegame.pallas_tlog");
        Assert.Equal(1, pallasTlog.FileCount); // protected DLL not counted
        Assert.True(policy.Evaluate(cat.Find("wegame.pallas_tlog")!, Path.Combine(wg, @"apps\Pallas\TLog\blocked.dll"), wg).DenyState == ItemState.SkippedProtected);
    }

    [Fact]
    public void Detector_WeGameHardFeatures_SubdirUpstream_RejectsLoLRoot()
    {
        using var f = new TempFixture();
        string wg = MakeWeGameRoot(f);
        var policy = new WeGamePathPolicy(f.Env);
        var det = new WeGameRootDetector(policy, Array.Empty<IRootCandidateSource>());

        var ok = det.ValidateRoot(wg);
        Assert.True(ok.Passed);
        Assert.Equal("wegame", ok.Platform);
        Assert.True(ok.HasLeagueClientExe && ok.HasGameExe && ok.HasFinalDir && ok.HasLauncherEntry);
        Assert.Equal("wgcore.dll", ok.LauncherEntryKind);

        // wgcore.dll 可替换为 wgcore 目录
        File.Delete(Path.Combine(wg, "wgcore.dll"));
        Directory.CreateDirectory(Path.Combine(wg, "wgcore"));
        var okDir = det.ValidateRoot(wg);
        Assert.True(okDir.Passed);
        Assert.Equal("wgcore", okDir.LauncherEntryKind);

        // 缺 apps 目录：任一硬特征不成立即拒绝
        Directory.Delete(Path.Combine(wg, "apps"));
        var missing = det.ValidateRoot(wg);
        Assert.False(missing.Passed);
        Assert.Contains(missing.Failures, x => x.Contains("apps", StringComparison.Ordinal));
        Directory.CreateDirectory(Path.Combine(wg, "apps"));

        // 英雄联盟根不能当成 WeGame 根
        Assert.False(det.ValidateRoot(f.Root).Passed);

        // 误选 WeGame 子目录时自动上溯到根
        string sub = Path.Combine(wg, "apps", "Pallas");
        var resolved = det.TryResolve(sub, "测试", out var ev);
        Assert.NotNull(resolved);
        Assert.Equal(wg.TrimEnd('\\'), resolved!.Path);
        Assert.True(ev.Passed);
        Assert.Contains("子目录上溯", resolved.Source);

        // 默认跨平台校验：QuarantineStore 接受 WeGame 根
        var store = new QuarantineStore(Path.Combine(f.BaseDir, "q-cross"), new PathPolicy(f.Env), new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        Assert.NotNull(store);
        Assert.True(new WeGameRootDetector(policy, Array.Empty<IRootCandidateSource>()).ValidateRoot(wg).Passed);
    }

    [Fact]
    public void Detector_MultipleValidRoots_AreAmbiguous_RegardlessOfLogDirectories()
    {
        using var f = new TempFixture();
        string first = MakeWeGameRoot(f, "WeGame-A");
        string second = MakeWeGameRoot(f, "WeGame-B");
        var policy = new WeGamePathPolicy(f.Env);
        var detector = new WeGameRootDetector(policy, new IRootCandidateSource[] { new FakeSource(first, second) });

        var before = detector.Detect();
        Assert.Equal(2, before.Candidates.Count);
        Assert.True(before.IsTie);
        Assert.NotNull(before.Best);
        var expectedOrder = before.Candidates.Select(c => c.Path).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(expectedOrder, before.Candidates.Select(c => c.Path));
        Assert.Equal(expectedOrder[0], before.Best!.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var dir in new[] { "log", "TLog", "tiny_cache", @"apps\Pallas" }) Directory.CreateDirectory(Path.Combine(second, dir));
        var after = detector.Detect();
        Assert.Equal(2, after.Candidates.Count);
        Assert.True(after.IsTie);
        Assert.Equal(expectedOrder, after.Candidates.Select(c => c.Path));
        Assert.Equal(expectedOrder[0], after.Best!.Path, StringComparer.OrdinalIgnoreCase);

        var unique = new WeGameRootDetector(policy, new IRootCandidateSource[] { new FakeSource(second) }).Detect();
        Assert.False(unique.IsTie);
        Assert.Single(unique.Candidates);
        Assert.Equal(second, unique.Best!.Path, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Policy_ProtectsActivePallasLogs_AndWeGameBoundaries()
    {
        using var f = new TempFixture();
        string wg = MakeWeGameRoot(f);
        var policy = new WeGamePathPolicy(f.Env);
        var cat = new WeGameCatalog();

        var pallas = cat.Find("wegame.pallas_log")!;
        foreach (var active in new[] { "pallas.tlg", "PALLAS_APP.TLG" })
        {
            var v = policy.Evaluate(pallas, Path.Combine(wg, @"apps\Pallas\log", active), wg);
            Assert.False(v.Allowed);
            Assert.Equal(ItemState.SkippedProtected, v.DenyState);
            Assert.Equal("ACTIVE_PALLAS_LOG", v.Code);
        }
        Assert.True(policy.Evaluate(pallas, Path.Combine(wg, @"apps\Pallas\log\pallas.tlg.1"), wg).Allowed);
        Assert.True(policy.Evaluate(pallas, Path.Combine(wg, @"apps\Pallas\log\roll\pallas_app.tlg.2"), wg).Allowed);
        // 声明目标之外的 Pallas 主体与 Data 不被任何条目覆盖
        Assert.False(policy.Evaluate(pallas, Path.Combine(wg, @"apps\Pallas\Data\main.db"), wg).Allowed);
        Assert.False(policy.Evaluate(pallas, Path.Combine(wg, @"apps\Pallas\Pallas.exe"), wg).Allowed);

        // 根目录 *.log 仅直接子项
        var rootLogs = cat.Find("wegame.root_logs")!;
        Assert.True(policy.Evaluate(rootLogs, wg, wg).Allowed);
        Assert.True(policy.Evaluate(rootLogs, Path.Combine(wg, "start.log"), wg).Allowed);
        Assert.Equal(ItemState.SkippedNotAllowed, policy.Evaluate(rootLogs, Path.Combine(wg, @"sub\nested.log"), wg).DenyState);
        Assert.Equal(ItemState.SkippedNotAllowed, policy.Evaluate(rootLogs, Path.Combine(wg, "wegame.exe"), wg).DenyState);
        Assert.Equal(ItemState.SkippedOutOfRoot, policy.Evaluate(rootLogs, Path.Combine(f.Root, "start.log"), wg).DenyState);

        // EBWebView 缓存：策略声明的 ShaderCache 目录本身允许；其中的可执行/DLL/ShaderCache* 文件仍被否决
        var shader = cat.Find("wegame.webview_shader_cache")!;
        string shaderDir = Path.Combine(wg, @"apps\Pallas\tp_deps\webview_user_data\EBWebView\ShaderCache");
        Assert.True(policy.Evaluate(shader, shaderDir, wg).Allowed);
        Assert.True(policy.Evaluate(shader, Path.Combine(shaderDir, "data_1"), wg).Allowed);
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(shader, Path.Combine(shaderDir, "evil.dll"), wg).DenyState);
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(shader, Path.Combine(shaderDir, "ShaderCache.data"), wg).DenyState);
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(shader, Path.Combine(shaderDir, "notes.exe"), wg).DenyState);

        // 永不触碰的 WeGame 区域：即使伪造外部条目目标也不允许
        var fake = new CleanItemDefinition("wegame.fake", "伪造", "x", RiskTier.LogsAndTemp, CleanActionKind.DeleteDirectoryTree, @"apps\voice", null, true, false, "x", "x");
        Assert.False(policy.Evaluate(fake, Path.Combine(wg, @"apps\voice\voice.dll"), wg).Allowed);
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(new CleanItemDefinition("wegame.fake2", "伪造", "x", RiskTier.LogsAndTemp, CleanActionKind.DeleteDirectoryTree, @"tpf_vfs", null, true, false, "x", "x"), Path.Combine(wg, @"tpf_vfs\a.txt"), wg).DenyState);

        // 整目录缓存中的受保护后缀不被移动
        var tiny = cat.Find("wegame.pallas_tiny_cache")!;
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(tiny, Path.Combine(wg, @"apps\Pallas\tiny_cache\payload.dll"), wg).DenyState);

        // json_db：只允许第二层 back_up，第一层当前数据不碰
        var json = cat.Find("wegame.json_db_backup")!;
        string first = Path.Combine(wg, @"data\json_db\back_up");
        string second = Path.Combine(first, "back_up");
        Assert.True(policy.Evaluate(json, second, wg).Allowed);
        Assert.True(policy.Evaluate(json, Path.Combine(second, "old.db"), wg).Allowed);
        Assert.False(policy.Evaluate(json, Path.Combine(first, "current.db"), wg).Allowed);
        Assert.False(policy.Evaluate(json, Path.Combine(wg, @"data\json_db\current.db"), wg).Allowed);
    }

    [Fact]
    public void TenioDl_IsTier2_GuardedWhileWeGameRuns_AndProtectedDllIsKept()
    {
        using var f = new TempFixture();
        string wg = MakeWeGameRoot(f);
        TempFixture.Write(wg, @"tcls\Tenio\TenioDL\cache.dat", "cache");
        TempFixture.Write(wg, @"tcls\Tenio\TenioDL\module.dll", "MZ");
        TempFixture.Write(wg, @"tcls\TenProtect\Tenio\keep.dat", "keep");
        var policy = new WeGamePathPolicy(f.Env);
        var def = new WeGameCatalog().Find("wegame.tcls_teniodl")!;
        string cache = Path.Combine(wg, @"tcls\Tenio\TenioDL\cache.dat");
        Assert.True(policy.Evaluate(def, cache, wg).Allowed);
        Assert.Equal(ItemState.SkippedProtected, policy.Evaluate(def, Path.Combine(wg, @"tcls\Tenio\TenioDL\module.dll"), wg).DenyState);
        Assert.False(policy.Evaluate(def, Path.Combine(wg, @"tcls\TenProtect\Tenio\keep.dat"), wg).Allowed);

        var scanned = new Scanner(policy).ScanAsync(wg, new[] { def }).GetAwaiter().GetResult().Single();
        Assert.True(scanned.Exists);
        Assert.Equal(1, scanned.FileCount);
        var entry = new PlannedEntry(def, policy.GetTargetPaths(def, wg), scanned.Bytes, scanned.FileCount);
        var plan = new CleanPlan(wg, new[] { entry }, RiskTier.TencentAddons);
        var store = new QuarantineStore(Path.Combine(f.BaseDir, "q-wg-tier2"), new PathPolicy(f.Env), new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        var runningGuard = new FakeGuard();
        runningGuard.Processes.Add(new RunningProcessInfo("wegame", 1234, wg));
        var skipped = TestKit.Run(plan, store, policy, runningGuard, time: new FixedTimeProvider());
        Assert.Equal(0, skipped.Succeeded);
        Assert.True(skipped.SkippedNotAllowed >= 1);
        Assert.True(File.Exists(cache));

        var applied = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());
        Assert.Equal(1, applied.Succeeded);
        Assert.False(File.Exists(cache));
        Assert.True(File.Exists(Path.Combine(wg, @"tcls\Tenio\TenioDL\module.dll")));
        Assert.True(Directory.Exists(Path.Combine(wg, @"tcls\Tenio\TenioDL")));
        Assert.True(File.Exists(Path.Combine(wg, @"tcls\TenProtect\Tenio\keep.dat")));
    }

    [Fact]
    public void ScanExecuteRestore_WeGame_KeepsActiveLogsAndDirectoryTree()
    {
        using var f = new TempFixture();
        string wg = MakeWeGameRoot(f);
        string pallasLog = Path.Combine(wg, @"apps\Pallas\log");
        string webView = Path.Combine(wg, @"apps\Pallas\tp_deps\webview_user_data\EBWebView");
        TempFixture.Write(wg, @"apps\Pallas\log\pallas.tlg", "ACTIVE-1");
        TempFixture.Write(wg, @"apps\Pallas\log\pallas_app.tlg", "ACTIVE-2");
        TempFixture.Write(wg, @"apps\Pallas\log\pallas.tlg.1", "hist1");
        TempFixture.Write(wg, @"apps\Pallas\log\roll\pallas_app.tlg.2", "hist2");
        TempFixture.Write(wg, @"log\a.log", "la");
        TempFixture.Write(wg, @"log\sub\b.log", "lb");
        TempFixture.Write(wg, "root-app.log", "rootlog");
        TempFixture.Write(wg, @"rootnest\c.log", "nested");
        TempFixture.Write(wg, @"tiny_cache\t.bin", "cache");
        TempFixture.Write(wg, @"tiny_cache\inner\t2.bin", "c2");
        TempFixture.Write(wg, @"apps\Pallas\tp_deps\webview_user_data\EBWebView\ShaderCache\s.bin", "shader");
        TempFixture.Write(wg, @"apps\Pallas\tp_deps\webview_user_data\EBWebView\Default\Cookies\c.db", "cookie");
        TempFixture.Write(wg, "update.tmp", "tmp");

        var policy = new WeGamePathPolicy(f.Env);
        var cat = new WeGameCatalog();
        var scanner = new Scanner(policy);
        var scanned = scanner.ScanAsync(wg, cat.Items).GetAwaiter().GetResult();

        var pallas = scanned.Single(s => s.Definition.Id == "wegame.pallas_log");
        Assert.True(pallas.Exists);
        Assert.Equal(2, pallas.FileCount);
        Assert.Equal("hist1hist2".Length, pallas.Bytes);
        var rootLogs = scanned.Single(s => s.Definition.Id == "wegame.root_logs");
        Assert.True(rootLogs.Exists);
        Assert.Equal(1, rootLogs.FileCount);
        var tiny = scanned.Single(s => s.Definition.Id == "wegame.tiny_cache");
        Assert.Equal(2, tiny.FileCount);
        Assert.True(scanned.Single(s => s.Definition.Id == "wegame.webview_shader_cache").Exists);
        Assert.True(scanned.Single(s => s.Definition.Id == "wegame.update_tmp").Exists);

        var wanted = new HashSet<string> { "wegame.log", "wegame.pallas_log", "wegame.root_logs", "wegame.tiny_cache", "wegame.webview_shader_cache", "wegame.update_tmp" };
        var entries = scanned.Where(s => s.Exists && wanted.Contains(s.Definition.Id))
            .Select(s => new PlannedEntry(s.Definition, policy.GetTargetPaths(s.Definition, wg), s.Bytes, s.FileCount)).ToList();
        Assert.Equal(6, entries.Count);
        var plan = new CleanPlan(wg, entries, RiskTier.CachesAndBackups);
        var store = new QuarantineStore(Path.Combine(f.BaseDir, "q-wg"), new PathPolicy(f.Env), new FixedTimeProvider(), "Local\\ClientTuneTests_" + Guid.NewGuid().ToString("N"));
        var guard = new FakeGuard();
        guard.Processes.Add(new RunningProcessInfo("wegame", 1234, wg));
        var report = TestKit.Run(plan, store, policy, guard, time: new FixedTimeProvider());

        Assert.False(report.Cancelled);
        Assert.Equal(0, report.Failed);
        Assert.Equal(6, report.Succeeded);
        Assert.NotNull(report.QuarantineSessionId);

        // 活动日志原样保留（大小、内容、路径均不变）
        Assert.Equal("ACTIVE-1", File.ReadAllText(Path.Combine(pallasLog, "pallas.tlg")));
        Assert.Equal("ACTIVE-2", File.ReadAllText(Path.Combine(pallasLog, "pallas_app.tlg")));
        // 历史滚动日志已移入隔离区，目录结构保留（包括已搬空的 roll、sub、log）
        Assert.False(File.Exists(Path.Combine(pallasLog, "pallas.tlg.1")));
        Assert.False(File.Exists(Path.Combine(pallasLog, "roll", "pallas_app.tlg.2")));
        Assert.True(Directory.Exists(Path.Combine(pallasLog, "roll")));
        Assert.False(File.Exists(Path.Combine(wg, @"log\a.log")));
        Assert.False(File.Exists(Path.Combine(wg, @"log\sub\b.log")));
        Assert.True(Directory.Exists(Path.Combine(wg, @"log\sub")));
        Assert.False(File.Exists(Path.Combine(wg, "root-app.log")));
        Assert.True(File.Exists(Path.Combine(wg, @"rootnest\c.log"))); // 根 *.log 不递归
        Assert.True(File.Exists(Path.Combine(webView, @"Default\Cookies\c.db"))); // Cookies 登录态保留
        Assert.False(File.Exists(Path.Combine(f.Root, "unrelated.log")));
        // 整目录缓存：基目录也移除
        Assert.False(Directory.Exists(Path.Combine(wg, "tiny_cache")));
        Assert.False(Directory.Exists(Path.Combine(webView, "ShaderCache")));
        Assert.False(File.Exists(Path.Combine(wg, "update.tmp")));

        var restored = store.Restore(report.QuarantineSessionId!, new RestoreOptions());
        Assert.Equal(0, restored.Results.Count(r => r.Outcome == RestoreOutcome.Failed || r.Outcome == RestoreOutcome.RefusedInvalid));
        Assert.Equal(9, restored.RestoredCount);
        Assert.Equal("hist1", File.ReadAllText(Path.Combine(pallasLog, "pallas.tlg.1")));
        Assert.Equal("hist2", File.ReadAllText(Path.Combine(pallasLog, "roll", "pallas_app.tlg.2")));
        Assert.Equal("la", File.ReadAllText(Path.Combine(wg, @"log\a.log")));
        Assert.Equal("lb", File.ReadAllText(Path.Combine(wg, @"log\sub\b.log")));
        Assert.Equal("rootlog", File.ReadAllText(Path.Combine(wg, "root-app.log")));
        Assert.Equal("shader", File.ReadAllText(Path.Combine(webView, @"ShaderCache\s.bin")));
        Assert.Equal("cache", File.ReadAllText(Path.Combine(wg, @"tiny_cache\t.bin")));
        Assert.Equal("tmp", File.ReadAllText(Path.Combine(wg, "update.tmp")));
        Assert.Equal("ACTIVE-1", File.ReadAllText(Path.Combine(pallasLog, "pallas.tlg")));
    }

    [Fact]
    public void Cli_WeGame_DryRun_Apply_Restore_Roundtrip()
    {
        using var f = new TempFixture();
        string wg = MakeWeGameRoot(f);
        TempFixture.Write(wg, @"apps\Pallas\log\pallas.tlg", "ACTIVE-1");
        TempFixture.Write(wg, @"apps\Pallas\log\pallas_app.tlg", "ACTIVE-2");
        TempFixture.Write(wg, @"apps\Pallas\log\pallas.tlg.1", "hist1");
        TempFixture.Write(wg, @"apps\Pallas\log\roll\pallas_app.tlg.2", "hist2");
        TempFixture.Write(wg, @"log\a.log", "la");
        TempFixture.Write(wg, "root-app.log", "rootlog");
        TempFixture.Write(wg, @"tiny_cache\t.bin", "cache");
        TempFixture.Write(wg, "update.tmp", "tmp");
        TempFixture.Write(wg, @"apps\Pallas\Data\main.db", "keep");

        var policy = new WeGamePathPolicy(f.Env);
        var catalog = new WeGameCatalog();
        var detector = new WeGameRootDetector(policy, Array.Empty<IRootCandidateSource>());
        var settings = new JsonSettingsStore(Path.Combine(f.BaseDir, "settings.json"));
        settings.Save(new AppSettings { QuarantineDirectory = Path.Combine(f.BaseDir, "cli-wg-q") });
        var log = new FileOperationLog(Path.Combine(f.BaseDir, "logs", "app.log"), true);

        (int Code, string Output, string Error) Run(params string[] args)
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var services = new CliServices
            {
                Catalog = new ItemCatalog(), RootDetector = new RootDetector(new PathPolicy(f.Env), Array.Empty<IRootCandidateSource>()),
                Policy = new PathPolicy(f.Env), Scanner = new Scanner(new PathPolicy(f.Env)), ProcessGuard = new FakeGuard(),
                WeGameCatalog = catalog, WeGamePolicy = policy, WeGameRootDetector = detector, WeGameScanner = new Scanner(policy), WeGameProcessGuard = new FakeGuard(),
                SettingsStore = settings, Log = log, Locator = new QuarantineLocator(), Out = stdout, Error = stderr,
                LastReportPath = Path.Combine(f.BaseDir, "last-report.json"),
            };
            int code = new CliProcessor(services).Run(args);
            return (code, stdout.ToString(), stderr.ToString());
        }

        var dry = Run("--dryrun", "--wegame", "--path=" + wg, "--json");
        Assert.Equal(0, dry.Code);
        using (var doc = JsonDocument.Parse(dry.Output))
        {
            var root = doc.RootElement;
            Assert.Equal("wegame", root.GetProperty("platform").GetString());
            Assert.Equal("wegame", root.GetProperty("rootEvidence").GetProperty("platform").GetString());
            Assert.Equal("wgcore.dll", root.GetProperty("rootEvidence").GetProperty("launcherEntryKind").GetString());
            Assert.True(root.GetProperty("rootEvidence").GetProperty("passed").GetBoolean());
            Assert.Equal(27, root.GetProperty("totals").GetProperty("scannedItems").GetInt32());
            Assert.True(root.GetProperty("totals").GetProperty("plannedItems").GetInt32() >= 5);
            var pallas = root.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "wegame.pallas_log");
            Assert.Equal(2, pallas.GetProperty("fileCount").GetInt32());
            Assert.True(pallas.GetProperty("planned").GetBoolean());
        }
        Assert.False(File.Exists(Path.Combine(f.BaseDir, "cli-wg-q", "sessions")));

        // --wpath= 等价于 --wegame --path=
        var wpath = Run("--dryrun", "--wpath=" + wg, "--json");
        Assert.Equal(0, wpath.Code);
        Assert.Contains("\"platform\": \"wegame\"", wpath.Output);

        // 平台隔离：不给 --wegame 时，WeGame 目录不能通过英雄联盟特征校验
        var wrong = Run("--dryrun", "--path=" + wg, "--json");
        Assert.Equal(3, wrong.Code);

        var apply = Run("--silent", "--apply", "--wegame", "--path=" + wg, "--json");
        Assert.True(apply.Code == 0, "exit=" + apply.Code + " out=" + apply.Output + " err=" + apply.Error + " log=" + (File.Exists(Path.Combine(f.BaseDir, "logs", "app.log")) ? File.ReadAllText(Path.Combine(f.BaseDir, "logs", "app.log")) : ""));
        string sessionId;
        using (var doc = JsonDocument.Parse(apply.Output))
        {
            Assert.Equal(0, doc.RootElement.GetProperty("failed").GetInt32());
            Assert.True(doc.RootElement.GetProperty("succeeded").GetInt32() >= 5);
            sessionId = doc.RootElement.GetProperty("quarantineSessionId").GetString()!;
            Assert.StartsWith("wegame.", doc.RootElement.GetProperty("results").EnumerateArray().First(r => r.GetProperty("state").GetString() == "Succeeded").GetProperty("itemId").GetString());
        }
        Assert.Equal("ACTIVE-1", File.ReadAllText(Path.Combine(wg, @"apps\Pallas\log\pallas.tlg")));
        Assert.Equal("ACTIVE-2", File.ReadAllText(Path.Combine(wg, @"apps\Pallas\log\pallas_app.tlg")));
        Assert.False(File.Exists(Path.Combine(wg, @"apps\Pallas\log\pallas.tlg.1")));
        Assert.True(Directory.Exists(Path.Combine(wg, @"apps\Pallas\log\roll")));
        Assert.False(Directory.Exists(Path.Combine(wg, "tiny_cache")));
        Assert.True(File.Exists(Path.Combine(wg, @"apps\Pallas\Data\main.db")));
        Assert.True(File.Exists(Path.Combine(f.BaseDir, "last-report.json")));

        var preview = Run("--restore=" + sessionId, "--json");
        Assert.Equal(0, preview.Code);
        Assert.Contains("\"mode\": \"restore-preview\"", preview.Output);

        var restore = Run("--restore=" + sessionId, "--apply", "--json");
        Assert.Equal(0, restore.Code);
        using (var doc = JsonDocument.Parse(restore.Output))
        {
            Assert.Equal(6, doc.RootElement.GetProperty("restoredCount").GetInt32());
            Assert.False(doc.RootElement.GetProperty("hasConflicts").GetBoolean());
        }
        Assert.Equal("hist1", File.ReadAllText(Path.Combine(wg, @"apps\Pallas\log\pallas.tlg.1")));
        Assert.Equal("hist2", File.ReadAllText(Path.Combine(wg, @"apps\Pallas\log\roll\pallas_app.tlg.2")));
        Assert.Equal("ACTIVE-1", File.ReadAllText(Path.Combine(wg, @"apps\Pallas\log\pallas.tlg")));

        // 历史提示已完全移除：清理成功并生成最近报告后，也不再写历史文件。
        Assert.False(File.Exists(Path.Combine(f.BaseDir, "history.json")));
    }
}
