using System;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace c.ai_wpf
{
    /// <summary>
    /// 把 Bot 回覆中常見的 Markdown（標題、**粗體**、清單、[連結](url)）轉成 TextBlock 的 Inlines。
    /// 用法：&lt;TextBlock local:MarkdownText.Source="{Binding Text}"/&gt;
    /// </summary>
    public static class MarkdownText
    {
        public static readonly DependencyProperty SourceProperty =
            DependencyProperty.RegisterAttached("Source", typeof(string), typeof(MarkdownText),
                new PropertyMetadata(null, OnSourceChanged));

        public static string GetSource(DependencyObject d) => (string)d.GetValue(SourceProperty);
        public static void SetSource(DependencyObject d, string value) => d.SetValue(SourceProperty, value);

        private static readonly Regex InlineRx =
            new Regex(@"\*\*(?<b>.+?)\*\*|\[(?<lt>[^\]]*)\]\((?<lu>https?://[^)\s]+)\)|`(?<c>[^`]+)`", RegexOptions.Compiled);

        private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tb = d as TextBlock;
            if (tb == null) return;
            tb.Inlines.Clear();

            var lines = ((string)e.NewValue ?? "").Replace("\r\n", "\n").Split('\n');
            bool first = true;
            foreach (var raw in lines)
            {
                string line = raw.TrimEnd();
                if (line.Trim() == "```" || line.Trim().StartsWith("```")) continue;
                if (!first) tb.Inlines.Add(new LineBreak());
                first = false;

                var h = Regex.Match(line, @"^\s*#{1,6}\s+(.*)$");
                if (h.Success)
                {
                    tb.Inlines.Add(new Bold(new Run(h.Groups[1].Value)));
                    continue;
                }
                var li = Regex.Match(line, @"^(\s*)[-*]\s+(.*)$");
                if (li.Success) line = li.Groups[1].Value + "• " + li.Groups[2].Value;

                AddInlines(tb, line);
            }
        }

        private static void AddInlines(TextBlock tb, string line)
        {
            int pos = 0;
            foreach (Match m in InlineRx.Matches(line))
            {
                if (m.Index > pos) tb.Inlines.Add(new Run(line.Substring(pos, m.Index - pos)));
                if (m.Groups["b"].Success)
                {
                    tb.Inlines.Add(new Bold(new Run(m.Groups["b"].Value)));
                }
                else if (m.Groups["lu"].Success)
                {
                    string text = m.Groups["lt"].Value;
                    var link = new Hyperlink(new Run(string.IsNullOrWhiteSpace(text) ? "連結" : text))
                    {
                        NavigateUri = new Uri(m.Groups["lu"].Value)
                    };
                    link.RequestNavigate += (s, e) =>
                    {
                        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
                        catch { /* 開不了瀏覽器就忽略 */ }
                    };
                    tb.Inlines.Add(link);
                }
                else
                {
                    tb.Inlines.Add(new Run(m.Groups["c"].Value) { FontFamily = new System.Windows.Media.FontFamily("Consolas") });
                }
                pos = m.Index + m.Length;
            }
            if (pos < line.Length) tb.Inlines.Add(new Run(line.Substring(pos)));
        }
    }
}
