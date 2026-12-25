using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace ClientTune.App.Views;

public partial class SettingsView : UserControl
{
    private const string AuthorRepositoryUrl = "https://github.com/chisboy";

    public SettingsView() { InitializeComponent(); }

    private void AuthorRepository_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(AuthorRepositoryUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            new NoticeDialog("作者仓库", "无法打开默认浏览器，请手动访问：" + AuthorRepositoryUrl) { Owner = Window.GetWindow(this) }.ShowDialog();
        }
    }
}
