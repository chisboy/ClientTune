using System.IO;
using System.Windows;
using ClientTune.App.Views;
using Microsoft.Win32;

namespace ClientTune.App.Services;

public sealed class WpfDialogService : IDialogService
{
    private static Window? Owner => Application.Current?.MainWindow is { IsVisible: true } w ? w : null;

    public string? PickFolder(string? initialDirectory, string title)
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)) dlg.InitialDirectory = initialDirectory;
        bool? ok = Owner != null ? dlg.ShowDialog(Owner) : dlg.ShowDialog();
        return ok == true ? dlg.FolderName : null;
    }

    public void ShowMessage(string title, string message)
    {
        // 应用内信息提示统一使用品牌对话框替代系统 MessageBox；Owner 可空，仍为模态。
        new NoticeDialog(title, message) { Owner = Owner }.ShowDialog();
    }

    public bool ConfirmClean(string title, string summary, IReadOnlyList<ConfirmationRow> rows, bool requiresAcknowledge)
    {
        var dlg = new ConfirmDialog(title, summary, rows, requiresAcknowledge, "开始清理") { Owner = Owner };
        return dlg.ShowDialog() == true;
    }

    public bool ConfirmRiskyItem(ConfirmationRow row)
    {
        var dlg = new ConfirmDialog("确认加入此项", $"此项为附加组件或可执行内容，不在默认清理范围内，清理后可能影响部分游戏功能。\n\n确认后只加入本次清单，开始清理前还会再次确认。", new[] { row }, true, "确认风险，加入清单") { Owner = Owner };
        return dlg.ShowDialog() == true;
    }

    public bool ConfirmPermanentDelete(string title, string message)
    {
        var dlg = new ConfirmDialog(title, message, Array.Empty<ConfirmationRow>(), false, title == "永久清空恢复中心" ? "永久清空，无法恢复" : title == "清除本机日志与缓存" ? "确认清除" : "确认") { Owner = Owner };
        return dlg.ShowDialog() == true;
    }

    public bool AskAlternate(string title, string message)
    {
        bool result = false;
        var dlg = new ConfirmDialog(title, message, Array.Empty<ConfirmationRow>(), false, "还原到备用路径", "保留跳过") { Owner = Owner };
        result = dlg.ShowDialog() == true;
        return result;
    }
}

