using System.Collections.ObjectModel;
using System.IO;
using ClientTune.Core;
using ClientTune.Infrastructure.Tuning;

namespace ClientTune.App.ViewModels;

/// <summary>界面展示用的单文件处理结果；状态、原因与验证结果直接来自 Tuning 服务。</summary>
public sealed class TuningResultRow
{
    public TuningResultRow(TweakFileResult source)
    {
        Name = source.Name;
        Path = source.Path;
        Category = source.Category ?? string.Empty;
        Status = source.Status;
        Reason = source.Reason;
        Verified = source.Verified;
    }

    public string Name { get; }
    public string Path { get; }
    /// <summary>全屏模块的「局外客户端」或「局内客户端」；锁定模块为空。</summary>
    public string Category { get; }
    public string Status { get; }
    public string Reason { get; }
    public bool? Verified { get; }
    public string StatusLabel => Status switch
    {
        TweakStatuses.Success => "成功",
        TweakStatuses.Skipped => "跳过",
        TweakStatuses.Failed => "失败",
        _ => Status,
    };
    public string VerificationLabel => Verified == true ? "已回读确认" : Verified == false ? "未通过验证" : string.Empty;
}

/// <summary>「设置锁定」页展示的固定目标及用途。</summary>
public sealed record TuningFileInfo(string Name, string Purpose);

/// <summary>全屏优化页的目标分组：同一分类下的程序共用一个目标目录。</summary>
public sealed record FullscreenTargetGroup(string Category, string Directory, IReadOnlyList<string> FileNames);

/// <summary>全屏优化与设置锁定两个调优页的公共运行状态：切换忙碌态并展示服务返回的结果，不复制或绕过业务判断。每页有独立的主命令与还原命令；共享 IsBusy 防重入，任一操作运行时两个按钮均禁用。</summary>
public abstract class TuningPageViewModel : ObservableObject
{
    private bool _isBusy;
    private bool _hasResults;
    private int _successCount;
    private int _skippedCount;
    private int _failedCount;
    private string _statusMessage;
    private string _statusTone = "neutral";
    private string _lastRunText = string.Empty;
    private string _successHint = string.Empty;
    private string _skippedHint = string.Empty;
    private string _failedHint = string.Empty;

    protected TuningPageViewModel(string initialStatus)
    {
        _statusMessage = initialStatus;
        RunCommand = new AsyncRelayCommand(RunAsync, () => !IsBusy);
    }

    public AsyncRelayCommand RunCommand { get; }
    /// <summary>一次主操作或还原完成并已展示结果后触发，供侧栏整体概览重新读取真实状态。</summary>
    public event EventHandler? Completed;
    public ObservableCollection<TuningResultRow> Results { get; } = new();
    public abstract string RunButtonText { get; }
    /// <summary>还原类按钮文字（全屏：关闭禁用全屏优化；锁定：解锁）；忙碌时统一提示稍候。</summary>
    public virtual string SecondaryButtonText => string.Empty;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(RunButtonText));
            OnPropertyChanged(nameof(SecondaryButtonText));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasResults { get => _hasResults; private set { if (SetField(ref _hasResults, value)) OnPropertyChanged(nameof(IsEmpty)); } }
    public bool IsEmpty => !HasResults;
    public int SuccessCount { get => _successCount; private set => SetField(ref _successCount, value); }
    public int SkippedCount { get => _skippedCount; private set => SetField(ref _skippedCount, value); }
    public int FailedCount { get => _failedCount; private set => SetField(ref _failedCount, value); }
    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string StatusTone { get => _statusTone; private set => SetField(ref _statusTone, value); }
    public string LastRunText { get => _lastRunText; private set => SetField(ref _lastRunText, value); }
    /// <summary>指标副标题随最近一次写入/还原或加锁/解锁变化，避免还原后仍显示“已写入”。</summary>
    public string SuccessHint { get => _successHint; private set => SetField(ref _successHint, value); }
    public string SkippedHint { get => _skippedHint; private set => SetField(ref _skippedHint, value); }
    public string FailedHint { get => _failedHint; private set => SetField(ref _failedHint, value); }

    protected void SetMetricHints(string success, string skipped, string failed)
    {
        SuccessHint = success;
        SkippedHint = skipped;
        FailedHint = failed;
    }

    /// <summary>主操作：保持原有公开方法，供按钮与隔离验收调用。</summary>
    public Task RunAsync() => RunExclusiveAsync(ExecuteCore, "正在处理…");

    protected async Task RunExclusiveAsync(Func<TuningExecution> operation, string busyMessage)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = busyMessage;
        StatusTone = "neutral";
        try
        {
            var outcome = await Task.Run(operation);
            Results.Clear();
            foreach (var result in outcome.Results) Results.Add(new TuningResultRow(result));
            SuccessCount = outcome.Results.Count(r => r.Status == TweakStatuses.Success);
            SkippedCount = outcome.Results.Count(r => r.Status == TweakStatuses.Skipped);
            FailedCount = outcome.Results.Count(r => r.Status == TweakStatuses.Failed);
            HasResults = true;
            LastRunText = "最近运行：" + outcome.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss");
            SetMetricHints(outcome.SuccessHint, outcome.SkippedHint, outcome.FailedHint);
            StatusMessage = outcome.Message;
            StatusTone = outcome.Tone;
            Completed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // 服务已对单个文件逐项容错；此处兜底极端情况（如目录参数无法解析），保证界面可用。
            Results.Clear();
            SuccessCount = SkippedCount = FailedCount = 0;
            HasResults = false;
            LastRunText = string.Empty;
            StatusMessage = "运行失败：" + ex.Message;
            StatusTone = "danger";
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected abstract TuningExecution ExecuteCore();

    protected sealed record TuningExecution(IReadOnlyList<TweakFileResult> Results, string Message, string Tone, DateTimeOffset GeneratedAt,
        string SuccessHint, string SkippedHint, string FailedHint);
}

/// <summary>「全屏优化」页：默认使用 TuningDefaults 的两组目录；可写入禁用标记，也可仅移除该标记以恢复默认全屏优化。</summary>
public sealed class FullscreenOptimizationViewModel : TuningPageViewModel
{
    private readonly FullscreenOptimizationService _service;
    private readonly IOperationLog? _log;
    private readonly string _targetDirectory;
    private readonly string _gameDirectory;

    /// <param name="targetDirectory">局外客户端（LeagueClient）目录覆盖，默认取 TuningDefaults。</param>
    /// <param name="flagStore">验收可注入的兼容性标记存储，默认写真实 HKCU Layers。</param>
    /// <param name="gameDirectory">局内客户端（Game）目录覆盖，默认取 TuningDefaults；省略时不影响原有两参数调用。</param>
    public FullscreenOptimizationViewModel(string? targetDirectory = null, ICompatibilityFlagStore? flagStore = null, string? gameDirectory = null, IOperationLog? log = null)
        : base("尚未运行。点「开始优化」写入禁用标记；点「关闭禁用全屏优化」移除该标记。缺失文件会跳过。")
    {
        _service = new FullscreenOptimizationService(flagStore);
        _log = log;
        _targetDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(targetDirectory) ? TuningDefaults.LeagueClientDirectory : targetDirectory.Trim());
        _gameDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(gameDirectory) ? TuningDefaults.GameDirectory : gameDirectory.Trim());
        TargetGroups = new[]
        {
            new FullscreenTargetGroup(FullscreenOptimizationService.ExternalClientCategory, _targetDirectory, FullscreenOptimizationService.DefaultClientFileNames),
            new FullscreenTargetGroup(FullscreenOptimizationService.InGameClientCategory, _gameDirectory, FullscreenOptimizationService.DefaultGameFileNames),
        };
        UndoCommand = new AsyncRelayCommand(RestoreAsync, () => !IsBusy);
        SetMetricHints("已写入并回读通过", "已有标记或文件缺失", "权限不足或回读未生效");
    }

    public override string RunButtonText => IsBusy ? "正在处理…" : "开始优化";
    public override string SecondaryButtonText => IsBusy ? "处理中…" : "关闭禁用全屏优化";
    /// <summary>关闭禁用全屏优化：只移除本模块写入的标记并回读，不是清理，也不删除文件。</summary>
    public AsyncRelayCommand UndoCommand { get; }
    /// <summary>局外客户端目录（保留旧属性名以兼容既有绑定与调用）。</summary>
    public string TargetDirectory => _targetDirectory;
    /// <summary>局内客户端目录（英雄联盟\Game）。</summary>
    public string GameDirectory => _gameDirectory;
    public IReadOnlyList<FullscreenTargetGroup> TargetGroups { get; }
    public string RegistryPath => RegistryCompatibilityFlagStore.DisplayPath;
    public string Effect => FullscreenOptimizationService.EffectDescription;
    public string Provenance => "只写当前用户的程序兼容性标记，不改 exe。关闭时只移除 DISABLEDXMAXIMIZEDWINDOWEDMODE，保留其他标记。";
    /// <summary>只读查询真实状态，供侧栏整体概览使用；不写入或删除标记。</summary>
    public Task<FullscreenOptimizationStatus> InspectStatusAsync() => Task.Run(() => _service.InspectStatus(_targetDirectory, _gameDirectory));

    private void RecordReport(FullscreenOptimizationReport report)
    {
        if (_log == null) return;
        _log.Info("fullscreen-optimization", $"界面操作={report.Operation}；成功={report.Succeeded}；跳过={report.Skipped}；失败={report.Failed}；局外目录={report.TargetDirectory}；局内目录={report.GameDirectory}");
        foreach (var failed in report.Results.Where(r => r.Status == TweakStatuses.Failed))
            _log.Error("fullscreen-optimization", $"[{failed.Category}] {failed.Name}：{failed.Reason}", failed.Name, "TWEAK_FAILED");
    }

    protected override TuningExecution ExecuteCore()
    {
        var report = _service.Execute(_targetDirectory, _gameDirectory);
        RecordReport(report);
        string message = report.Failed > 0
            ? $"{report.Failed} 个文件失败，其余已处理；请查看下方原因。"
            : report.Succeeded > 0
                ? $"已为 {report.Succeeded} 个文件写入禁用标记，回读通过。"
                : "没有需要写入标记的文件。";
        string tone = report.Failed > 0 ? "danger" : report.Succeeded > 0 ? "success" : "neutral";
        return new TuningExecution(report.Results, message, tone, report.GeneratedAt,
            "已写入并回读通过", "已有标记或文件缺失", "权限不足或回读未生效");
    }

    public Task RestoreAsync() => RunExclusiveAsync(ExecuteRestoreCore, "正在移除禁用标记…");

    private TuningExecution ExecuteRestoreCore()
    {
        var report = _service.Restore(_targetDirectory, _gameDirectory);
        RecordReport(report);
        string message = report.Failed > 0
            ? $"{report.Failed} 个文件失败，其余已处理；请查看下方原因。"
            : report.Succeeded > 0
                ? $"已移除 {report.Succeeded} 个文件的禁用标记，回读通过，恢复 Windows 默认全屏优化。"
                : "没有需要移除的禁用标记。";
        string tone = report.Failed > 0 ? "danger" : report.Succeeded > 0 ? "success" : "neutral";
        return new TuningExecution(report.Results, message, tone, report.GeneratedAt,
            "已移除标记并回读通过", "未设标记或文件缺失", "权限不足或回读未生效");
    }
}

/// <summary>「设置锁定」页：说明三个设置文件的用途并加只读保护；也可仅解除这些目标的只读属性。</summary>
public sealed class GameSettingsLockViewModel : TuningPageViewModel
{
    private readonly GameSettingsLockService _service;
    private readonly IOperationLog? _log;
    private readonly string _targetDirectory;
    private readonly IReadOnlyList<TuningFileInfo> _targetFiles;

    public GameSettingsLockViewModel(string? targetDirectory = null, IFileAttributeStore? fileStore = null, IOperationLog? log = null)
        : base("尚未运行。点「立即锁定」为下列文件添加只读属性；点「解锁」移除只读属性。均不改文件内容。")
    {
        _service = new GameSettingsLockService(fileStore);
        _log = log;
        _targetDirectory = Path.GetFullPath(string.IsNullOrWhiteSpace(targetDirectory) ? TuningDefaults.GameConfigDirectory : targetDirectory.Trim());
        _targetFiles = GameSettingsLockService.DefaultTargetFileNames
            .Select(name => new TuningFileInfo(name, GameSettingsLockService.PurposeFor(name)))
            .ToList();
        UndoCommand = new AsyncRelayCommand(UnlockAsync, () => !IsBusy);
        SetMetricHints("已设为只读并回读", "已是只读或文件缺失", "权限不足或回读未生效");
    }

    public override string RunButtonText => IsBusy ? "正在处理…" : "立即锁定";
    public override string SecondaryButtonText => IsBusy ? "处理中…" : "解锁";
    /// <summary>解锁：仅移除目标文件的 ReadOnly 位以恢复可写，不写回或替换内容。</summary>
    public AsyncRelayCommand UndoCommand { get; }
    public string TargetDirectory => _targetDirectory;
    public IReadOnlyList<TuningFileInfo> TargetFiles => _targetFiles;
    public string Provenance => "只读保护期间，游戏内调整可能无法保存。点「解锁」恢复可写，不改内容；再点「立即锁定」可重新保护。";
    /// <summary>只读查询三个目标的只读状态，供侧栏整体概览使用；不改动属性。</summary>
    public Task<GameSettingsLockStatus> InspectStatusAsync() => Task.Run(() => _service.InspectStatus(_targetDirectory));

    private void RecordReport(GameSettingsLockReport report)
    {
        if (_log == null) return;
        _log.Info("lock-game-settings", $"界面操作={report.Operation}；成功={report.Succeeded}；跳过={report.Skipped}；失败={report.Failed}；目录={report.TargetDirectory}；未修改内容={!report.ContentModified}");
        foreach (var failed in report.Results.Where(r => r.Status == TweakStatuses.Failed))
            _log.Error("lock-game-settings", $"{failed.Name}：{failed.Reason}", failed.Name, "TWEAK_FAILED");
    }

    protected override TuningExecution ExecuteCore()
    {
        var report = _service.Execute(_targetDirectory);
        RecordReport(report);
        string message = report.Failed > 0
            ? $"{report.Failed} 个文件失败，其余已处理；请查看下方原因。"
            : report.Succeeded > 0
                ? $"{report.Succeeded} 个文件已设为只读，回读通过。"
                : "没有需要锁定为只读的文件。";
        string tone = report.Failed > 0 ? "danger" : report.Succeeded > 0 ? "success" : "neutral";
        return new TuningExecution(report.Results, message, tone, report.GeneratedAt,
            "已设为只读并回读", "已是只读或文件缺失", "权限不足或回读未生效");
    }

    public Task UnlockAsync() => RunExclusiveAsync(ExecuteUnlockCore, "正在解除只读属性…");

    private TuningExecution ExecuteUnlockCore()
    {
        var report = _service.Unlock(_targetDirectory);
        RecordReport(report);
        string message = report.Failed > 0
            ? $"{report.Failed} 个文件失败，其余已处理；请查看下方原因。"
            : report.Succeeded > 0
                ? $"{report.Succeeded} 个文件已恢复可写，回读通过。"
                : "没有需要解锁的文件。";
        string tone = report.Failed > 0 ? "danger" : report.Succeeded > 0 ? "success" : "neutral";
        return new TuningExecution(report.Results, message, tone, report.GeneratedAt,
            "已解除只读并回读", "本来可写或文件缺失", "权限不足或回读未生效");
    }
}
