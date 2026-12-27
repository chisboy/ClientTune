using ClientTune.App.Services;
using ClientTune.App.ViewModels;
using ClientTune.Core;
using ClientTune.Infrastructure;
using Xunit;

namespace ClientTune.Tests;

/// <summary>附加组件工作流：只展示扫描到存在的条目，未命中项不进入清单，空分组不显示，可选组件勾选无需逐项确认。</summary>
public class CleanAddonWorkflowTests
{
    private sealed class FixedCatalog : IItemCatalog
    {
        public FixedCatalog(params CleanItemDefinition[] items) => Items = items;
        public IReadOnlyList<CleanItemDefinition> Items { get; }
        public CleanItemDefinition? Find(string id) => Items.FirstOrDefault(i => i.Id == id);
    }

    private sealed class FixedScanner : IScanner
    {
        public IReadOnlyList<ScannedItem> Result { get; set; } = Array.Empty<ScannedItem>();
        public Task<IReadOnlyList<ScannedItem>> ScanAsync(string root, IEnumerable<CleanItemDefinition> items, IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult(Result);
    }

    private sealed class FixedRootDetector : IRootDetector
    {
        private readonly DetectedRoot? _root;
        public FixedRootDetector(DetectedRoot? root) => _root = root;
        public RootDetectionResult Detect() => _root == null
            ? new(Array.Empty<DetectedRoot>(), null, false)
            : new(new[] { _root }, _root, false);
        public RootEvidence ValidateRoot(string candidate) => _root?.Evidence ?? Missing();
        public DetectedRoot? TryResolve(string candidate, string source, out RootEvidence evidence)
        {
            if (_root != null && string.Equals(candidate, _root.Path, StringComparison.OrdinalIgnoreCase)) { evidence = _root.Evidence; return _root; }
            evidence = Missing(); return null;
        }
        private static RootEvidence Missing() => new(false, false, false, false, new[] { "固定测试根不存在" });
    }

    private sealed class NoProcessGuard : IProcessGuard
    {
        public IReadOnlyList<RunningProcessInfo> ListRelatedProcesses() => Array.Empty<RunningProcessInfo>();
    }

    private sealed class ToggleProcessGuard : IProcessGuard
    {
        public bool Running { get; set; }
        public IReadOnlyList<RunningProcessInfo> ListRelatedProcesses() => Running
            ? new[] { new RunningProcessInfo("LeagueClientUx", 1, null) }
            : Array.Empty<RunningProcessInfo>();
    }

    private sealed class NoPrivilege : IPrivilegeService
    {
        public bool IsElevated => false;
        public bool TryRelaunchElevated(IReadOnlyList<string> arguments, out string? error) { error = "not available"; return false; }
    }

    private sealed class StubPolicy : IPathPolicy
    {
        public string? NormalizeRoot(string? path) => path;
        public bool IsUnderRoot(string fullPath, string root) => true;
        public bool IsReparsePoint(string path) => false;
        public FileAttributes? TryGetAttributes(string path) => null;
        public ProtectionVerdict Evaluate(CleanItemDefinition definition, string fullPath, string root) => ProtectionVerdict.Allow();
        public IReadOnlyList<string> GetTargetPaths(CleanItemDefinition definition, string root) => new[] { Path.Combine(root, definition.RelativePath) };
    }

    private sealed class RecordingDialogs : IDialogService
    {
        public string? LastPick { get; set; }
        public string? PickFolder(string? initialDirectory, string title) => LastPick;
        public void ShowMessage(string title, string message) { }
        public bool ConfirmClean(string title, string summary, IReadOnlyList<ConfirmationRow> rows, bool requiresAcknowledge) => false;
        public bool ConfirmPermanentDelete(string title, string message) => false;
        public bool AskAlternate(string title, string message) => false;
    }

    private static RootEvidence CompleteEvidence() => new(true, true, true, true, Array.Empty<string>());

    private static CleanItemDefinition Def(string id, string name, RiskTier tier, string rel, bool isProtected = false) => new(
        id, name, name + " 的测试说明", tier, CleanActionKind.DeleteMatchingFiles, rel, "*.log",
        AppliesToNationalClient: true, VersionSensitive: false, Source: "测试", Consequence: "仅测试后果", IsProtected: isProtected);

    private static ScannedItem Found(CleanItemDefinition d, string root, long bytes, int files, bool supported = true) =>
        new(d, Path.Combine(root, d.RelativePath), bytes, files, Exists: true, Supported: supported);

    private static ScannedItem Missing(CleanItemDefinition d, string root) =>
        new(d, Path.Combine(root, d.RelativePath), 0, 0, Exists: false);

    private static async Task<(CleanViewModel Vm, RecordingDialogs Dialogs)> CreateAsync(TempFixture f, string root, IReadOnlyList<ScannedItem> scanned, ToggleProcessGuard? processGuard = null)
    {
        var definitions = scanned.Select(s => s.Definition).Distinct().ToArray();
        var lol = new FixedRootDetector(new DetectedRoot(root, CompleteEvidence(), "固定测试根"));
        var emptyCatalog = new FixedCatalog();
        var emptyScanner = new FixedScanner();
        string logPath = Path.Combine(f.BaseDir, "app.log");
        var log = new FileOperationLog(logPath, enabled: false);
        IProcessGuard guard = processGuard ?? (IProcessGuard)new NoProcessGuard();
        var services = new AppServices
        {
            Catalog = new FixedCatalog(definitions),
            Policy = new StubPolicy(),
            RootDetector = lol,
            Scanner = new FixedScanner { Result = scanned },
            ProcessGuard = guard,
            SettingsStore = new JsonSettingsStore(Path.Combine(f.BaseDir, "settings.json")),
            Log = log,
            Locator = new QuarantineLocator(),
            Privilege = new NoPrivilege(),
            WeGameCatalog = emptyCatalog,
            WeGamePolicy = new StubPolicy(),
            WeGameRootDetector = new FixedRootDetector(null),
            WeGameScanner = emptyScanner,
            WeGameProcessGuard = guard,
            DataDirectory = Path.Combine(f.BaseDir, "data"),
            LogFilePath = logPath,
            DiagnosticsDirectory = Path.Combine(f.BaseDir, "diagnostics"),
        };
        var dialogs = new RecordingDialogs();
        var vm = new CleanViewModel(services, dialogs);
        await vm.InitializeAsync();
        return (vm, dialogs);
    }

    [Fact]
    public async Task Initialize_HidesMissingEntries_BuildsVisibleGroups_AndBulkActionsKeepOptionalOptIn()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "平台 根");
        Directory.CreateDirectory(root);
        var recLog = Def("t.rec.log", "客户端日志", RiskTier.LogsAndTemp, "logs");
        var recCache = Def("t.rec.cache", "更新缓存", RiskTier.CachesAndBackups, "cache");
        var missingRec = Def("t.missing.rec", "不存在的推荐项", RiskTier.LogsAndTemp, "missing-rec");
        var optAddon = Def("t.opt.addon", "网络辅助组件", RiskTier.TencentAddons, "addon");
        var optAdvanced = Def("t.opt.advanced", "高级可执行组件", RiskTier.ExecutableOrExternal, "advanced");
        var missingOpt = Def("t.missing.opt", "不存在的可选组件", RiskTier.TencentAddons, "missing-opt");
        var protectedItem = Def("t.protected", "安全研究项", RiskTier.TencentAddons, "protected", isProtected: true);
        var scanned = new[]
        {
            Found(recLog, root, 120, 2), Found(recCache, root, 2048, 3), Missing(missingRec, root),
            Found(optAddon, root, 4096, 4), Found(optAdvanced, root, 8192, 5), Missing(missingOpt, root),
            Found(protectedItem, root, 9999, 9, supported: false),
        };
        var (vm, dialogs) = await CreateAsync(f, root, scanned);

        // 识别来源只展示来源与平台，不附加任何数值评价。
        Assert.Equal("固定测试根 · 英雄联盟", vm.RootSource);
        Assert.Equal(5, vm.Items.Count);
        Assert.DoesNotContain(vm.Items, i => i.Id is "t.missing.rec" or "t.missing.opt");
        Assert.All(vm.Items, i => Assert.True(i.Exists));
        Assert.Equal(4, vm.AvailableCount); // 受保护项只展示，不计入可整理数量。
        Assert.Equal(4, vm.SidebarProgressMaximum);
        Assert.Equal(2, vm.SelectedCount);
        Assert.StartsWith("4 项可清理", vm.FoundSummaryText);
        Assert.Equal(3, vm.Groups.Count);
        Assert.Equal("recommended", vm.Groups[0].Key); Assert.Equal(2, vm.Groups[0].Items.Count); Assert.True(vm.Groups[0].IsExpanded);
        Assert.Equal("已选 2 项", vm.Groups[0].SelectedBadgeText); Assert.Equal("收起", vm.Groups[0].ToggleText); Assert.Equal("收起推荐清理", vm.Groups[0].ToggleAccessibleName);
        Assert.Equal("optional", vm.Groups[1].Key); Assert.Equal(2, vm.Groups[1].Items.Count); Assert.False(vm.Groups[1].IsExpanded); Assert.Equal("展开", vm.Groups[1].ToggleText);
        Assert.Equal("protected", vm.Groups[2].Key); Assert.Single(vm.Groups[2].Items); Assert.False(vm.Groups[2].IsExpanded);
        Assert.True(vm.Groups[1].Items.All(i => !i.IsSelected)); Assert.False(vm.Groups[2].Items[0].Selectable);
        Assert.True(vm.Groups[1].Items.All(i => i.ShowRiskTag)); Assert.False(vm.Groups[0].Items[0].ShowRiskTag); Assert.False(vm.Groups[2].Items[0].ShowRiskTag);
        Assert.False(vm.SelectRecommendedCommand.CanExecute(null)); // 推荐项已全选
        Assert.True(vm.ClearSelectionCommand.CanExecute(null)); Assert.True(vm.PreviewCommand.CanExecute(null)); Assert.True(vm.CleanCommand.CanExecute(null)); Assert.True(vm.RescanCommand.CanExecute(null));

        // 取消一项后，全选推荐仅恢复推荐项，也不自动选择可选组件。
        var first = vm.Groups[0].Items[0]; first.IsSelected = false;
        Assert.Equal(1, vm.SelectedCount); Assert.Equal("已选 1 项", vm.Groups[0].SelectedBadgeText);
        Assert.True(vm.SelectRecommendedCommand.CanExecute(null));
        vm.SelectRecommendedCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount); Assert.True(first.IsSelected); Assert.All(vm.Groups[1].Items, i => Assert.False(i.IsSelected));

        // 可选组件勾选后直接加入本次清理，不再弹出逐项确认，并在组头累计。
        var optional = vm.Groups[1].Items[0];
        optional.IsSelected = true;
        Assert.True(optional.IsSelected); Assert.Equal(3, vm.SelectedCount); Assert.Equal("已选 1 项", vm.Groups[1].SelectedBadgeText);

        // 取消全选包含已勾选的可选项；再次全选推荐不会重新勾选它。
        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount); Assert.All(vm.Items, i => Assert.False(i.IsSelected)); Assert.Contains("尚未勾选", vm.TierSummary);
        Assert.All(vm.Groups, g => Assert.Empty(g.SelectedBadgeText));
        Assert.False(vm.ClearSelectionCommand.CanExecute(null)); Assert.False(vm.PreviewCommand.CanExecute(null)); Assert.False(vm.CleanCommand.CanExecute(null));
        vm.SelectRecommendedCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount); Assert.All(vm.Groups[0].Items.Where(i => i.Selectable), i => Assert.True(i.IsSelected)); Assert.All(vm.Groups[1].Items, i => Assert.False(i.IsSelected));
        Assert.True(vm.CleanCommand.CanExecute(null)); Assert.False(vm.SelectRecommendedCommand.CanExecute(null));
    }

    [Fact]
    public async Task Initialize_NoActuallyFoundItems_ShowsEmptyStateWithoutGroups()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "平台 根"); Directory.CreateDirectory(root);
        var missingRec = Def("t.missing.rec", "不存在的推荐项", RiskTier.LogsAndTemp, "missing-rec");
        var missingOpt = Def("t.missing.opt", "不存在的可选组件", RiskTier.TencentAddons, "missing-opt");
        var (vm, dialogs) = await CreateAsync(f, root, new[] { Missing(missingRec, root), Missing(missingOpt, root) });

        Assert.Empty(vm.Items); Assert.Empty(vm.Groups); Assert.Equal(0, vm.AvailableCount); Assert.Equal(0, vm.SelectedCount);
        Assert.Equal("0 项可清理 · 约 0 B", vm.FoundSummaryText);
        Assert.Contains("没有发现可清理的内容", vm.EmptyMessage); Assert.Contains("没有可清理的内容", vm.TierSummary);
        Assert.False(vm.SelectRecommendedCommand.CanExecute(null)); Assert.False(vm.ClearSelectionCommand.CanExecute(null)); Assert.False(vm.PreviewCommand.CanExecute(null)); Assert.False(vm.CleanCommand.CanExecute(null));
        Assert.True(vm.RescanCommand.CanExecute(null));
    }

    [Fact]
    public async Task Initialize_WhenClientRunning_BlocksRiskyItemsButKeepsRecommendedSelectable()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "平台 根");
        Directory.CreateDirectory(root);
        var recLog = Def("t.rec.log", "客户端日志", RiskTier.LogsAndTemp, "logs");
        var optAddon = Def("t.opt.addon", "网络辅助组件", RiskTier.TencentAddons, "addon");
        var optAdvanced = Def("t.opt.advanced", "高级可执行组件", RiskTier.ExecutableOrExternal, "advanced");
        var scanned = new[] { Found(recLog, root, 120, 2), Found(optAddon, root, 4096, 4), Found(optAdvanced, root, 8192, 5) };
        var guard = new ToggleProcessGuard { Running = true };
        var (vm, dialogs) = await CreateAsync(f, root, scanned, guard);

        Assert.True(vm.IsClientRunning);
        Assert.Contains("可选组件与高级项暂不可选", vm.ClientStatusText);
        Assert.Contains("重新扫描", vm.ClientStatusText);
        Assert.Equal(1, vm.AvailableCount);
        Assert.StartsWith("1 项可清理", vm.FoundSummaryText);
        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal("recommended", vm.Groups[0].Key);
        Assert.True(vm.Groups[0].Items[0].Selectable);
        Assert.False(vm.Groups[0].Items[0].IsBlockedByRunningClient);
        Assert.Equal(2, vm.Groups.Single(g => g.Key == "optional").Items.Count);
        foreach (var item in vm.Items.Where(i => i.IsRisky))
        {
            Assert.True(item.IsBlockedByRunningClient);
            Assert.False(item.Selectable);
            Assert.False(item.IsSelected);
            Assert.True(item.ShowRiskTag);
            Assert.Contains("暂不可选", item.RiskLabel);
            Assert.Contains("重新扫描", item.SelectionToolTip);
        }

        // 执行器对 Tier 2/3 的拒绝仍使条目不可勾选：点击、程序赋值和批量选择都不能绕过。
        var addon = vm.Groups.Single(g => g.Key == "optional").Items[0];
        addon.IsSelected = true;
        addon.ForceSelectWithoutPrompt();
        Assert.False(addon.IsSelected);
        Assert.Contains("暂不可选", vm.TierSummary);
        Assert.Contains("重新扫描", vm.TierSummary);

        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Contains("全选推荐", vm.TierSummary);
        Assert.Contains("暂不可选", vm.TierSummary);

        vm.SelectRecommendedCommand.Execute(null);
        Assert.Equal(1, vm.SelectedCount);
        Assert.True(vm.Groups[0].Items[0].IsSelected);
        Assert.All(vm.Items.Where(i => i.IsRisky), i => Assert.False(i.IsSelected));
        Assert.True(vm.CleanCommand.CanExecute(null));
    }

    [Fact]
    public async Task Initialize_OnlyOptionalAddonsPresent_PromptsOptInWithoutSuggestingSelectRecommended()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "平台 根");
        Directory.CreateDirectory(root);
        var optAddon = Def("t.opt.addon", "网络辅助组件", RiskTier.TencentAddons, "addon");
        var (vm, dialogs) = await CreateAsync(f, root, new[] { Found(optAddon, root, 4096, 4) });

        Assert.False(vm.IsClientRunning);
        Assert.Equal(1, vm.AvailableCount);
        Assert.Equal(0, vm.SelectedCount);
        Assert.StartsWith("1 项可清理", vm.FoundSummaryText);
        Assert.Equal("optional", Assert.Single(vm.Groups).Key);
        Assert.Contains("只有可选组件与高级项", vm.TierSummary);
        Assert.Contains("按需勾选", vm.TierSummary);
        Assert.False(vm.SelectRecommendedCommand.CanExecute(null));
        Assert.False(vm.ClearSelectionCommand.CanExecute(null));
        Assert.False(vm.PreviewCommand.CanExecute(null));
        Assert.False(vm.CleanCommand.CanExecute(null));
        Assert.True(vm.RescanCommand.CanExecute(null));

        var addon = vm.Items[0];
        Assert.True(addon.Selectable);
        Assert.False(addon.IsBlockedByRunningClient);
        Assert.Equal("可选组件，默认不勾选", addon.RiskLabel);
        addon.IsSelected = true;
        Assert.True(addon.IsSelected);
        Assert.True(vm.CleanCommand.CanExecute(null));
        Assert.True(vm.PreviewCommand.CanExecute(null));
        Assert.Contains("均可还原", vm.TierSummary);
    }

    [Fact]
    public async Task Initialize_OnlyOptionalAddonsPresentWhileClientRunning_ReportsTemporaryUnavailability()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "平台 根");
        Directory.CreateDirectory(root);
        var optAddon = Def("t.opt.addon", "网络辅助组件", RiskTier.TencentAddons, "addon");
        var optAdvanced = Def("t.opt.advanced", "高级可执行组件", RiskTier.ExecutableOrExternal, "advanced");
        var guard = new ToggleProcessGuard { Running = true };
        var scanned = new[] { Found(optAddon, root, 4096, 4), Found(optAdvanced, root, 8192, 5) };
        var (vm, dialogs) = await CreateAsync(f, root, scanned, guard);

        Assert.Equal(0, vm.AvailableCount);
        Assert.Equal(0, vm.SelectedCount);
        Assert.Equal(2, vm.Groups.Single(g => g.Key == "optional").Items.Count);
        Assert.All(vm.Items, i => Assert.True(i.IsBlockedByRunningClient));
        Assert.Contains("只有可选组件与高级项", vm.TierSummary);
        Assert.Contains("暂不可选", vm.TierSummary);
        Assert.Contains("重新扫描", vm.TierSummary);
        Assert.False(vm.SelectRecommendedCommand.CanExecute(null));
        Assert.False(vm.ClearSelectionCommand.CanExecute(null));
        Assert.False(vm.PreviewCommand.CanExecute(null));
        Assert.False(vm.CleanCommand.CanExecute(null));
        Assert.True(vm.RescanCommand.CanExecute(null));
    }

    private static int AvailabilityRank(CleanItemViewModel item) => item.Selectable ? 0 : item.Exists ? 1 : 2;

    private static void AssertAvailabilityThenRiskOrder(CleanViewModel vm)
    {
        var ranks = vm.Items.Select(AvailabilityRank).ToList();
        Assert.Equal(ranks.OrderBy(r => r), ranks);
        foreach (var bucket in vm.Items.GroupBy(AvailabilityRank))
        {
            Assert.Equal(bucket.Select(i => i.Tier).OrderBy(t => t), bucket.Select(i => i.Tier));
        }
    }

    private static async Task<CleanViewModel> CreateRealPlatformAsync(TempFixture f, string root, bool wegame)
    {
        var lolPolicy = new PathPolicy(f.Env);
        var wgPolicy = new WeGamePathPolicy(f.Env);
        var rootDetector = new FixedRootDetector(wegame ? null : new DetectedRoot(root, CompleteEvidence(), "固定测试根"));
        var wgRootDetector = new FixedRootDetector(wegame ? new DetectedRoot(root, CompleteEvidence(), "固定测试根") : null);
        string logPath = Path.Combine(f.BaseDir, "real-app.log");
        var services = new AppServices
        {
            Catalog = new ItemCatalog(),
            Policy = lolPolicy,
            RootDetector = rootDetector,
            Scanner = new Scanner(lolPolicy),
            ProcessGuard = new NoProcessGuard(),
            SettingsStore = new JsonSettingsStore(Path.Combine(f.BaseDir, "real-settings.json")),
            Log = new FileOperationLog(logPath, enabled: false),
            Locator = new QuarantineLocator(),
            Privilege = new NoPrivilege(),
            WeGameCatalog = new WeGameCatalog(),
            WeGamePolicy = wgPolicy,
            WeGameRootDetector = wgRootDetector,
            WeGameScanner = new Scanner(wgPolicy),
            WeGameProcessGuard = new NoProcessGuard(),
            DataDirectory = Path.Combine(f.BaseDir, "real-data"),
            LogFilePath = logPath,
            DiagnosticsDirectory = Path.Combine(f.BaseDir, "real-diag"),
        };
        var vm = new CleanViewModel(services, new RecordingDialogs());
        await vm.InitializeAsync();
        return vm;
    }

    [Fact]
    public async Task Initialize_WithRealCatalogs_ShowsOnlyScannedEntriesForEachPlatform()
    {
        using var f = new TempFixture();
        TempFixture.Write(f.Root, @"LeagueClient\a.log", "x");
        TempFixture.Write(f.Root, @"TCLS\a.tmp", "x");
        TempFixture.Write(f.Root, @"tiny_cache\empty.bin", "");

        var lol = await CreateRealPlatformAsync(f, f.Root, wegame: false);
        Assert.False(lol.IsWeGame);
        Assert.Equal(3, lol.Items.Count);
        Assert.Equal(new[] { "logs.leagueclient", "tmp.tcls", "cache.update" }, lol.Items.Select(i => i.Id));
        Assert.All(lol.Items, i => Assert.True(i.Exists));
        Assert.DoesNotContain(lol.Items, i => i.Id == "logs.game");
        Assert.All(lol.Items, i => Assert.False(i.IsProtected));
        Assert.DoesNotContain(lol.Groups, g => g.Key == "protected");
        AssertAvailabilityThenRiskOrder(lol);
        Assert.All(lol.Items, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(i.Description));
            Assert.False(string.IsNullOrWhiteSpace(i.DisplayPath));
            Assert.False(string.IsNullOrWhiteSpace(i.SizeText));
        });
        Assert.True(lol.Items.Single(i => i.Id == "logs.leagueclient").Selectable);
        Assert.DoesNotContain(lol.Items, i => i.Id == "logs.game");
        var zeroCache = lol.Items.Single(i => i.Id == "cache.update");
        Assert.True(zeroCache.Selectable);
        Assert.Equal("0 B · 1 个文件", zeroCache.SizeText);
        var recommended = lol.Groups.Single(g => g.Key == "recommended");
        int zeroIndex = recommended.Items.IndexOf(zeroCache);
        Assert.True(zeroIndex >= 0);
        Assert.Equal(3, recommended.Items.Count);
        Assert.Equal(new[] { "logs.leagueclient", "tmp.tcls", "cache.update" }, recommended.Items.Select(i => i.Id));
        Assert.All(recommended.Items, i => Assert.True(i.Selectable));

        string wgRoot = Path.Combine(f.BaseDir, "WeGame 测试根");
        Directory.CreateDirectory(wgRoot);
        TempFixture.Write(wgRoot, "wegame.exe", "MZ-WG");
        TempFixture.Write(wgRoot, "wgcore.dll", "MZ-CORE");
        Directory.CreateDirectory(Path.Combine(wgRoot, "apps"));
        Directory.CreateDirectory(Path.Combine(wgRoot, "data"));
        TempFixture.Write(wgRoot, @"log\a.log", "x");
        TempFixture.Write(wgRoot, @"tiny_cache\t.bin", "");
        TempFixture.Write(wgRoot, @"tcls\Tenio\TenioDL\a.bin", "x");
        var wg = await CreateRealPlatformAsync(f, wgRoot, wegame: true);
        Assert.True(wg.IsWeGame);
        Assert.Equal(3, wg.Items.Count);
        Assert.Equal(new[] { "wegame.log", "wegame.tiny_cache", "wegame.tcls_teniodl" }, wg.Items.Select(i => i.Id));
        Assert.All(wg.Items, i => Assert.True(i.Exists));
        Assert.DoesNotContain(wg.Items, i => i.Id == "wegame.tlog");
        Assert.All(wg.Items, i => Assert.False(i.IsProtected));
        Assert.DoesNotContain(wg.Groups, g => g.Key == "protected");
        AssertAvailabilityThenRiskOrder(wg);
        Assert.All(wg.Items, i =>
        {
            Assert.False(string.IsNullOrWhiteSpace(i.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(i.Description));
            Assert.False(string.IsNullOrWhiteSpace(i.DisplayPath));
            Assert.False(string.IsNullOrWhiteSpace(i.SizeText));
        });
        Assert.DoesNotContain(wg.Items, i => i.Id == "wegame.tlog");
        var tenio = wg.Items.Single(i => i.Id == "wegame.tcls_teniodl");
        Assert.True(tenio.Selectable);
        Assert.Equal("可选组件，默认不勾选", tenio.RiskLabel);
        var zeroWg = wg.Items.Single(i => i.Id == "wegame.tiny_cache");
        Assert.True(zeroWg.Selectable);
        Assert.Equal("0 B · 1 个文件", zeroWg.SizeText);
    }

    [Fact]
    public async Task Initialize_HidesMissingEntries_KeepsVisibleSortingCorrect()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "排序测试根");
        Directory.CreateDirectory(root);
        var t0Found = Def("t0.found", "一级命中", RiskTier.LogsAndTemp, "t0f");
        var t0Missing = Def("t0.missing", "一级未命中", RiskTier.LogsAndTemp, "t0m");
        var t1Found = Def("t1.found", "二级命中", RiskTier.CachesAndBackups, "t1f");
        var t1Missing = Def("t1.missing", "二级未命中", RiskTier.CachesAndBackups, "t1m");
        var t2Found = Def("t2.found", "三级命中", RiskTier.TencentAddons, "t2f");
        var t2Missing = Def("t2.missing", "三级未命中", RiskTier.TencentAddons, "t2m");
        var t3Found = Def("t3.found", "四级命中", RiskTier.ExecutableOrExternal, "t3f");
        var t3Missing = Def("t3.missing", "四级未命中", RiskTier.ExecutableOrExternal, "t3m");
        var scanned = new[]
        {
            Missing(t3Missing, root), Found(t3Found, root, 30, 3),
            Missing(t1Missing, root), Found(t1Found, root, 10, 1),
            Missing(t0Missing, root), Found(t0Found, root, 5, 1),
            Missing(t2Missing, root), Found(t2Found, root, 20, 2),
        };
        var (vm, _) = await CreateAsync(f, root, scanned);

        Assert.Equal(new[] { "t0.found", "t1.found", "t2.found", "t3.found" },
            vm.Items.Select(i => i.Id));
        Assert.All(vm.Items, i => Assert.True(i.Exists));
        Assert.DoesNotContain(vm.Items, i => i.Id.EndsWith(".missing", StringComparison.Ordinal));
        Assert.Equal(new[] { "t0.found", "t1.found" },
            vm.Groups.Single(g => g.Key == "recommended").Items.Select(i => i.Id));
        Assert.Equal(new[] { "t2.found", "t3.found" },
            vm.Groups.Single(g => g.Key == "optional").Items.Select(i => i.Id));
        Assert.Equal(2, vm.SelectedCount);

        var guard = new ToggleProcessGuard { Running = true };
        var runningScanned = new[] { Missing(t2Missing, root), Found(t3Found, root, 30, 3), Found(t2Found, root, 20, 2), Missing(t0Missing, root), Found(t0Found, root, 5, 1) };
        var (runningVm, _) = await CreateAsync(f, root, runningScanned, guard);
        Assert.Equal(new[] { "t0.found", "t2.found", "t3.found" }, runningVm.Items.Select(i => i.Id));
        Assert.True(runningVm.Items[0].Selectable);
        Assert.True(runningVm.Items[1].IsBlockedByRunningClient);
        Assert.False(runningVm.Items[1].Selectable);
        Assert.True(runningVm.Items[2].IsBlockedByRunningClient);
        Assert.False(runningVm.Items[2].Selectable);
    }

    [Fact]
    public async Task Initialize_ZeroByteSingleFileEntry_RemainsVisibleAndSelectable()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "零字节测试根");
        Directory.CreateDirectory(root);
        var missingLow = Def("t0.missing", "低风险未命中", RiskTier.LogsAndTemp, "missing-low");
        var zero = Def("t1.zero", "零字节单文件缓存", RiskTier.CachesAndBackups, "zero");
        var missingOptional = Def("t2.missing", "可选未命中", RiskTier.TencentAddons, "missing-opt");
        var scanned = new[]
        {
            Missing(missingLow, root),
            new ScannedItem(zero, Path.Combine(root, zero.RelativePath), 0, 1, Exists: true),
            Missing(missingOptional, root),
        };
        var (vm, _) = await CreateAsync(f, root, scanned);

        var zeroVm = vm.Items.Single(i => i.Id == "t1.zero");
        Assert.True(zeroVm.Exists);
        Assert.True(zeroVm.Selectable);
        Assert.Equal("0 B · 1 个文件", zeroVm.SizeText);
        Assert.Equal(new[] { "t1.zero" }, vm.Items.Select(i => i.Id));
        Assert.DoesNotContain(vm.Items, i => i.Id is "t0.missing" or "t2.missing");
        var recommended = vm.Groups.Single(g => g.Key == "recommended");
        Assert.Equal("t1.zero", Assert.Single(recommended.Items).Id);
    }

    [Fact]
    public async Task Initialize_HidesMissingEntries_OmitsEmptyGroups_AndSortsRemainingByAvailabilityThenTier()
    {
        using var f = new TempFixture(createGameSkeleton: false);
        string root = Path.Combine(f.BaseDir, "隐藏分组测试根");
        Directory.CreateDirectory(root);
        var missingProtected = Def("t.protected.missing", "安全研究项", RiskTier.TencentAddons, "pm", isProtected: true);
        var recFound = Def("t.rec", "推荐项", RiskTier.CachesAndBackups, "rec");
        var optFound = Def("t.opt", "可选组件", RiskTier.TencentAddons, "opt");
        var advFound = Def("t.adv", "高级项", RiskTier.ExecutableOrExternal, "adv");
        var missingOpt = Def("t.opt.missing", "不存在的可选组件", RiskTier.TencentAddons, "om");
        var scanned = new[] { Missing(missingProtected, root), Missing(missingOpt, root), Found(advFound, root, 30, 3), Found(optFound, root, 20, 2), Found(recFound, root, 10, 1) };
        var (vm, _) = await CreateAsync(f, root, scanned);

        Assert.Equal(new[] { "t.rec", "t.opt", "t.adv" }, vm.Items.Select(i => i.Id));
        Assert.All(vm.Items, i => Assert.True(i.Exists));
        Assert.DoesNotContain(vm.Items, i => i.Id is "t.protected.missing" or "t.opt.missing");
        Assert.Equal(2, vm.Groups.Count);
        Assert.Equal("recommended", vm.Groups[0].Key);
        Assert.Equal("t.rec", Assert.Single(vm.Groups[0].Items).Id);
        Assert.Equal("optional", vm.Groups[1].Key);
        Assert.Equal(new[] { "t.opt", "t.adv" }, vm.Groups[1].Items.Select(i => i.Id));
        Assert.DoesNotContain(vm.Groups, g => g.Key == "protected");
    }
    [Fact]
    public async Task Initialize_FeedbackFiles_AreCountedAndSelectable()
    {
        using var f = new TempFixture();
        WriteFeedbackMixedFiles(f);
        var vm = await CreateRealPlatformAsync(f, f.Root, wegame: false);

        var feedback = Assert.Single(vm.Items);
        Assert.Equal("addon.feedback", feedback.Id);
        Assert.True(feedback.Exists);
        Assert.True(feedback.Selectable);
        Assert.Equal(29, feedback.Scan.Bytes);
        Assert.Equal(7, feedback.Scan.FileCount);
        Assert.Equal("29 B · 7 个文件", feedback.SizeText);
        Assert.Null(feedback.Note);
        Assert.Equal("可选组件，默认不勾选", feedback.RiskLabel);
        Assert.Equal("optional", Assert.Single(vm.Groups).Key);
        Assert.Equal("addon.feedback", Assert.Single(vm.Groups[0].Items).Id);
    }

    private static void WriteFeedbackMixedFiles(TempFixture f)
    {
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\ACE-GDPClient32.dll", "1234567");
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\ACE-HW32.dll", "12345");
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\feedback.exe", "MZ-FB");
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\content.wad", "WAD");
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\content.wad.client", "WADC");
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\content.vfs", "VFS");
        TempFixture.Write(f.Root, @"LeagueClient\FeedBack\ShaderCache.dx11.dll", "SC");
    }

    [Fact]
    public void Execute_FeedbackFiles_MovesDirectoryToQuarantineAndRestores()
    {
        using var f = new TempFixture();
        WriteFeedbackMixedFiles(f);
        var policy = TestKit.Policy(f);
        var store = TestKit.Store(f);
        var plan = TestKit.BuildPlan(policy, new Scanner(policy), f.Root, d => d.Id == "addon.feedback");
        var entry = Assert.Single(plan.Entries);
        Assert.Equal(29, entry.Bytes);
        Assert.Equal(7, entry.FileCount);

        var report = TestKit.Run(plan, store, policy, new FakeGuard(), time: new FixedTimeProvider());
        Assert.Equal(1, report.Succeeded);
        Assert.Equal(0, report.Failed);
        Assert.Equal(29, report.FreedBytes);
        Assert.False(Directory.Exists(f.P(@"LeagueClient\FeedBack")));
        var session = Assert.Single(store.ListSessions());
        Assert.Equal(7, session.Entries.Count(e => e.Kind == "file"));
        Assert.Contains(session.Entries, e => e.OriginalPath.EndsWith(@"ACE-GDPClient32.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(session.Entries, e => e.OriginalPath.EndsWith(@"feedback.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(session.Entries, e => e.OriginalPath.EndsWith(@"content.wad", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(session.Entries, e => e.OriginalPath.EndsWith(@"ShaderCache.dx11.dll", StringComparison.OrdinalIgnoreCase));

        var restore = store.Restore(session.SessionId, new RestoreOptions { RootValidator = r => TestKit.Detector(policy).ValidateRoot(r).Passed });
        Assert.False(restore.HasConflicts);
        Assert.Equal("1234567", File.ReadAllText(f.P(@"LeagueClient\FeedBack\ACE-GDPClient32.dll")));
        Assert.Equal("MZ-FB", File.ReadAllText(f.P(@"LeagueClient\FeedBack\feedback.exe")));
        Assert.Equal("WAD", File.ReadAllText(f.P(@"LeagueClient\FeedBack\content.wad")));
        Assert.Equal("SC", File.ReadAllText(f.P(@"LeagueClient\FeedBack\ShaderCache.dx11.dll")));
    }

    [Fact]
    public void ProtectionPolicy_FeedbackIsExempt_OtherRulesUnchanged()
    {
        using var f = new TempFixture();
        var policy = TestKit.Policy(f);
        var catalog = new ItemCatalog();
        var feedback = catalog.Find("addon.feedback")!;
        foreach (var name in new[] { "ACE-GDPClient32.dll", "BugTrace.dll", "feedback.exe", "FEEDBACK.EXE", "sample.wad", "sample.wad.client", "sample.vfs", "ShaderCache.dx11.dll", "ShaderCache.exe" })
        {
            Assert.True(policy.Evaluate(feedback, f.P(@"LeagueClient\FeedBack\" + name), f.Root).Allowed, name);
        }

        var otherDll = policy.Evaluate(catalog.Find("addon.cross")!, f.P(@"Cross\addon.dll"), f.Root);
        Assert.False(otherDll.Allowed);
        Assert.Equal(ItemState.SkippedProtected, otherDll.DenyState);
        Assert.Equal("PROTECTED_EXTENSION", otherDll.Code);
        var otherExe = policy.Evaluate(catalog.Find("addon.cross")!, f.P(@"Cross\addon.exe"), f.Root);
        Assert.False(otherExe.Allowed);
        Assert.Equal(ItemState.SkippedProtected, otherExe.DenyState);
        Assert.Equal("PROTECTED_EXTENSION", otherExe.Code);
        var otherShader = policy.Evaluate(catalog.Find("addon.cross")!, f.P(@"Cross\ShaderCache.dx11.wad.client"), f.Root);
        Assert.False(otherShader.Allowed);
        Assert.Equal("PROTECTED_SHADERCACHE", otherShader.Code);

        var protectedSegment = policy.Evaluate(feedback, f.P(@"LeagueClient\FeedBack\AntiCheatExpert\ACE-HW32.dll"), f.Root);
        Assert.False(protectedSegment.Allowed);
        Assert.Equal(ItemState.SkippedProtected, protectedSegment.DenyState);
        Assert.Equal("PROTECTED_SEGMENT", protectedSegment.Code);

        string wgRoot = Path.Combine(f.BaseDir, "wegame 测试根");
        Directory.CreateDirectory(wgRoot);
        var wgPolicy = new WeGamePathPolicy(f.Env);
        var wgDef = new WeGameCatalog().Find("wegame.tcls_teniodl")!;
        foreach (var name in new[] { "ace.dll", "ace.exe" })
        {
            var wgDenied = wgPolicy.Evaluate(wgDef, Path.Combine(wgRoot, @"tcls\Tenio\TenioDL\" + name), wgRoot);
            Assert.False(wgDenied.Allowed, name);
            Assert.Equal(ItemState.SkippedProtected, wgDenied.DenyState);
            Assert.Equal("PROTECTED_EXTENSION", wgDenied.Code);
        }
    }

    [Fact]
    public void CatalogCopy_FieldsAreCompleteAndConsistent()
    {
        var lol = new ItemCatalog();
        var wg = new WeGameCatalog();
        Assert.Equal(37, lol.Items.Count);
        Assert.Equal(27, wg.Items.Count);
        Assert.DoesNotContain(lol.Items, i => i.IsProtected);
        Assert.DoesNotContain(wg.Items, i => i.IsProtected);
        Assert.Null(lol.Find("protected.tenprotect_tenio"));
        Assert.Null(lol.Find("protected.tenprotect_tphelper_tenio"));
        var banned = new[] { "智能", "一键", "彻底", "极速" };
        foreach (var d in lol.Items.Concat(wg.Items))
        {
            Assert.False(string.IsNullOrWhiteSpace(d.DisplayName), d.Id);
            Assert.Equal(d.DisplayName, d.DisplayName.Trim());
            Assert.False(d.DisplayName.EndsWith("。", StringComparison.Ordinal), d.Id);
            Assert.False(string.IsNullOrWhiteSpace(d.Description), d.Id);
            Assert.Equal(d.Description, d.Description.Trim());
            Assert.EndsWith("。", d.Description);
            Assert.DoesNotContain("；", d.Description);
            Assert.DoesNotContain("仅存在时显示", d.Description);
            Assert.DoesNotContain("结构存在时显示", d.Description);
            Assert.False(string.IsNullOrWhiteSpace(d.Consequence), d.Id);
            Assert.Equal(d.Consequence, d.Consequence.Trim());
            Assert.EndsWith("。", d.Consequence);
            Assert.DoesNotContain("；", d.Consequence);
            Assert.DoesNotContain("清理后：", d.Consequence);
            foreach (var phrase in new[] { "保留目录本身", "保留目录结构", "保留目录", "保留空目录", "保留当前活动日志", "不递归子目录", "保留当前数据和第一层备份" })
            {
                Assert.DoesNotContain(phrase, d.Description);
                Assert.DoesNotContain(phrase, d.Consequence);
            }

            var vm = new CleanItemViewModel(new ScannedItem(d, string.Empty, 0, 0, Exists: false), _ => { });
            Assert.False(string.IsNullOrWhiteSpace(vm.DisplayPath), d.Id);
            Assert.StartsWith("清理后：", vm.ConsequenceLabel);
            Assert.EndsWith("。", vm.ConsequenceLabel);
            Assert.False(string.IsNullOrWhiteSpace(vm.RiskLabel), d.Id);
            Assert.False(string.IsNullOrWhiteSpace(vm.SelectionToolTip), d.Id);
            if (d.VersionSensitive) Assert.False(string.IsNullOrWhiteSpace(vm.ExperimentTag), d.Id);
            else Assert.Equal(string.Empty, vm.ExperimentTag);
            foreach (var text in new[] { d.DisplayName, d.Description, d.Consequence, vm.ConsequenceLabel, vm.RiskLabel, vm.ExperimentTag, vm.DisplayPath, vm.SelectionToolTip })
                foreach (var word in banned) Assert.DoesNotContain(word, text);
        }
    }
}
