using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Preview;
using FileAssistant.Core.Features.Search;
using FileAssistant.Indexing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Preview;

internal static class SearchTextPreview
{
    public static async Task<string?> ReadAsync(SearchFile file, ContentPreviewQuery? query, CancellationToken token)
    {
        return query is null || file.IsFolder || file.IsReparsePoint ? null : await Task.Run(() =>
            LocalSearchFiles.ReadContentPreview(file.FullPath, query, token)?.ReplaceLineEndings("\n"), token);
    }

    public static void Render(RichTextBlock target, ScrollViewer viewport, string text, string path,
        ElementTheme theme, double fontSize, IReadOnlyList<string>? terms = null)
    {
        target.TextHighlighters.Clear();
        viewport.ChangeView(null, 0, null, disableAnimation: true);
        if (terms is null)
        {
            CodeSyntaxHighlighter.Populate(target, text, path, theme, fontSize);
            return;
        }

        target.Blocks.Clear();
        bool code = SyntaxTokenizer.SupportsHighlight(path) && !SyntaxTokenizer.IsMarkdown(path);
        target.FontFamily = new FontFamily(code ? "Consolas" : "Segoe UI Variable Text, Microsoft YaHei UI");
        target.FontSize = fontSize;
        target.LineHeight = fontSize * 1.52;
        var run = new Run { Text = text, Foreground = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceTextBrush") };
        var paragraph = new Paragraph();
        paragraph.Inlines.Add(run);
        target.Blocks.Add(paragraph);

        var ranges = new List<TextRange>();
        foreach (var term in terms)
        {
            if (term.Length == 0) continue;
            int offset = 0;
            while (offset < text.Length)
            {
                int match = text.IndexOf(term, offset, StringComparison.OrdinalIgnoreCase);
                if (match < 0) break;
                ranges.Add(new TextRange { StartIndex = match, Length = term.Length });
                offset = match + term.Length;
            }
        }
        if (ranges.Count == 0) return;
        ranges.Sort((left, right) => left.StartIndex.CompareTo(right.StartIndex));
        var highlighter = new TextHighlighter
        {
            Background = new SolidColorBrush(((SolidColorBrush)WorkspaceMaterials.ThemeBrush(theme, "WorkspaceAccentBrush")).Color),
            Foreground = new SolidColorBrush(((SolidColorBrush)WorkspaceMaterials.ThemeBrush(theme, "WorkspaceOnAccentBrush")).Color)
        };
        int start = ranges[0].StartIndex, end = start + ranges[0].Length;
        foreach (var range in ranges.Skip(1))
        {
            if (range.StartIndex > end)
            {
                highlighter.Ranges.Add(new TextRange { StartIndex = start, Length = end - start });
                start = range.StartIndex;
            }
            end = Math.Max(end, range.StartIndex + range.Length);
        }
        highlighter.Ranges.Add(new TextRange { StartIndex = start, Length = end - start });
        target.TextHighlighters.Add(highlighter);
    }
}
