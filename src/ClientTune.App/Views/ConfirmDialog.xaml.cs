using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using ClientTune.App.Services;

namespace ClientTune.App.Views;

public partial class ConfirmDialog : Window, INotifyPropertyChanged
{
    private bool _acknowledged;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string HeaderText { get; }
    public string SummaryText { get; }
    public IReadOnlyList<ConfirmationRow> Rows { get; }
    public Visibility AckVisible { get; }
    public Visibility HasRows => Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public bool Acknowledged
    {
        get => _acknowledged;
        set
        {
            if (_acknowledged == value) return;
            _acknowledged = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Acknowledged)));
            OkButton.IsEnabled = value;
        }
    }

    public ConfirmDialog(string title, string summary, IReadOnlyList<ConfirmationRow> rows, bool requiresAcknowledge, string okText, string cancelText = "取消")
    {
        InitializeComponent();
        Title = title; HeaderText = title; SummaryText = summary; Rows = rows;
        AckVisible = requiresAcknowledge ? Visibility.Visible : Visibility.Collapsed;
        AckCheck.Content = "我已了解，继续清理";
        OkButton.Content = okText;
        CancelButton.Content = cancelText;
        OkButton.IsEnabled = !requiresAcknowledge;
        DataContext = this;
        Loaded += (_, _) => { if (requiresAcknowledge) AckCheck.Focus(); else CancelButton.Focus(); };
    }

    // 自绘标题栏后，双击标题栏会触发系统最大化；确认框是临时模态窗口，仅保留拖动与边缘缩放，故拦截该消息。
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(SuppressCaptionDoubleClick);
    }

    private static IntPtr SuppressCaptionDoubleClick(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmNcLButtonDblClk = 0x00A3;
        if (msg == WmNcLButtonDblClk) handled = true;
        return IntPtr.Zero;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (AckVisible == Visibility.Visible && !Acknowledged) return;
        DialogResult = true;
    }
}

