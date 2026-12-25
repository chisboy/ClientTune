using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using ClientTune.App.ViewModels;

namespace ClientTune.App.Views;

public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 2;
    private const double RestoredMargin = 12;
    private const double RestoredCornerRadius = 24;
    private const double TitleBarHeight = 46;

    private readonly Effect? _shellShadow;
    private bool _allowClose;
    private bool _waitingForStop;

    public MainWindow()
    {
        InitializeComponent();
        _shellShadow = WindowShell.Effect;
        StateChanged += (_, _) => ApplyWindowStateVisuals();
        ApplyWindowStateVisuals();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowMessageHook);
    }

    // 圆角透明窗口最大化时按当前显示器工作区定位，避免覆盖任务栏。
    private IntPtr WindowMessageHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo) return IntPtr.Zero;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return IntPtr.Zero;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        mmi.MaxPosition.X = info.Work.Left - info.Monitor.Left;
        mmi.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
        mmi.MaxSize.X = info.Work.Right - info.Work.Left;
        mmi.MaxSize.Y = info.Work.Bottom - info.Work.Top;
        Marshal.StructureToPtr(mmi, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    private void ApplyWindowStateVisuals()
    {
        if (WindowShell is null || SidebarShell is null || MaximizeButton is null) return;
        bool maximized = WindowState == WindowState.Maximized;
        WindowShell.Margin = maximized ? new Thickness(0) : new Thickness(RestoredMargin);
        WindowShell.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(RestoredCornerRadius);
        SidebarShell.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(RestoredCornerRadius, 0, 0, RestoredCornerRadius);
        WindowShell.Effect = maximized ? null : _shellShadow;

        if (MaximizeGlyph is not null && RestoreGlyph is not null)
        {
            MaximizeGlyph.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
            RestoreGlyph.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        }
        string tip = maximized ? "还原" : "最大化";
        MaximizeButton.ToolTip = tip;
        AutomationProperties.SetName(MaximizeButton, tip);

        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome is not null)
        {
            chrome.CaptionHeight = TitleBarHeight + (maximized ? 0 : RestoredMargin);
            chrome.ResizeBorderThickness = maximized ? new Thickness(0) : new Thickness(9);
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || DataContext is not MainViewModel vm || !vm.Clean.IsExecuting) return;
        // 关闭窗口：先请求取消，再等待当前移动在安全边界结束，不把移动留给后台继续。
        e.Cancel = true;
        if (_waitingForStop) return;
        _waitingForStop = true;
        vm.Clean.RequestStopForClose();
        vm.Clean.CancelCommand.Execute(null);
        while (vm.Clean.IsExecuting) await Task.Delay(50);
        _allowClose = true;
        Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
