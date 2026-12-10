using FileAssistant.Core.Features.Preview;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;

namespace FileAssistant.App.Features.Preview;

/// <summary>
/// Renders syntax-highlighted code and Markdown directly into a native WinUI RichTextBlock with zero WebView2 overhead.
/// </summary>
internal static class CodeSyntaxHighlighter
{
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly FontFamily ProseFont = new("Segoe UI Variable Text, Microsoft YaHei UI");

    private readonly record struct PaletteColors(
        Color Plain,
        Color Keyword,
        Color String,
        Color Comment,
        Color Number,
        Color TypeOrKey,
        Color Heading,
        Color InlineCode,
        Color Quote,
        Color ListMarker);

    private sealed record Palette(
        SolidColorBrush Plain,
        SolidColorBrush Keyword,
        SolidColorBrush String,
        SolidColorBrush Comment,
        SolidColorBrush Number,
        SolidColorBrush TypeOrKey,
        SolidColorBrush Heading,
        SolidColorBrush InlineCode,
        SolidColorBrush Quote,
        SolidColorBrush ListMarker)
    {
        public static Palette From(PaletteColors c) => new(
            new SolidColorBrush(c.Plain),
            new SolidColorBrush(c.Keyword),
            new SolidColorBrush(c.String),
            new SolidColorBrush(c.Comment),
            new SolidColorBrush(c.Number),
            new SolidColorBrush(c.TypeOrKey),
            new SolidColorBrush(c.Heading),
            new SolidColorBrush(c.InlineCode),
            new SolidColorBrush(c.Quote),
            new SolidColorBrush(c.ListMarker));
    }

    private static readonly PaletteColors LightColors = new(
        Plain: Rgb(30, 41, 59),
        Keyword: Rgb(29, 78, 216),
        String: Rgb(180, 83, 9),
        Comment: Rgb(107, 114, 128),
        Number: Rgb(15, 118, 110),
        TypeOrKey: Rgb(109, 40, 217),
        Heading: Rgb(17, 24, 39),
        InlineCode: Rgb(190, 24, 93),
        Quote: Rgb(75, 85, 99),
        ListMarker: Rgb(15, 118, 110));

    private static readonly PaletteColors DarkColors = new(
        Plain: Rgb(226, 232, 240),
        Keyword: Rgb(125, 211, 252),
        String: Rgb(253, 186, 116),
        Comment: Rgb(148, 163, 184),
        Number: Rgb(110, 231, 183),
        TypeOrKey: Rgb(196, 181, 253),
        Heading: Rgb(248, 250, 252),
        InlineCode: Rgb(249, 168, 212),
        Quote: Rgb(203, 213, 225),
        ListMarker: Rgb(110, 231, 183));

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);

    [ThreadStatic] private static Palette? cachedLightPalette;
    [ThreadStatic] private static Palette? cachedDarkPalette;
    private const int MaxHighlightChars = 48_000;
    private const int MaxHighlightLines = 600;
    private const int MaxSingleLineChars = 2_000;

    private static Palette GetPalette(bool isLight) => isLight
        ? (cachedLightPalette ??= Palette.From(LightColors))
        : (cachedDarkPalette ??= Palette.From(DarkColors));

    private static bool IsTooHeavyForSyntaxHighlight(string text)
    {
        if (text.Length > MaxHighlightChars) return true;
        int lines = 1, lineLen = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (++lines > MaxHighlightLines) return true;
                lineLen = 0;
            }
            else if (++lineLen > MaxSingleLineChars)
            {
                return true;
            }
        }
        return false;
    }

    public static void Populate(RichTextBlock target, string? text, string? filePath, ElementTheme theme, double baseFontSize = 12.5)
    {
        target.Blocks.Clear();
        if (string.IsNullOrEmpty(text)) return;

        var isLight = theme == ElementTheme.Light;
        var palette = GetPalette(isLight);
        var isMarkdown = SyntaxTokenizer.IsMarkdown(filePath);

        target.FontFamily = isMarkdown ? ProseFont : MonoFont;
        target.FontSize = baseFontSize;
        target.LineHeight = isMarkdown ? baseFontSize * 1.6 : baseFontSize * 1.52;

        if (!SyntaxTokenizer.SupportsHighlight(filePath) || IsTooHeavyForSyntaxHighlight(text))
        {
            var plain = new Paragraph();
            plain.Inlines.Add(new Run { Text = text, Foreground = palette.Plain });
            target.Blocks.Add(plain);
            return;
        }

        var lines = SyntaxTokenizer.Tokenize(text, filePath);
        if (isMarkdown)
        {
            foreach (var line in lines)
            {
                var p = new Paragraph
                {
                    Margin = line.HeadingLevel > 0
                        ? new Thickness(0, line.HeadingLevel == 1 ? 8 : 6, 0, 4)
                        : line.IsCodeFence ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 0, 2)
                };
                if (line.IsCodeFence) p.FontFamily = MonoFont;
                AppendSpans(p, line, palette, baseFontSize, isMarkdown: true);
                target.Blocks.Add(p);
            }
            return;
        }

        var codeParagraph = new Paragraph();
        for (var i = 0; i < lines.Count; i++)
        {
            AppendSpans(codeParagraph, lines[i], palette, baseFontSize, isMarkdown: false);
            if (i + 1 < lines.Count) codeParagraph.Inlines.Add(new LineBreak());
        }
        target.Blocks.Add(codeParagraph);
    }

    private static void AppendSpans(Paragraph paragraph, SyntaxLine line, Palette palette, double baseFontSize, bool isMarkdown)
    {
        foreach (var span in line.Spans)
        {
            if (span.Text.Length == 0) continue;
            var run = new Run { Text = span.Text };
            switch (span.Kind)
            {
                case SyntaxTokenKind.Keyword:
                    run.Foreground = palette.Keyword;
                    run.FontWeight = FontWeights.SemiBold;
                    break;
                case SyntaxTokenKind.String:
                    run.Foreground = palette.String;
                    break;
                case SyntaxTokenKind.Comment:
                    run.Foreground = palette.Comment;
                    run.FontStyle = FontStyle.Italic;
                    break;
                case SyntaxTokenKind.Number:
                    run.Foreground = palette.Number;
                    break;
                case SyntaxTokenKind.TypeOrKey:
                    run.Foreground = palette.TypeOrKey;
                    break;
                case SyntaxTokenKind.Heading:
                    run.Foreground = palette.Heading;
                    run.FontWeight = FontWeights.Bold;
                    run.FontSize = line.HeadingLevel switch
                    {
                        1 => baseFontSize + 5.5,
                        2 => baseFontSize + 3.0,
                        _ => baseFontSize + 1.5
                    };
                    break;
                case SyntaxTokenKind.Bold:
                    run.Foreground = palette.Heading;
                    run.FontWeight = FontWeights.SemiBold;
                    break;
                case SyntaxTokenKind.InlineCode:
                    run.Foreground = palette.InlineCode;
                    if (isMarkdown) run.FontFamily = MonoFont;
                    break;
                case SyntaxTokenKind.Quote:
                    run.Foreground = palette.Quote;
                    run.FontStyle = FontStyle.Italic;
                    break;
                case SyntaxTokenKind.ListMarker:
                    run.Foreground = palette.ListMarker;
                    run.FontWeight = FontWeights.SemiBold;
                    break;
                default:
                    run.Foreground = palette.Plain;
                    break;
            }
            paragraph.Inlines.Add(run);
        }
    }
}
