using System.Windows;

namespace ClientTune.App.Views;

// 仅用于展示的块类型：把纯文本提示中的条目、路径与注意事项排成主程序相同的正文/条目/说明层级，不改动传入文案。
public sealed record NoticeParagraph(string Text);
public sealed record NoticeBullet(string Title, IReadOnlyList<NoticeDetail> Details);
public sealed record NoticeDetail(string Label, string Value, string Kind);

public partial class NoticeDialog : Window
{
    public string HeaderText { get; }
    public string SummaryText { get; }
    public IReadOnlyList<object> Blocks { get; }

    public NoticeDialog(string title, string message)
    {
        InitializeComponent();
        Title = title;
        HeaderText = title;
        SummaryText = message;
        Blocks = BuildBlocks(message);
        DataContext = this;
        Loaded += (_, _) => OkButton.Focus();
    }

    private static IReadOnlyList<object> BuildBlocks(string message)
    {
        var blocks = new List<object>();
        var paragraphs = new List<string>();
        void FlushParagraph()
        {
            if (paragraphs.Count == 0) return;
            blocks.Add(new NoticeParagraph(string.Join("\n", paragraphs)));
            paragraphs.Clear();
        }

        var lines = (message ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("• ", StringComparison.Ordinal))
            {
                paragraphs.Add(trimmed);
                continue;
            }

            FlushParagraph();
            var details = new List<NoticeDetail>();
            string title = trimmed[2..].Trim();
            int j = i + 1;
            while (j < lines.Length)
            {
                string next = lines[j];
                string nextTrimmed = next.Trim();
                if (nextTrimmed.Length == 0) { j++; continue; }
                if (next.Length == nextTrimmed.Length) break;
                string detail = nextTrimmed;
                int colon = detail.IndexOf('：');
                string label = colon > 0 && colon <= 8 ? detail[..(colon + 1)] : string.Empty;
                string value = label.Length > 0 ? detail[label.Length..].TrimStart() : detail;
                string kind = label == "位置：" ? "Path" : label == "注意：" ? "Note" : "Text";
                details.Add(new NoticeDetail(label, value, kind));
                j++;
            }
            blocks.Add(new NoticeBullet(title, details));
            i = j - 1;
        }
        FlushParagraph();
        return blocks;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
