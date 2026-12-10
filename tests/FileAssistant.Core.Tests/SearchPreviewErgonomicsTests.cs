using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Preview;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class SearchPreviewErgonomicsTests
{
    [Theory]
    [InlineData(":c 正文关键词")]
    [InlineData("：C　正文关键词  ")]
    public void ContentPrefixSearchesBodiesAcrossFileTypes(string query)
    {
        var parsed = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.Images, query);
        var request = LauncherCatalog.Request(LauncherFilter.Images, query) with { ContentLimitMB = 50 };
        Assert.Equal(LauncherCatalog.ContentPrefix, parsed.PrefixTag);
        Assert.Equal(SearchKind.All, request.Kind);
        Assert.Equal("content:\"正文关键词\"", request.Text);
        Assert.True(SearchRules.Compile(request, contentMatcher: (_, term) => term == "正文关键词")
            .Matches(new SearchFile("report.docx", false, 1, null)));
    }

    [Fact]
    public void ParsePrefixedQuery_MapsQuickScopesAndStripsToken()
    {
        var img = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.All, ":img 封面");
        Assert.Equal(LauncherFilter.Images, img.Filter);
        Assert.Equal("封面", img.Text);
        Assert.Equal(":img", img.PrefixTag);

        var doc = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.All, ":doc 季度报告");
        Assert.Equal(LauncherFilter.Documents, doc.Filter);
        Assert.Equal("季度报告", doc.Text);
        Assert.Equal(":doc", doc.PrefixTag);

        var vid = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.All, ":vid");
        Assert.Equal(LauncherFilter.Media, vid.Filter);
        Assert.Equal(string.Empty, vid.Text);
        Assert.Equal(":vid", vid.PrefixTag);

        var dir = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.All, ":dir FileAssistant");
        Assert.Equal(LauncherFilter.Folders, dir.Filter);
        Assert.Equal("FileAssistant", dir.Text);
        Assert.Equal(":dir", dir.PrefixTag);

        var zip = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.All, ":zip release");
        Assert.Equal(LauncherFilter.Archives, zip.Filter);
        Assert.Equal("release", zip.Text);
        Assert.Equal(":zip", zip.PrefixTag);

        var app = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.Documents, ":app code");
        Assert.Equal(LauncherFilter.Applications, app.Filter);
        Assert.Equal("code", app.Text);
        Assert.Equal(":app", app.PrefixTag);

        var all = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.Images, ":all notes");
        Assert.Equal(LauncherFilter.All, all.Filter);
        Assert.Equal("notes", all.Text);
        Assert.Equal(":all", all.PrefixTag);
    }

    [Fact]
    public void ParsePrefixedQuery_SupportsBigAndTodayModifiersAndIgnoresUnknown()
    {
        var big = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.Applications, ":big backup");
        Assert.Equal(":big", big.PrefixTag);
        Assert.Equal(LauncherFilter.All, big.Filter);
        Assert.Equal("size:>100mb backup", big.Text);

        var today = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.Documents, ":today 合同");
        Assert.Equal(":today", today.PrefixTag);
        Assert.Equal(LauncherFilter.Documents, today.Filter);
        Assert.Equal("date:today 合同", today.Text);

        var unknown = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.Documents, ":foo bar");
        Assert.Null(unknown.PrefixTag);
        Assert.Equal(LauncherFilter.Documents, unknown.Filter);
        Assert.Equal(":foo bar", unknown.Text);

        var req = LauncherCatalog.Request(LauncherFilter.All, ":big installer");
        Assert.Equal("size:>100mb installer", req.Text);
        Assert.Equal(SearchKind.All, req.Kind);
    }

    [Fact]
    public void AppSettings_DefaultShortcutsUnchangedAndDoubleCtrlDisabledByDefault()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.DoubleCtrlLauncher);
        Assert.Equal("Ctrl+Shift+F", defaults.Shortcuts.ToggleWindow);
        Assert.Equal("Alt+Space", defaults.Shortcuts.GlobalSearch);
        Assert.Equal("Space", defaults.Shortcuts.QuickLook);
        Assert.Equal("Alt+C", defaults.Shortcuts.Compare);
        Assert.Equal("Ctrl+F", defaults.Shortcuts.Filter);
        Assert.Equal("F5", defaults.Shortcuts.Refresh);
        Assert.Equal("Ctrl+,", defaults.Shortcuts.Settings);
    }

    [Fact]
    public void SyntaxTokenizer_HighlightsCodeJsonAndMarkdown()
    {
        Assert.True(SyntaxTokenizer.SupportsHighlight("demo.cs"));
        Assert.True(SyntaxTokenizer.SupportsHighlight("README.md"));
        Assert.True(SyntaxTokenizer.SupportsHighlight("config.json"));
        Assert.False(SyntaxTokenizer.SupportsHighlight("notes.txt"));

        var csLines = SyntaxTokenizer.Tokenize("public sealed class Demo // note\n{\n    var count = 42;\n    var msg = \"ok\";\n}", "Demo.cs");
        Assert.Equal(5, csLines.Count);
        Assert.Contains(csLines[0].Spans, s => s.Kind == SyntaxTokenKind.Keyword && s.Text == "public");
        Assert.Contains(csLines[0].Spans, s => s.Kind == SyntaxTokenKind.TypeOrKey && s.Text == "Demo");
        Assert.Contains(csLines[0].Spans, s => s.Kind == SyntaxTokenKind.Comment && s.Text.Contains("note"));
        Assert.Contains(csLines[2].Spans, s => s.Kind == SyntaxTokenKind.Number && s.Text == "42");
        Assert.Contains(csLines[3].Spans, s => s.Kind == SyntaxTokenKind.String && s.Text == "\"ok\"");

        var jsonLines = SyntaxTokenizer.Tokenize("{\"enabled\": true, \"port\": 8080}", "settings.json");
        Assert.Contains(jsonLines[0].Spans, s => s.Kind == SyntaxTokenKind.TypeOrKey && s.Text == "\"enabled\"");
        Assert.Contains(jsonLines[0].Spans, s => s.Kind == SyntaxTokenKind.Keyword && s.Text == "true");
        Assert.Contains(jsonLines[0].Spans, s => s.Kind == SyntaxTokenKind.Number && s.Text == "8080");

        var md = "# FileKite\n- **Bold** and `inline`\n> quote\n```csharp\nreturn 1;\n```";
        var mdLines = SyntaxTokenizer.Tokenize(md, "README.md");
        Assert.Equal(1, mdLines[0].HeadingLevel);
        Assert.Equal(SyntaxTokenKind.Heading, mdLines[0].Spans[0].Kind);
        Assert.Contains(mdLines[1].Spans, s => s.Kind == SyntaxTokenKind.ListMarker);
        Assert.Contains(mdLines[1].Spans, s => s.Kind == SyntaxTokenKind.Bold && s.Text == "Bold");
        Assert.Contains(mdLines[1].Spans, s => s.Kind == SyntaxTokenKind.InlineCode && s.Text == "inline");
        Assert.Contains(mdLines[2].Spans, s => s.Kind == SyntaxTokenKind.Quote);
        Assert.True(mdLines[4].IsCodeFence);
        Assert.Contains(mdLines[4].Spans, s => s.Kind == SyntaxTokenKind.Keyword && s.Text == "return");
    }
}
