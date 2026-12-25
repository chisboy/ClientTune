using ClientTune.Infrastructure.Tuning;

namespace ClientTune.App.ViewModels;

/// <summary>侧栏「整体概览」的实时调优状态。只读取真实注册表/文件属性，不缓存历史操作结果；启动、进入调优页及每次主操作/还原后刷新。进行中的旧检查不会覆盖较新的结果。</summary>
public sealed class OverviewViewModel : ObservableObject
{
    private readonly FullscreenOptimizationViewModel _fullscreen;
    private readonly GameSettingsLockViewModel _lock;
    private readonly CleanViewModel _clean;
    private int _version;
    private string _fullscreenStatusText = "检查中…";
    private string _fullscreenTone = "neutral";
    private string _lockStatusText = "检查中…";
    private string _lockTone = "neutral";

    public OverviewViewModel(FullscreenOptimizationViewModel fullscreen, GameSettingsLockViewModel lockSettings, CleanViewModel clean)
    {
        _fullscreen = fullscreen;
        _lock = lockSettings;
        _clean = clean;
    }

    public string FullscreenStatusText { get => _fullscreenStatusText; private set => SetField(ref _fullscreenStatusText, value); }
    /// <summary>neutral（中性/未全部应用）、success、warning（部分应用）、danger（读取受限）。</summary>
    public string FullscreenTone { get => _fullscreenTone; private set => SetField(ref _fullscreenTone, value); }
    public string LockStatusText { get => _lockStatusText; private set => SetField(ref _lockStatusText, value); }
    public string LockTone { get => _lockTone; private set => SetField(ref _lockTone, value); }

    public async Task RefreshAsync()
    {
        int version = Interlocked.Increment(ref _version);
        try
        {
            var fullTask = _fullscreen.InspectStatusAsync();
            var lockTask = _lock.InspectStatusAsync();
            await Task.WhenAll(fullTask, lockTask);
            if (version != Volatile.Read(ref _version)) return;
            (string text, string tone) = DescribeFullscreen(fullTask.Result);
            (string lockText, string lockTone) = DescribeLock(lockTask.Result);
            FullscreenStatusText = text; FullscreenTone = tone;
            LockStatusText = lockText; LockTone = lockTone;
        }
        catch (Exception)
        {
            if (version != Volatile.Read(ref _version)) return;
            FullscreenStatusText = "检查失败"; FullscreenTone = "danger";
            LockStatusText = "检查失败"; LockTone = "danger";
        }
    }

    public static (string Text, string Tone) DescribeFullscreen(FullscreenOptimizationStatus s)
    {
        if (s.Unreadable > 0) return ($"部分未知 {s.Enabled}/{s.Installed}", "danger");
        if (s.Installed == 0) return ("未检测到程序", "neutral");
        if (s.Enabled == s.Installed) return ($"已禁用 {s.Enabled}/{s.Installed}", "success");
        if (s.Enabled == 0) return ($"禁用 0/{s.Installed}", "neutral");
        return ($"部分禁用 {s.Enabled}/{s.Installed}", "warning");
    }

    public static (string Text, string Tone) DescribeLock(GameSettingsLockStatus s)
    {
        if (s.Unreadable > 0) return ($"部分未知 {s.Locked}/{s.Installed}", "danger");
        if (s.Installed == 0) return ("未找到配置文件", "neutral");
        if (s.Locked == s.Installed) return ($"已全部锁定 {s.Locked}/{s.Installed}", "success");
        if (s.Locked == 0) return ($"锁定 0/{s.Installed}", "neutral");
        return ($"部分锁定 {s.Locked}/{s.Installed}", "warning");
    }

    /// <summary>导出本地诊断报告时使用的概览快照。</summary>
    public string StatusSummary => $"附加组件：可清理 {_clean.AvailableCount} 项，已选 {_clean.SelectedCount} 项；全屏优化：{FullscreenStatusText}；设置锁定：{LockStatusText}";
}
