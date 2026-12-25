using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using ClientTune.App.Services;
using ClientTune.Core;
using ClientTune.Infrastructure;
using ClientTune.Infrastructure.Cli;

namespace ClientTune.App.ViewModels;

public sealed class EvidenceBadge : ObservableObject
{
    public string Label { get; init; } = string.Empty;
    public bool Passed { get; init; }
    public string Mark => Passed ? "✓" : "✗";
    public string StateText => Passed ? "通过" : "缺失";
}

public sealed class CleanItemViewModel : ObservableObject
{
    private readonly Action<CleanItemViewModel> _selectionChanged;
    private readonly Func<CleanItemViewModel, bool> _confirmRisky;
    private bool _isSelected;
    private bool _acknowledged;
    private bool _clientRunning;

    public ScannedItem Scan { get; }

    public CleanItemViewModel(ScannedItem scan, Action<CleanItemViewModel> selectionChanged, Func<CleanItemViewModel, bool> confirmRisky)
    {
        Scan = scan;
        _selectionChanged = selectionChanged;
        _confirmRisky = confirmRisky;
    }

    public CleanItemDefinition Definition => Scan.Definition;
    public string Id => Definition.Id;
    public string DisplayName => Definition.DisplayName;
    public string Description => Definition.Description;
    public string RelativePath => Definition.RelativePath;
    /// <summary>界面用路径说明：WeGame 根目录 *.log 的 RelativePath 为空串，需显示为可读位置。</summary>
    public string DisplayPath => string.IsNullOrWhiteSpace(RelativePath) ? "安装根目录顶层（*.log，不递归）" : RelativePath;
    public string Consequence => Definition.Consequence;
    public bool IsRisky => Definition.IsRisky;
    public bool IsProtected => Definition.IsProtected;
    public bool IsSupported => Scan.Supported;
    public bool Exists => Scan.Exists;
    // CleanExecutor 在检测到相关进程时拒绝所有 Tier 2/3 条目；选择阶段提前禁用，避免逐项确认后必然被跳过。
    public bool IsBlockedByRunningClient => _clientRunning && IsRisky && !IsProtected;
    public bool Selectable => Scan.Exists && Scan.Supported && !IsBlockedByRunningClient;
    public int Tier => (int)Definition.Tier;
    public string TierLabel => Tier switch { 0 => "日志与临时文件", 1 => "缓存与旧备份", 2 => "可选附加组件", _ => "可执行组件" };
    public string RiskLabel => IsProtected ? "受保护 · 不清理" : !IsRisky ? "推荐清理 · 可还原" : IsBlockedByRunningClient ? "客户端运行中 · 暂不可选" : Tier == 3 ? "高级选项 · 默认不勾选" : "可选组件 · 默认不勾选";
    public string SelectionToolTip => IsProtected
        ? "受保护内容仅展示，不清理"
        : IsBlockedByRunningClient
            ? "客户端或平台正在运行，此项暂不可选；退出后点「重新扫描」"
            : "勾选后将清理此项；取消勾选则保留原样";
    public string SizeText => $"{UiFormat.Size(Scan.Bytes)} · {Scan.FileCount} 个文件";
    public string ConsequenceLabel => $"清理后：{Consequence}";
    public string ProtectionReason => IsProtected ? "这是游戏安全相关文件，只展示，不清理。" : string.Empty;
    public string? Note => Scan.PermissionLimited ? "当前权限有限，大小可能偏小。" + (Scan.Note ?? string.Empty) : Scan.Note;
    public string ExperimentTag => Definition.VersionSensitive ? "游戏更新后，此项内容可能变化，建议先预览" : string.Empty;
    /// <summary>推荐项与受保护项由分组表达，仅可选组保留逐项风险标签，避免同类标签重复堆叠。</summary>
    public bool ShowRiskTag => IsRisky && !IsProtected;
    public bool HasExtraTags => ShowRiskTag || ExperimentTag.Length > 0;
    internal bool IsWeGameVariant { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value == _isSelected) return;
            if (value && !Selectable) { OnPropertyChanged(); return; }
            if (value && IsRisky && !_acknowledged)
            {
                _acknowledged = _confirmRisky(this);
                if (!_acknowledged) { OnPropertyChanged(); return; }
            }
            if (!value) _acknowledged = false;
            _isSelected = value;
            OnPropertyChanged();
            _selectionChanged(this);
        }
    }

    public void ForceUnselect()
    {
        _acknowledged = false;
        if (!_isSelected) return;
        _isSelected = false;
        OnPropertyChanged(nameof(IsSelected));
    }

    public void ForceSelectWithoutPrompt()
    {
        if (_isSelected || !Selectable) return;
        _isSelected = true;
        OnPropertyChanged(nameof(IsSelected));
    }

    internal void UpdateClientRunningState(bool running)
    {
        if (_clientRunning == running) return;
        _clientRunning = running;
        OnPropertyChanged(nameof(IsBlockedByRunningClient));
        OnPropertyChanged(nameof(Selectable));
        OnPropertyChanged(nameof(RiskLabel));
        OnPropertyChanged(nameof(SelectionToolTip));
    }
}

/// <summary>可折叠的清单分组：推荐、可选、受保护各自独立；组头实时显示项数、体积与已选数量。</summary>
public sealed class CleanGroupViewModel : ObservableObject
{
    private bool _isExpanded;

    public CleanGroupViewModel(string key, string title, string subtitle, string tone, IEnumerable<CleanItemViewModel> items, bool expanded)
    {
        Key = key; Title = title; Subtitle = subtitle; Tone = tone;
        Items = new ObservableCollection<CleanItemViewModel>(items);
        _isExpanded = expanded;
    }

    public string Key { get; }
    public string Title { get; }
    public string Subtitle { get; }
    /// <summary>success / warning / neutral，仅控制组头左侧细色条。</summary>
    public string Tone { get; }
    public ObservableCollection<CleanItemViewModel> Items { get; }
    public int SelectedCount => Items.Count(i => i.IsSelected);
    public string CountSummary => $"{Items.Count} 项 · 约 {UiFormat.Size(Items.Sum(i => i.Scan.Bytes))}";
    public string SelectedBadgeText => SelectedCount == 0 ? string.Empty : $"已选 {SelectedCount} 项";
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetField(ref _isExpanded, value)) return;
            OnPropertyChanged(nameof(ToggleText));
            OnPropertyChanged(nameof(ToggleAccessibleName));
        }
    }
    public string ToggleText => IsExpanded ? "收起" : "展开";
    public string ToggleAccessibleName => (IsExpanded ? "收起" : "展开") + Title;

    public void Refresh()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedBadgeText));
    }
}

public sealed class CleanViewModel : ObservableObject
{
    private readonly AppServices _s;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<DetectedRoot> _candidates = Array.Empty<DetectedRoot>();
    private string _rootPath = string.Empty;
    private string _rootSource = string.Empty;
    private string _rootStatusText = "正在查找游戏位置…";
    private bool _hasRoot;
    private string _clientStatusText = string.Empty;
    private bool _isClientRunning;
    private bool _isScanning;
    private bool _isExecuting;
    private double _progressValue;
    private string _progressText = string.Empty;
    private string _selectionSummary = "正在生成清理清单…";
    private string _tierSummary = string.Empty;
    private string _sidebarSelectedDetail = "正在生成清理清单…";
    private string _emptyMessage = string.Empty;
    private bool _hasReport;
    private string _reportFreed = string.Empty;
    private string _reportCounts = string.Empty;
    private string _reportSkipped = string.Empty;
    private string _reportFailures = string.Empty;
    private string _reportQuarantine = string.Empty;
    private string _reportRestoreHint = string.Empty;
    private bool _isWeGame;
    private bool _hasOtherPlatform;
    private bool _lolAvailable;
    private bool _wegameAvailable;

    public ObservableCollection<CleanItemViewModel> Items { get; } = new();
    /// <summary>界面按推荐/可选/受保护分组展示；Items 为全部实际找到的条目，供选择、预览与清理共用。</summary>
    public ObservableCollection<CleanGroupViewModel> Groups { get; } = new();
    public ObservableCollection<EvidenceBadge> Evidence { get; } = new();

    public RelayCommand ChangeDirectoryCommand { get; }
    public AsyncRelayCommand DetectCommand { get; }
    public AsyncRelayCommand RescanCommand { get; }
    public RelayCommand PreviewCommand { get; }
    public AsyncRelayCommand CleanCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand SwitchPlatformCommand { get; }
    public RelayCommand SelectRecommendedCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }

    public CleanViewModel(AppServices services, IDialogService dialogs)
    {
        _s = services;
        _dialogs = dialogs;
        ChangeDirectoryCommand = new RelayCommand(ChangeDirectory, () => CanInteract);
        DetectCommand = new AsyncRelayCommand(() => DetectAsync(true), () => !IsScanning && !IsExecuting);
        RescanCommand = new AsyncRelayCommand(() => RescanAsync(), () => HasRoot && CanInteract);
        PreviewCommand = new RelayCommand(Preview, () => HasRoot && CanInteract && Items.Any(i => i.IsSelected));
        CleanCommand = new AsyncRelayCommand(ExecuteCleanAsync, () => HasRoot && CanInteract && Items.Any(i => i.IsSelected));
        CancelCommand = new RelayCommand(Cancel, () => IsExecuting);
        SwitchPlatformCommand = new RelayCommand(SwitchPlatform, () => HasRoot && CanInteract && HasOtherPlatform);
        SelectRecommendedCommand = new RelayCommand(SelectRecommended, () => CanInteract && Items.Any(i => i.Selectable && !i.IsRisky && !i.IsSelected));
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => CanInteract && Items.Any(i => i.IsSelected));
    }

    // 平台相关服务按当前平台解析；英雄联盟与 WeGame 的特征、白名单、否决表相互独立。
    private IItemCatalog Catalog => IsWeGame ? _s.WeGameCatalog : _s.Catalog;
    private IPathPolicy Policy => IsWeGame ? _s.WeGamePolicy : _s.Policy;
    private IScanner Scanner => IsWeGame ? _s.WeGameScanner : _s.Scanner;
    private IProcessGuard ProcessGuard => IsWeGame ? _s.WeGameProcessGuard : _s.ProcessGuard;

    public bool IsWeGame
    {
        get => _isWeGame;
        private set
        {
            if (!SetField(ref _isWeGame, value)) return;
            OnPropertyChanged(nameof(PlatformName));
            OnPropertyChanged(nameof(PlatformHint));
            OnPropertyChanged(nameof(OtherPlatformButtonText));
            OnPropertyChanged(nameof(EvidenceSectionTitle));
            SwitchPlatformCommand?.RaiseCanExecuteChanged();
        }
    }
    public bool HasOtherPlatform
    {
        get => _hasOtherPlatform;
        private set { if (SetField(ref _hasOtherPlatform, value)) { OnPropertyChanged(nameof(OtherPlatformButtonText)); SwitchPlatformCommand?.RaiseCanExecuteChanged(); } }
    }
    public string PlatformName => IsWeGame ? "WeGame" : "英雄联盟";
    public string PlatformHint => IsWeGame
        ? "将清理 WeGame 的日志、缓存与旧备份；被占用的内容会跳过，活动日志保留。不会关闭游戏或平台。"
        : "将清理英雄联盟的日志、缓存、旧备份和已勾选的可选组件；游戏核心与安全文件不动。";
    public string OtherPlatformButtonText => IsWeGame ? "改为英雄联盟" : "改为 WeGame";
    public string EvidenceSectionTitle => "识别依据";

    public string RootPath { get => _rootPath; private set => SetField(ref _rootPath, value); }
    public string RootSource { get => _rootSource; private set => SetField(ref _rootSource, value); }
    public string RootStatusText { get => _rootStatusText; private set => SetField(ref _rootStatusText, value); }
    public bool HasRoot { get => _hasRoot; private set { if (SetField(ref _hasRoot, value)) { OnPropertyChanged(nameof(CanInteract)); OnPropertyChanged(nameof(CleanButtonText)); RaiseCommandStates(); } } }
    public string ClientStatusText { get => _clientStatusText; private set => SetField(ref _clientStatusText, value); }
    public bool IsClientRunning { get => _isClientRunning; private set => SetField(ref _isClientRunning, value); }
    public bool IsScanning { get => _isScanning; private set { if (SetField(ref _isScanning, value)) { OnPropertyChanged(nameof(CanInteract)); OnPropertyChanged(nameof(CanBrowse)); OnPropertyChanged(nameof(IsBusy)); RaiseCommandStates(); } } }
    public bool IsExecuting { get => _isExecuting; private set { if (SetField(ref _isExecuting, value)) { OnPropertyChanged(nameof(CanInteract)); OnPropertyChanged(nameof(CanBrowse)); OnPropertyChanged(nameof(IsBusy)); OnPropertyChanged(nameof(CleanButtonText)); RaiseCommandStates(); } } }
    public bool CanInteract => HasRoot && !IsScanning && !IsExecuting;
    public bool IsBusy => IsScanning || IsExecuting;
    public bool CanBrowse => !IsScanning && !IsExecuting;
    public double ProgressValue { get => _progressValue; private set => SetField(ref _progressValue, value); }
    public string ProgressText { get => _progressText; private set => SetField(ref _progressText, value); }
    public string SelectionSummary { get => _selectionSummary; private set => SetField(ref _selectionSummary, value); }
    public string TierSummary { get => _tierSummary; private set => SetField(ref _tierSummary, value); }
    /// <summary>只统计实际找到且可勾选的条目；受保护项仅展示，不计入可整理数量。</summary>
    public int AvailableCount => Items.Count(i => i.Selectable);
    public int SelectedCount => Items.Count(i => i.IsSelected);
    public int SidebarProgressMaximum => Math.Max(1, AvailableCount);
    /// <summary>清单卡右上角摘要：只汇总实际找到且可整理的内容，不含仅展示的受保护项。</summary>
    public string FoundSummaryText => $"{AvailableCount} 项可清理 · 约 {UiFormat.Size(Items.Where(i => i.Selectable).Sum(i => i.Scan.Bytes))}";
    public string SidebarSelectedDetail { get => _sidebarSelectedDetail; private set => SetField(ref _sidebarSelectedDetail, value); }
    public string EmptyMessage { get => _emptyMessage; private set => SetField(ref _emptyMessage, value); }
    public bool HasReport { get => _hasReport; private set => SetField(ref _hasReport, value); }
    public string ReportFreed { get => _reportFreed; private set => SetField(ref _reportFreed, value); }
    public string ReportCounts { get => _reportCounts; private set => SetField(ref _reportCounts, value); }
    public string ReportSkipped { get => _reportSkipped; private set => SetField(ref _reportSkipped, value); }
    public string ReportFailures { get => _reportFailures; private set => SetField(ref _reportFailures, value); }
    public string ReportQuarantine { get => _reportQuarantine; private set => SetField(ref _reportQuarantine, value); }
    public string ReportRestoreHint { get => _reportRestoreHint; private set => SetField(ref _reportRestoreHint, value); }
    public string CleanButtonText => IsExecuting ? "正在清理…" : "清理所选内容";

    private void RaiseCommandStates()
    {
        ChangeDirectoryCommand?.RaiseCanExecuteChanged();
        DetectCommand?.RaiseCanExecuteChanged();
        RescanCommand?.RaiseCanExecuteChanged();
        PreviewCommand?.RaiseCanExecuteChanged();
        CleanCommand?.RaiseCanExecuteChanged();
        CancelCommand?.RaiseCanExecuteChanged();
        SwitchPlatformCommand?.RaiseCanExecuteChanged();
        SelectRecommendedCommand?.RaiseCanExecuteChanged();
        ClearSelectionCommand?.RaiseCanExecuteChanged();
    }

    public async Task InitializeAsync()
    {
        await DetectAsync(false);
    }

    private string BuildClientStatus(IReadOnlyList<RunningProcessInfo> processes)
    {
        if (processes.Count == 0) return string.Empty;
        if (IsWeGame)
            return "WeGame 正在运行。被占用的文件会跳过，活动日志会保留；不会关闭平台。";
        return "游戏或平台正在运行。推荐项仍可清理，被占用的文件会跳过；可选组件与高级项暂不可选。退出后点「重新扫描」。不会关闭游戏或平台。";
    }

    private async Task DetectAsync(bool userInitiated, bool? preferWeGame = null)
    {
        IsScanning = true;
        RootStatusText = "正在查找游戏位置…";
        try
        {
            await Task.Yield();
            // 两平台识别互不依赖（进程、注册表、固定路径探测均只读），并行执行以缩短启动等待。
            var lolTask = Task.Run(() => _s.RootDetector.Detect());
            var wgTask = Task.Run(() => _s.WeGameRootDetector.Detect());
            await Task.WhenAll(lolTask, wgTask);
            var lol = lolTask.Result;
            var wg = wgTask.Result;
            _lolAvailable = lol.Candidates.Count > 0;
            _wegameAvailable = wg.Candidates.Count > 0;
            _candidates = Array.Empty<DetectedRoot>();
            var settings = _s.SettingsStore.Load();
            DetectedRoot? chosen = null;
            bool chosenWg = preferWeGame ?? false;

            // 上次使用的路径：先查当前平台，再退回另一平台。
            if (!string.IsNullOrWhiteSpace(settings.LastRootPath))
            {
                if (preferWeGame != false)
                {
                    var r = await Task.Run(() => _s.WeGameRootDetector.TryResolve(settings.LastRootPath!, "上次使用的路径", out _));
                    if (r != null) { chosen = r; chosenWg = true; }
                }
                if (chosen == null && preferWeGame != true)
                {
                    var r = await Task.Run(() => _s.RootDetector.TryResolve(settings.LastRootPath!, "上次使用的路径", out _));
                    if (r != null) { chosen = r; chosenWg = false; }
                }
            }
            if (chosen == null)
            {
                if (preferWeGame == true)
                {
                    if (wg.Candidates.Count > 0 && !wg.IsTie) { chosen = wg.Best; chosenWg = true; }
                }
                else if (preferWeGame == false)
                {
                    if (lol.Candidates.Count > 0 && !lol.IsTie) { chosen = lol.Best; chosenWg = false; }
                }
                else
                {
                    // 自动模式：优先英雄联盟；仅当 WeGame 可唯一确定（或只有 WeGame 候选）时选择 WeGame。
                    if (lol.Candidates.Count > 0 && !lol.IsTie) { chosen = lol.Best; chosenWg = false; }
                    else if (wg.Candidates.Count > 0 && !wg.IsTie) { chosen = wg.Best; chosenWg = true; }
                }
            }

            if (chosen != null)
            {
                IsWeGame = chosenWg;
                _candidates = chosenWg ? wg.Candidates : lol.Candidates;
                HasOtherPlatform = chosenWg ? _lolAvailable : _wegameAvailable;
                await ApplyRootAsync(chosen);
            }
            else
            {
                // 多个候选或无候选：不静默决定；按偏好与可用性选择要展示的失败平台。
                bool showWg = preferWeGame ?? (!_lolAvailable && _wegameAvailable);
                if (preferWeGame == null && _lolAvailable && lol.IsTie && !(wg.Candidates.Count > 0 && !wg.IsTie)) showWg = false;
                IsWeGame = showWg;
                var det = showWg ? wg : lol;
                _candidates = det.Candidates;
                HasOtherPlatform = showWg ? _lolAvailable : _wegameAvailable;
                HasRoot = false;
                RootPath = string.Empty;
                RootSource = string.Empty;
                Evidence.Clear();
                Items.Clear();
                EmptyMessage = string.Empty;
                UpdateTotals();
                string platformName = showWg ? "WeGame" : "英雄联盟";
                if (det.Candidates.Count == 0)
                {
                    RootStatusText = $"未找到{platformName}的安装位置。请点「更换位置」手动选择，工具会自动识别" + (HasOtherPlatform ? $"，也可{HintOtherPlatform(showWg)}。" : "。");
                    var procs = await Task.Run(() => ProcessGuard.ListRelatedProcesses());
                    IsClientRunning = procs.Count > 0;
                    ClientStatusText = BuildClientStatus(procs);
                    _s.Log.Info("detect", $"未找到有效根：{platformName}");
                }
                else
                {
                    RootStatusText = $"找到 {det.Candidates.Count} 个可能的{platformName}位置，无法确定用哪个。请点「更换位置」选择：" + string.Join("；", det.Candidates.Select(c => $"{c.Path}（{c.Source}）"));
                    if (userInitiated) _dialogs.ShowMessage("找到多个可能的游戏位置", RootStatusText);
                }
            }
        }
        catch (Exception ex)
        {
            RootStatusText = "查找失败：" + ex.Message;
            _s.Log.Error("detect", "检测异常：" + ex.Message);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private static string HintOtherPlatform(bool currentIsWeGame) => currentIsWeGame ? "切换到英雄联盟" : "切换到 WeGame";

    private void SwitchPlatform()
    {
        if (!CanInteract || !HasOtherPlatform) return;
        _ = DetectAsync(false, preferWeGame: !IsWeGame);
    }

    private void ChangeDirectory()
    {
        if (!CanBrowse) return;
        string? picked = _dialogs.PickFolder(string.IsNullOrEmpty(RootPath) ? null : RootPath, "选择英雄联盟或 WeGame 安装目录（可选子目录）");
        if (string.IsNullOrEmpty(picked)) return;
        // 先按当前平台校验；失败则尝试另一平台的四重特征，免去用户手动切换。
        IRootDetector primary = IsWeGame ? _s.WeGameRootDetector : _s.RootDetector;
        IRootDetector other = IsWeGame ? _s.RootDetector : _s.WeGameRootDetector;
        var resolved = primary.TryResolve(picked, "手动选择", out var evidence);
        bool targetWg = IsWeGame;
        if (resolved == null)
        {
            var otherResolved = other.TryResolve(picked, "手动选择", out var otherEvidence);
            if (otherResolved != null) { resolved = otherResolved; evidence = otherEvidence; targetWg = !IsWeGame; }
            else
            {
                string msg = "路径未通过四重硬特征校验，尚未更改：\n[英雄联盟] " + string.Join("；", IsWeGame ? otherEvidence.Failures : evidence.Failures) + "\n[WeGame] " + string.Join("；", IsWeGame ? evidence.Failures : otherEvidence.Failures);
                RootStatusText = msg.Replace("\n", " ");
                _dialogs.ShowMessage("目录校验失败", msg);
                return;
            }
        }
        _ = ApplyRootAndScanAsync(resolved, targetWg);
    }

    private async Task ApplyRootAndScanAsync(DetectedRoot root, bool wegame)
    {
        try
        {
            IsScanning = true;
            IsWeGame = wegame;
            HasOtherPlatform = wegame ? _lolAvailable : _wegameAvailable;
            _candidates = Array.Empty<DetectedRoot>();
            await ApplyRootAsync(root);
        }
        catch (Exception ex)
        {
            RootStatusText = "扫描失败：" + ex.Message;
            _s.Log.Error("scan", "扫描异常：" + ex.Message);
        }
        finally { IsScanning = false; }
    }

    private async Task ApplyRootAsync(DetectedRoot root)
    {
        HasRoot = true;
        RootPath = root.Path;
        RootSource = root.Source + " · " + (IsWeGame ? "WeGame" : "英雄联盟");
        Evidence.Clear();
        if (IsWeGame)
        {
            Evidence.Add(new EvidenceBadge { Label = "wegame.exe", Passed = root.Evidence.HasLeagueClientExe });
            Evidence.Add(new EvidenceBadge { Label = "apps 目录", Passed = root.Evidence.HasGameExe });
            Evidence.Add(new EvidenceBadge { Label = "data 目录", Passed = root.Evidence.HasFinalDir });
            Evidence.Add(new EvidenceBadge { Label = "wgcore.dll 或 wgcore 目录", Passed = root.Evidence.HasLauncherEntry });
        }
        else
        {
            Evidence.Add(new EvidenceBadge { Label = @"LeagueClient\LeagueClient.exe", Passed = root.Evidence.HasLeagueClientExe });
            Evidence.Add(new EvidenceBadge { Label = @"Game\League of Legends.exe", Passed = root.Evidence.HasGameExe });
            Evidence.Add(new EvidenceBadge { Label = @"Game\DATA\FINAL", Passed = root.Evidence.HasFinalDir });
            Evidence.Add(new EvidenceBadge { Label = "启动入口（TCLS\\client.exe 或 Riot Client\\Riot Client.exe）", Passed = root.Evidence.HasLauncherEntry });
        }
        RootStatusText = root.Evidence.Passed ? "位置已确认。" : "目录校验失败：" + string.Join("；", root.Evidence.Failures);
        var settings = _s.SettingsStore.Load();
        if (!string.Equals(settings.LastRootPath, root.Path, StringComparison.OrdinalIgnoreCase))
        {
            settings.LastRootPath = root.Path;
            try { _s.SettingsStore.Save(settings); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _s.Log.Error("settings", "保存上次路径失败：" + ex.Message); }
        }
        await RescanAsync();
    }

    private async Task RescanAsync()
    {
        if (!HasRoot) return;
        IsScanning = true;
        EmptyMessage = string.Empty;
        ProgressText = "正在只读扫描可清理的内容…";
        ProgressValue = 0;
        try
        {
            var procs = await Task.Run(() => ProcessGuard.ListRelatedProcesses());
            IsClientRunning = procs.Count > 0;
            ClientStatusText = BuildClientStatus(procs);
            string root = RootPath;
            var progress = new Progress<ScanProgress>(p =>
            {
                ProgressValue = p.Total == 0 ? 0 : p.Completed * 100.0 / p.Total;
                ProgressText = $"正在扫描… 已完成 {p.Completed}/{p.Total}";
            });
            var scanned = await Scanner.ScanAsync(root, Catalog.Items, progress, CancellationToken.None);
            Items.Clear();
            Groups.Clear();
            // 只展示本次真实扫描到且存在的内容，不把不存在的默认项列为 0 B 灰行，避免“可整理”数量虚高、淹没可操作条目。未安装的可选组件仍由扫描器按平台规则决定可见性。
            foreach (var item in scanned)
            {
                if (!item.Exists) continue;
                var vm = new CleanItemViewModel(item, OnItemSelectionChanged, ConfirmRiskyItem) { IsWeGameVariant = IsWeGame };
                vm.UpdateClientRunningState(IsClientRunning);
                Items.Add(vm);
                if (item.Supported && item.Definition.DefaultSelected) vm.ForceSelectWithoutPrompt();
            }
            BuildGroups();
            EmptyMessage = Items.Count == 0 ? "扫描完成，没有发现可清理的内容。" : string.Empty;
            UpdateTotals();
            ProgressText = Items.Count == 0 ? "扫描完成：没有可清理的内容。" : $"扫描完成：找到 {Items.Count} 项，其中 {AvailableCount} 项可清理。";
            ProgressValue = 0;
            _s.Log.Info("scan", $"扫描完成：root={root} existing={Items.Count} selectable={AvailableCount}");
        }
        catch (Exception ex)
        {
            ProgressText = "扫描失败：" + ex.Message;
            _s.Log.Error("scan", "扫描异常：" + ex.Message);
        }
        finally { IsScanning = false; }
    }

    /// <summary>按用途与风险分组；仅推荐组默认展开，可选与受保护组只显示组头摘要，降低首屏纵向噪音。</summary>
    private void BuildGroups()
    {
        AddGroup("recommended", "推荐清理", "日志、缓存与旧备份，可还原", "success", Items.Where(i => !i.IsProtected && !i.IsRisky), expanded: true);
        AddGroup("optional", "可选组件与高级项", "默认不勾选；逐项确认后加入清理", "warning", Items.Where(i => !i.IsProtected && i.IsRisky), expanded: false);
        AddGroup("protected", "受保护 · 仅展示", "游戏安全相关文件，仅展示，不清理", "neutral", Items.Where(i => i.IsProtected), expanded: false);
    }

    private void AddGroup(string key, string title, string subtitle, string tone, IEnumerable<CleanItemViewModel> source, bool expanded)
    {
        var items = source.ToList();
        if (items.Count > 0) Groups.Add(new CleanGroupViewModel(key, title, subtitle, tone, items, expanded));
    }

    /// <summary>全选推荐项：仅选实际存在且可勾选的推荐项；不代替用户确认可选组件，也不清除已勾选的可选项。</summary>
    private void SelectRecommended()
    {
        if (!CanInteract) return;
        foreach (var item in Items.Where(i => i.Selectable && !i.IsRisky && !i.IsSelected)) item.ForceSelectWithoutPrompt();
        UpdateTotals();
    }

    /// <summary>取消所有勾选，含已逐项确认的可选项；同时复位保护规则与用户此前的风险确认。</summary>
    private void ClearSelection()
    {
        if (!CanInteract) return;
        foreach (var item in Items) item.ForceUnselect();
        UpdateTotals();
    }

    private bool ConfirmRiskyItem(CleanItemViewModel item)
    {
        string targets = string.Join(" ; ", Policy.GetTargetPaths(item.Definition, RootPath));
        var row = new ConfirmationRow(item.DisplayName, targets, item.TierLabel, item.Consequence, item.ExperimentTag);
        bool ok = _dialogs.ConfirmRiskyItem(row);
        if (!ok) _s.Log.Info("confirm", $"用户取消勾选 Tier {(int)item.Definition.Tier} 条目", item.Id);
        return ok;
    }

    private void OnItemSelectionChanged(CleanItemViewModel item)
    {
        UpdateTotals();
    }

    private void UpdateTotals()
    {
        var selected = Items.Where(i => i.IsSelected).ToList();
        long bytes = selected.Sum(i => i.Scan.Bytes);
        int files = selected.Sum(i => i.Scan.FileCount);
        int high = selected.Count(i => i.IsRisky);
        SelectionSummary = selected.Count == 0 ? "尚未选择清理内容" : IsWeGame
            ? $"将清理 {selected.Count} 项，共 {files} 个文件（约 {UiFormat.Size(bytes)}），均可还原。"
            : high == 0
                ? $"将清理 {selected.Count} 项，共 {files} 个文件（约 {UiFormat.Size(bytes)}），均可还原。"
                : $"将清理 {selected.Count} 项，共 {files} 个文件（约 {UiFormat.Size(bytes)}），其中 {high} 项为可选组件，均可还原。";
        bool hasBlockedRisky = Items.Any(i => i.IsBlockedByRunningClient);
        bool hasRecommended = Items.Any(i => i.Selectable && !i.IsRisky);
        if (selected.Count == 0)
        {
            TierSummary = AvailableCount == 0
                ? hasBlockedRisky
                    ? "只有可选组件与高级项，客户端运行期间暂不可选。退出后点「重新扫描」。"
                    : "没有可清理的内容。可更换位置或重新扫描。"
                : !hasRecommended
                    ? hasBlockedRisky
                        ? "可选组件与高级项暂不可选。退出客户端或平台后点「重新扫描」。"
                        : "只有可选组件与高级项，默认不勾选。展开分组，逐项确认后加入清理。"
                    : hasBlockedRisky
                        ? "尚未勾选。点「全选推荐」选回日志、缓存与旧备份；可选组件与高级项暂不可选，退出后重新扫描。"
                        : "尚未勾选。点「全选推荐」选回日志、缓存与旧备份，或展开分组逐项选择。";
        }
        else
        {
            TierSummary = IsWeGame
                ? "已选日志、缓存等可重新生成的内容；被占用的文件会跳过，不会关闭游戏。"
                : high > 0
                    ? "已选日志、缓存、旧备份和可选组件。可选内容需逐项确认后才加入。"
                    : hasBlockedRisky
                        ? "推荐项已选中，可取消。可选组件与高级项暂不可选，退出后重新扫描。"
                        : "推荐项已选中，可取消；展开其他分组可查看可选组件。";
        }
        SidebarSelectedDetail = selected.Count == 0
            ? (HasRoot ? "尚未勾选清理内容" : "正在生成清理清单…")
            : $"已选 {files} 个文件 · 约 {UiFormat.Size(bytes)}";
        foreach (var group in Groups) group.Refresh();
        OnPropertyChanged(nameof(AvailableCount));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SidebarProgressMaximum));
        OnPropertyChanged(nameof(FoundSummaryText));
        OnPropertyChanged(nameof(CleanButtonText));
        RaiseCommandStates();
    }

    private CleanPlan? BuildSelectedPlan(out List<CleanItemViewModel> selected)
    {
        selected = Items.Where(i => i.IsSelected).ToList();
        var entries = new List<PlannedEntry>();
        foreach (var vm in selected)
        {
            var targets = Policy.GetTargetPaths(vm.Definition, RootPath);
            if (targets.Count == 0) continue;
            entries.Add(new PlannedEntry(vm.Definition, targets, vm.Scan.Bytes, vm.Scan.FileCount));
        }
        var max = entries.Count == 0 ? RiskTier.LogsAndTemp : entries.Max(e => e.Definition.Tier);
        return entries.Count == 0 ? null : new CleanPlan(RootPath, entries, max);
    }

    private void Preview()
    {
        var plan = BuildSelectedPlan(out var selected);
        if (plan == null) return;
        var sb = new StringBuilder();
        sb.AppendLine("清理前预览：尚未移动或删除任何文件。");
        sb.AppendLine($"游戏位置：{plan.RootPath}");
        sb.AppendLine($"计划清理 {plan.Entries.Count} 项，共 {plan.TotalFiles} 个文件（约 {UiFormat.Size(plan.TotalBytes)}）。");
        sb.AppendLine("确认后，文件会移入恢复中心，可还原，不会永久删除。");
        sb.AppendLine();
        foreach (var e in plan.Entries)
        {
            sb.AppendLine($"• {e.Definition.DisplayName}（{e.FileCount} 个文件，约 {UiFormat.Size(e.Bytes)}）");
            sb.AppendLine("    位置：" + string.Join(" ; ", e.TargetPaths));
            sb.AppendLine("    清理后：" + e.Definition.Consequence);
            if (e.Definition.VersionSensitive) sb.AppendLine("    注意：游戏更新后，此项内容可能变化，请先核对位置。");
            sb.AppendLine();
        }
        sb.AppendLine("清理时，被占用、受保护和正在使用的文件会保留；不会关闭游戏或平台。");
        _dialogs.ShowMessage("清理预览", sb.ToString());
    }

    private async Task ExecuteCleanAsync()
    {
        if (IsExecuting || IsScanning) return;
        var plan = BuildSelectedPlan(out var selected);
        if (plan == null) { _dialogs.ShowMessage("尚未选择内容", "请先勾选至少一项。"); return; }
        var rows = new List<ConfirmationRow>();
        foreach (var e in plan.Entries)
        {
            rows.Add(new ConfirmationRow(e.Definition.DisplayName, string.Join(" ; ", e.TargetPaths), e.Definition.Tier switch { RiskTier.LogsAndTemp => "日志与临时文件", RiskTier.CachesAndBackups => "缓存与旧备份", RiskTier.TencentAddons => "可选附加组件", _ => "可执行组件" }, e.Definition.Consequence, e.Definition.VersionSensitive ? "游戏更新后，此项内容可能变化，请核对位置与影响" : null));
        }
        string summary = $"将清理选中的 {plan.Entries.Count} 项（共 {plan.TotalFiles} 个文件，约 {UiFormat.Size(plan.TotalBytes)}），文件先移入恢复中心，可还原，不会永久删除。不会关闭游戏或 WeGame。" + (plan.ContainsRisky ? "\n\n其中包含可选组件或可执行内容，可能影响部分功能。请先核对上方说明再继续。" : string.Empty);
        if (!_dialogs.ConfirmClean(plan.ContainsRisky ? "确认清理这些内容？包含可选组件" : "确认清理这些内容？", summary, rows, plan.ContainsRisky))
        {
            _s.Log.Info("confirm", "已取消清理确认");
            return;
        }

        var settings = _s.SettingsStore.Load();
        QuarantineStore store;
        try
        {
            string qroot = _s.Locator.ResolveForExecution(RootPath, settings);
            store = _s.CreateStore(qroot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _s.Log.Error("execute", "隔离区不可用：" + ex.Message);
            _dialogs.ShowMessage("无法保存到恢复中心，尚未改动文件", ex.Message + "\n\n如果游戏位于受保护目录，请尝试右键以管理员身份运行本工具。");
            return;
        }

        IsExecuting = true;
        _cts = new CancellationTokenSource();
        ProgressValue = 0;
        ProgressText = "正在清理…";
        try
        {
            var progress = new Progress<ExecutionProgress>(p =>
            {
                ProgressValue = p.Total == 0 ? 0 : p.Index * 100.0 / p.Total;
                ProgressText = $"正在清理… {p.Index}/{p.Total} · {p.ItemId}";
            });
            var executor = new CleanExecutor(Policy);
            var report = await executor.ExecuteAsync(plan, new CleanExecutionOptions { Store = store, ProcessGuard = ProcessGuard, Log = _s.Log }, progress, _cts.Token);
            _s.Log.Info("execute", $"清理结束：succeeded={report.Succeeded} failed={report.Failed} freed={report.FreedBytes} cancelled={report.Cancelled}");
            try
            {
                string json = CliJson.Serialize(ExecutionReportJson.From(report));
                AtomicFile.WriteAllText(AppPaths.LastReportFile, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _s.Log.Error("report", "写入最近报告失败：" + ex.Message); }

            HasReport = true;
            ReportFreed = UiFormat.Size(report.FreedBytes);
            ReportCounts = $"已处理 {report.Attempted} 项：成功 {report.Succeeded} 项，失败 {report.Failed} 项。" + (report.Cancelled ? " 清理已停止，未处理的内容保持原样。" : string.Empty);
            var kept = new List<string>();
            if (report.SkippedProtected > 0) kept.Add($"受保护 {report.SkippedProtected} 项");
            if (report.SkippedOutOfRoot > 0) kept.Add($"不在清理范围 {report.SkippedOutOfRoot} 项");
            if (report.SkippedOccupied > 0) kept.Add($"正在使用 {report.SkippedOccupied} 项");
            if (report.SkippedReparsePoint > 0) kept.Add($"特殊链接 {report.SkippedReparsePoint} 项");
            if (report.SkippedMissing > 0) kept.Add($"已不存在 {report.SkippedMissing} 项");
            if (report.SkippedNotAllowed > 0) kept.Add($"安全规则保留 {report.SkippedNotAllowed} 项");
            long keptCount = (long)report.SkippedProtected + report.SkippedOutOfRoot + report.SkippedOccupied + report.SkippedReparsePoint + report.SkippedMissing + report.SkippedNotAllowed;
            ReportSkipped = kept.Count == 0 ? string.Empty : $"以下 {keptCount} 项未清理，原样保留：{string.Join("、", kept)}。";
            var failed = report.FailedItems;
            ReportFailures = failed.Count == 0 ? string.Empty : $"{report.Failed} 项清理失败，可稍后重试。原因（占用 {report.OccupiedFailures} · 权限不足 {report.PermissionDeniedFailures} · 其他 {report.OtherFailures}）：\n" + string.Join("\n", failed.Take(60).Select(f => $"  {f.ItemId} · {f.Path}：{f.Message}")) + (failed.Count > 60 ? $"\n  ……共 {failed.Count} 条，仅列前 60 条。" : string.Empty);
            ReportQuarantine = report.QuarantineSessionId == null ? "本次没有文件移入恢复中心。" : $"文件已移入恢复中心：{report.QuarantineRoot}";
            ReportRestoreHint = report.QuarantineSessionId == null ? string.Empty : "可在左侧「恢复中心」单项或整批还原。";
            ProgressText = report.Cancelled ? "已停止清理；已处理的内容保留。" : "清理完成。";
            await RescanAsync();
        }
        catch (Exception ex)
        {
            ProgressText = "清理失败：" + ex.Message;
            _s.Log.Error("execute", "清理异常：" + ex.Message);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsExecuting = false;
        }
    }

    private void Cancel()
    {
        if (_cts == null) return;
        ProgressText = "正在停止，不再处理新内容…";
        _s.Log.Info("cancel", "用户请求取消清理");
        _cts.Cancel();
    }

    /// <summary>窗口关闭时调用：置取消标志，并等待工作线程在循环边界停止。</summary>
    public void RequestStopForClose()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}
