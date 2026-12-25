using System.Collections.ObjectModel;
using ClientTune.App.Services;
using ClientTune.Infrastructure.Cli;

namespace ClientTune.App.ViewModels;

/// <summary>导航条目。IsChild=true 表示从属于前一个顶层入口，在侧栏中缩进并缩小图标。</summary>
public sealed record NavItem(string Title, string Subtitle, bool IsChild = false);

public sealed class MainViewModel : ObservableObject
{
    private readonly AppServices _s;
    private int _selectedIndex;

    public CleanViewModel Clean { get; }
    public QuarantineViewModel Quarantine { get; }
    public FullscreenOptimizationViewModel FullscreenOptimization { get; }
    public GameSettingsLockViewModel GameSettingsLock { get; }
    public SettingsViewModel Settings { get; }
    public OverviewViewModel Overview { get; }
    public ObservableCollection<NavItem> NavItems { get; } = new()
    {
        new NavItem("附加组件", "清理日志、缓存与附加组件"),
        new NavItem("恢复中心", "还原已清理的文件", true),
        new NavItem("全屏优化", "关闭六个程序的全屏优化"),
        new NavItem("设置锁定", "把三个设置文件设为只读"),
        new NavItem("设置", "保管位置、日志与诊断"),
    };

    public MainViewModel(AppServices services, IDialogService dialogs,
        FullscreenOptimizationViewModel? fullscreenOptimization = null,
        GameSettingsLockViewModel? gameSettingsLock = null)
    {
        _s = services;
        Clean = new CleanViewModel(services, dialogs);
        Quarantine = new QuarantineViewModel(services, dialogs);
        FullscreenOptimization = fullscreenOptimization ?? new FullscreenOptimizationViewModel(log: services.Log);
        GameSettingsLock = gameSettingsLock ?? new GameSettingsLockViewModel(log: services.Log);
        Settings = new SettingsViewModel(services, dialogs);
        Overview = new OverviewViewModel(FullscreenOptimization, GameSettingsLock, Clean);
        Settings.OverviewProvider = () => Overview.StatusSummary;
        FullscreenOptimization.Completed += (_, _) => _ = Overview.RefreshAsync();
        GameSettingsLock.Completed += (_, _) => _ = Overview.RefreshAsync();
        // 启动默认停在「附加组件」，同时立即读取真实调优状态，不能等首次进入调优页才检查。
        _ = Overview.RefreshAsync();
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (!SetField(ref _selectedIndex, value)) return;
            OnPropertyChanged(nameof(CurrentPage));
            if (value == 1) _ = Quarantine.RefreshAsync();
            if (value is 2 or 3) _ = Overview.RefreshAsync();
            if (value == 4) Settings.Load();
        }
    }

    // 0 附加组件（整理） / 1 附加组件下级·恢复中心 / 2 全屏优化 / 3 设置锁定 / 4 设置。各页独立持有命令与结果。
    public object CurrentPage => SelectedIndex switch { 1 => Quarantine, 2 => FullscreenOptimization, 3 => GameSettingsLock, 4 => Settings, _ => Clean };
    public string VersionText => "v" + ToolInfo.Version;
    public string PrivilegeText => _s.Privilege.IsElevated ? "管理员权限" : "普通权限";
    public string PrivilegeHint => _s.Privilege.IsElevated ? "可处理受保护位置；所有操作仅在本机进行" : "个人文件夹可正常处理；如遇权限提示，可右键选「以管理员身份运行」";
}
