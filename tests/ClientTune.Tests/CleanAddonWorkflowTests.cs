using ClientTune.App.Services;
using ClientTune.App.ViewModels;
using ClientTune.Core;
using ClientTune.Infrastructure;
using Xunit;

namespace ClientTune.Tests;

/// <summary>附加组件工作流：只展示实际找到的内容，分组可折叠，批量操作遵守可选组件逐项确认边界。</summary>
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
        public bool AllowRisky { get; set; } = true;
        public int RiskyPrompts { get; private set; }
        public string? LastPick { get; set; }
        public string? PickFolder(string? initialDirectory, string title) => LastPick;
        public void ShowMessage(string title, string message) { }
        public bool ConfirmClean(string title, string summary, IReadOnlyList<ConfirmationRow> rows, bool requiresAcknowledge) => false;
        public bool ConfirmRiskyItem(ConfirmationRow row) { RiskyPrompts++; return AllowRisky; }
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
    public async Task Initialize_BuildsActualOnlyGroups_AndBulkActionsKeepOptionalOptIn()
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
            Found(protectedItem, root, 9999, 9, supported: false), Missing(protectedItem, root),
        };
        var (vm, dialogs) = await CreateAsync(f, root, scanned);

        // 识别来源只展示来源与平台，不附加任何数值评价。
        Assert.Equal("固定测试根 · 英雄联盟", vm.RootSource);
        Assert.Equal(5, vm.Items.Count);
        Assert.DoesNotContain(vm.Items, i => i.Id.StartsWith("t.missing", StringComparison.Ordinal));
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

        // 取消一项后，全选推荐仅恢复推荐项；不触发风险确认，也不自动选择可选组件。
        var first = vm.Groups[0].Items[0]; first.IsSelected = false;
        Assert.Equal(1, vm.SelectedCount); Assert.Equal("已选 1 项", vm.Groups[0].SelectedBadgeText);
        Assert.True(vm.SelectRecommendedCommand.CanExecute(null));
        vm.SelectRecommendedCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount); Assert.True(first.IsSelected); Assert.All(vm.Groups[1].Items, i => Assert.False(i.IsSelected)); Assert.Equal(0, dialogs.RiskyPrompts);

        // 可选组件被拒绝时不勾选；同意后才加入，并在组头累计。
        dialogs.AllowRisky = false; var optional = vm.Groups[1].Items[0];
        optional.IsSelected = true;
        Assert.False(optional.IsSelected); Assert.Equal(1, dialogs.RiskyPrompts); Assert.Equal(2, vm.SelectedCount); Assert.Empty(vm.Groups[1].SelectedBadgeText);
        dialogs.AllowRisky = true; optional.IsSelected = true;
        Assert.True(optional.IsSelected); Assert.Equal(2, dialogs.RiskyPrompts); Assert.Equal(3, vm.SelectedCount); Assert.Equal("已选 1 项", vm.Groups[1].SelectedBadgeText);

        // 取消全选包含已确认的可选项；再次全选推荐不会重新勾选它。
        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount); Assert.All(vm.Items, i => Assert.False(i.IsSelected)); Assert.Contains("尚未勾选", vm.TierSummary);
        Assert.All(vm.Groups, g => Assert.Empty(g.SelectedBadgeText));
        Assert.False(vm.ClearSelectionCommand.CanExecute(null)); Assert.False(vm.PreviewCommand.CanExecute(null)); Assert.False(vm.CleanCommand.CanExecute(null));
        vm.SelectRecommendedCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount); Assert.All(vm.Groups[0].Items, i => Assert.True(i.IsSelected)); Assert.All(vm.Groups[1].Items, i => Assert.False(i.IsSelected)); Assert.Equal(2, dialogs.RiskyPrompts);
        Assert.True(vm.CleanCommand.CanExecute(null)); Assert.False(vm.SelectRecommendedCommand.CanExecute(null));
    }

    [Fact]
    public async Task Initialize_NoActuallyFoundItems_ReportsCleanEmptyStateWithoutZeroByteRows()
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
        Assert.True(vm.RescanCommand.CanExecute(null)); Assert.Equal(0, dialogs.RiskyPrompts);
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

        // 执行器对 Tier 2/3 的拒绝必须先于确认对话框生效：点击、程序赋值和批量选择都不能绕过，也不弹确认。
        var addon = vm.Groups.Single(g => g.Key == "optional").Items[0];
        addon.IsSelected = true;
        addon.ForceSelectWithoutPrompt();
        Assert.False(addon.IsSelected);
        Assert.Equal(0, dialogs.RiskyPrompts);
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
        Assert.Equal(0, dialogs.RiskyPrompts);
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
        Assert.Contains("逐项确认", vm.TierSummary);
        Assert.False(vm.SelectRecommendedCommand.CanExecute(null));
        Assert.False(vm.ClearSelectionCommand.CanExecute(null));
        Assert.False(vm.PreviewCommand.CanExecute(null));
        Assert.False(vm.CleanCommand.CanExecute(null));
        Assert.True(vm.RescanCommand.CanExecute(null));

        var addon = vm.Items[0];
        Assert.True(addon.Selectable);
        Assert.False(addon.IsBlockedByRunningClient);
        Assert.Equal("可选组件 · 默认不勾选", addon.RiskLabel);
        addon.IsSelected = true;
        Assert.True(addon.IsSelected);
        Assert.Equal(1, dialogs.RiskyPrompts);
        Assert.True(vm.CleanCommand.CanExecute(null));
        Assert.True(vm.PreviewCommand.CanExecute(null));
        Assert.Contains("逐项确认", vm.TierSummary);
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
        Assert.Equal(0, dialogs.RiskyPrompts);
    }
}
