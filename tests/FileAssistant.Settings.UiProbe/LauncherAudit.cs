using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.App.Features.Preview;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using FileAssistant.Indexing;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.Engines.Pdf;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private const string BodyMarker = "Fjord Glacier 731";
    private const string DeepMarker = "定位验收关键字";

    private static string SeedLauncherAuditFiles()
    {
        string root = Directory.CreateDirectory(Path.Join(profile, "quick-search-audit")).FullName;
        Directory.CreateDirectory(Path.Join(root, "kiteaudit-collection"));
        File.WriteAllText(Path.Join(root, "kiteaudit-note.txt"), BodyMarker);
        string word = Path.Join(root, "kiteaudit-report.docx");
        using (var archive = ZipFile.Open(word, ZipArchiveMode.Create))
        {
            using var part = new StreamWriter(archive.CreateEntry("word/document.xml").Open(), new UTF8Encoding(false));
            part.Write("""
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                <w:body><w:p><w:r><w:t>Fjord Glacier 731 正文验收</w:t></w:r><w:r><w:t>独有词</w:t></w:r></w:p></w:body>
                </w:document>
                """);
        }
        WritePdf(Path.Join(root, "kiteaudit-invoice.pdf"));
        File.WriteAllText(Path.Join(root, "kiteaudit-deep.json"), "[\n" +
            string.Concat(Enumerable.Repeat("  \"A line before the first match.\",\n", 1800)) +
            $"  \"{DeepMarker} 第一次出现\",\n  \"{DeepMarker} 第二次出现\",\n" +
            string.Concat(Enumerable.Repeat("  \"A line after the first match.\",\n", 180)) + "  \"end\"\n]");
        for (int i = 0; i < 28; i++) File.WriteAllText(Path.Join(root, $"uiscroll-{i:D2}.txt"), "Fixture for list scrolling");
        File.WriteAllText(Path.Join(root, "kiteaudit-runner.cmd"),
            "@echo off\r\n> \"%~dp0shortcut-opened.txt\" echo Shortcut ran.\r\n", Encoding.ASCII);
        var pinned = Path.Join(root, "fkgeek.exe");
        File.WriteAllText(pinned, "");
        File.WriteAllText(Path.Join(root, "fkgeek64.exe"), "");
        File.WriteAllText(Path.Join(profile, "launcher-history.json"),
            JsonSerializer.Serialize(new[] { new LauncherUse(Path.Join(root, "kiteaudit-note.txt"), 1), new LauncherUse(pinned, Pinned: true) }));
        return root;
    }

    private static void WritePdf(string path)
    {
        string stream = $"BT /F1 12 Tf 20 80 Td ({BodyMarker}) Tj ET\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 240 120] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}endstream"
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>(objects.Length);
        foreach (string obj in objects)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{offsets.Count} 0 obj\n{obj}\nendobj\n");
        }
        int xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Root 1 0 R /Size {objects.Length + 1} >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
    }

    private async Task CheckLauncherAudit(SharedIndexEngine index, string fixtureRoot, WorkspacePage workspace)
    {
        LocalSearchFiles.PdfTextExtractor = PdfSearchTextExtractor.Extract;
        await index.SynchronizeAsync();
        await Preferences.UpdateAsync(s => s with { PrewarmIndex = false, CheckUpdatesAtStartup = false, LauncherDefault = LauncherFilter.Applications,
            Shortcuts = s.Shortcuts with { GlobalSearch = "Ctrl+Alt+F10" },
            Mode = AppearanceMode.Light, Palette = "sand" });
        typeof(MainApp).GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        var launcherField = typeof(MainApp).GetField("launcher", InstancePrivate)!;
        Window.AppWindow.Hide();
        SendWaveMessage(WindowHandle, 0x0312, (int)ShortcutAction.GlobalSearch + 101, 0);
        await Until(() => launcherField.GetValue(this) is LauncherWindow { AppWindow.IsVisible: true }, "Global search did not open the launcher.");
        var launcher = (LauncherWindow)launcherField.GetValue(this)!;
        var surface = (FrameworkElement)launcher.Content;
        var input = (TextBox)surface.FindName("Query");
        var results = (ListView)surface.FindName("Results");
        var status = (TextBlock)surface.FindName("Status");
        await Until(() => surface.XamlRoot is not null && ((ListView)surface.FindName("RecentList")).Items.Count == 1, "Launcher home did not load.");
        await Settle(surface);

        var pending = typeof(LauncherWindow).GetField("query", InstancePrivate)!;
        string[] Results() => results.Items.OfType<LauncherRow>().Select(row => row.Item.Path).ToArray();
        async Task Search(string text, params string[] names)
        {
            input.Text = text;
            var expected = names.Select(name => Path.Join(fixtureRoot, name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A content preview can already contain every hit before the final ranked page arrives.
            try { await Until(() => expected.SetEquals(Results()) && pending.GetValue(launcher) is null, $"Expected matches for {text}.", 8); }
            catch (TimeoutException ex)
            {
                throw new InvalidDataException($"{ex.Message} Got [{string.Join(", ", Results().Select(Path.GetFileName))}], status: {status.Text}", ex);
            }
        }

        await Search("fkgeek", "fkgeek.exe", "fkgeek64.exe");
        var refresh = typeof(LauncherWindow).GetMethod("Refresh", InstancePrivate)!;
        var initialSize = launcher.AppWindow.Size;
        int replacements = 0;
        long registration = results.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, (_, _) => replacements++);
        try
        {
            foreach (int indexToKeep in new[] { 0, 1, 0 })
            {
                results.SelectedIndex = indexToKeep;
                var selection = results.SelectedItem;
                refresh.Invoke(launcher, [true]);
                await Until(() => pending.GetValue(launcher) is null, "Partial index refresh did not finish.");
                Require(replacements == 0 && ReferenceEquals(selection, results.SelectedItem) && launcher.AppWindow.Size.Equals(initialSize),
                    "An unchanged ranked page flickered or lost selection on retry.");
            }
        }
        finally { results.UnregisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, registration); }
        Log("Pinned and indexed executable matches stayed bound over three retries.");

        string[] bodyHits = ["kiteaudit-report.docx", "kiteaudit-invoice.pdf", "kiteaudit-note.txt"];
        await Search(":c " + BodyMarker, bodyHits);
        Log("ASCII :c matched the TXT, Word and text PDF bodies.");
        await Search(":c 正文验收独有词", "kiteaudit-report.docx");
        var progress = (TextBlock)surface.FindName("ContentProgress");
        var pathLabel = (TextBlock)surface.FindName("PathLabel");
        var setProgress = typeof(LauncherWindow).GetMethod("SetContentProgress", InstancePrivate)!;
        setProgress.Invoke(launcher, ["正文 · 扫描 30,896 · 命中 503"]);
        await Settle(surface);
        var resultsBottom = results.TransformToVisual(surface).TransformPoint(new Windows.Foundation.Point(0, results.ActualHeight)).Y;
        var progressTop = progress.TransformToVisual(surface).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        Require(progress.Visibility == Visibility.Visible && pathLabel.Visibility == Visibility.Collapsed &&
            status.Text.Length == 0 && progressTop >= resultsBottom - 1,
            "Content search progress overlaps the result list.");
        setProgress.Invoke(launcher, [""]);
        Require(progress.Visibility == Visibility.Collapsed && pathLabel.Visibility == Visibility.Visible,
            "The result path did not return after content search progress cleared.");

        ContentDialog? PreviewDialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(surface.XamlRoot)
            .Select(popup => popup.Child).OfType<ContentDialog>().FirstOrDefault();

        async Task<(RichTextBlock Body, Run Text, ScrollViewer Scroller)> OpenPreview(string term)
        {
            var button = (Button)surface.FindName("FooterPreviewButton");
            await Until(() => launcher.AppWindow.IsVisible && button.IsEnabled, "The selected result did not enable the preview button.");
            Log($"Opening preview for {term} in {(results.SelectedItem as LauncherRow)?.Name}.");
            InvokeButton(button);
            await Until(() => PreviewDialog() is not null, "The floating preview did not open.");
            RichTextBlock? block = null;
            await Until(() => PreviewDialog() is { } modal &&
                (block = Elements(modal).OfType<RichTextBlock>().FirstOrDefault(b => b.TextHighlighters.Count > 0)) is not null,
                $"The floating result did not highlight {term} in the body.");
            var body = block!;
            var run = body.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().Single();
            var first = body.TextHighlighters[0].Ranges[0];
            Require(first.StartIndex == run.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase) &&
                run.Text.AsSpan(first.StartIndex, first.Length).Equals(term, StringComparison.OrdinalIgnoreCase), "The first highlight is at the wrong offset.");
            var scroll = Elements(PreviewDialog()!).OfType<ScrollViewer>().First(viewer => ReferenceEquals(viewer.Content, body));
            return (body, run, scroll);
        }

        async Task ClosePreview()
        {
            PreviewDialog()!.Hide();
            await Until(() => PreviewDialog() is null && typeof(LauncherWindow).GetField("previewing", InstancePrivate)!.GetValue(launcher) is false,
                "The preview did not close.");
        }

        var wordPreview = await OpenPreview("正文验收独有词");
        Require(wordPreview.Text.Text.Contains(BodyMarker, StringComparison.Ordinal), "DOCX text lost the surrounding passage.");
        await ClosePreview();

        await Search(":c " + BodyMarker, bodyHits);
        results.SelectedItem = results.Items.OfType<LauncherRow>().Single(row => row.Item.File.Extension == "pdf");
        await OpenPreview(BodyMarker);
        await ClosePreview();

        await Search(":c " + DeepMarker, "kiteaudit-deep.json");
        var sizeBeforePreview = launcher.AppWindow.Size;
        var deep = await OpenPreview(DeepMarker);
        await Settle(deep.Body);
        var firstRange = deep.Body.TextHighlighters[0].Ranges[0];
        var firstPointer = deep.Text.ContentStart.GetPositionAtOffset(firstRange.StartIndex, LogicalDirection.Forward);
        var y = firstPointer.GetCharacterRect(LogicalDirection.Forward).Y;
        Require(deep.Text.Text.StartsWith("…\n", StringComparison.Ordinal) && deep.Body.TextHighlighters[0].Ranges.Count == 2 && y >= deep.Scroller.VerticalOffset - 1 &&
            y < deep.Scroller.VerticalOffset + deep.Scroller.ViewportHeight, "The earliest of two matches is outside the viewport.");
        var shell = Elements(PreviewDialog()!).OfType<Grid>().First(grid => grid.Name == "QuickLookShell");
        Require(shell.ActualHeight < surface.ActualHeight && shell.CornerRadius.BottomLeft == 12, "The preview shell is clipped or has the wrong corner radius.");
        await Settle(shell);
        await SavePng(shell, "deep-match-light", minimumSampledColors: 15);
        await ClosePreview();
        await Until(() => launcher.AppWindow.Size.Equals(sizeBeforePreview), "The launcher did not restore its dimensions after preview.");

        await Preferences.UpdateAsync(s => s with { Mode = AppearanceMode.Dark, Palette = "charcoal" });
        await Until(() => surface.ActualTheme == ElementTheme.Dark, "Launcher dark theme did not apply.");
        input.Text = "";
        await Until(() => results.Items.Count == 0, "The previous query did not clear.");
        await Search("content：" + DeepMarker, "kiteaudit-deep.json");
        await OpenPreview(DeepMarker);
        shell = Elements(PreviewDialog()!).OfType<Grid>().First(grid => grid.Name == "QuickLookShell");
        await Settle(shell);
        await SavePng(shell, "deep-match-dark", minimumSampledColors: 15);
        await ClosePreview();

        await Search(":all uiscroll", Enumerable.Range(0, 28).Select(i => $"uiscroll-{i:D2}.txt").ToArray());
        results.SelectedIndex = 16;
        results.ScrollIntoView(results.Items[16], ScrollIntoViewAlignment.Leading);
        await Settle(surface);
        var listScroller = Elements(results).OfType<ScrollViewer>().First();
        var selectedRow = (ListViewItem)results.ContainerFromIndex(16);
        var indicator = Elements(selectedRow).OfType<Border>().Single(border => border.Name == "RowSelection");
        double selectionY = indicator.TransformToVisual(results).TransformPoint(default).Y;
        listScroller.ChangeView(null, Math.Max(0, listScroller.VerticalOffset - 75), null, disableAnimation: true);
        await Until(() => Math.Abs(indicator.TransformToVisual(results).TransformPoint(default).Y - selectionY) > 12,
            "The selected indicator did not move with the list during scrolling.");
        Require(indicator.Visibility == Visibility.Visible && selectedRow.IsSelected &&
            Elements(results).OfType<Border>().Count(border => border.Name == "RowSelection" && border.Visibility == Visibility.Visible) == 1,
            "The row selection visual is detached or duplicated.");
        await Search(":dir kiteaudit", "kiteaudit-collection");
        await Search(":doc kiteaudit", bodyHits);
        await Search(":app kiteaudit", "kiteaudit-runner.cmd");

        await Search(":doc kiteaudit-note", "kiteaudit-note.txt");
        input.Focus(FocusState.Programmatic);
        var rename = (TextBox)surface.FindName("RenameBox");
        Require(await TargetedKeyAsync(0x71, 0, () => rename.FocusState != FocusState.Unfocused), "F2 did not open inline rename.");
        rename.Text = "kiteaudit-renamed.txt";
        Require(await TargetedKeyAsync(0x0D, 0, () => File.Exists(Path.Join(fixtureRoot, "kiteaudit-renamed.txt"))), "F2 rename did not reach the filesystem.");
        await Search("：c　正文验收独有词", "kiteaudit-report.docx");
        await Search(":app kiteaudit-runner", "kiteaudit-runner.cmd");
        input.Focus(FocusState.Programmatic);
        Require(await TargetedKeyAsync(0x31, 0x11, () => File.Exists(Path.Join(fixtureRoot, "shortcut-opened.txt"))), "Ctrl+1 did not open the isolated command fixture.");
        await Until(() => launcherField.GetValue(this) is null, "Launcher was retained after opening a result.");

        Window.Activate();
        InvokeButton((ToggleButton)workspace.FindName("LeftSearchNav"));
        MainApp.Search.ShowDetails = true;
        MainApp.Search.ScopeIndex = (int)SearchScope.Everything;
        MainApp.Search.QueryText = "content:" + DeepMarker;
        await Until(() => MainApp.Search.CanUseResults && MainApp.Search.Results.Count == 1, "Workbench did not find the deep content match.");
        var searchPanel = (FrameworkElement)workspace.FindName("SearchPanel");
        ((ListView)searchPanel.FindName("ResultsList")).SelectedIndex = 0;
        var side = Elements(searchPanel).OfType<FilePreviewView>().First();
        var sideText = (RichTextBlock)side.FindName("TextPreview");
        await Until(() => sideText.TextHighlighters.Count > 0, "Workbench side preview did not highlight the first match.");
        await Settle(sideText);
        var sideRun = sideText.Blocks.OfType<Paragraph>().Single().Inlines.OfType<Run>().Single();
        var sideRange = sideText.TextHighlighters[0].Ranges[0];
        double sideMatchY = sideRun.ContentStart.GetPositionAtOffset(sideRange.StartIndex, LogicalDirection.Forward)
            .GetCharacterRect(LogicalDirection.Forward).Y;
        Require(sideMatchY >= 0 && sideMatchY < ((ScrollViewer)side.FindName("TextViewport")).ViewportHeight,
            "The workbench side preview start is outside the visible text viewport.");

        evidence.Add(new { matchingBodies = bodyHits, chineseAndFullWidthInput = true, quickFilters = new[] { "doc", "dir", "app" },
            realRename = true, ctrlDigitLaunch = true, contentProgressSeparateFromResults = true, docxTextPreview = true,
            pdfTextHighlight = true, firstDeepMatchVisible = true, selectionFollowsScroll = true, workbenchSideHighlight = true, firstMatchOffset = firstRange.StartIndex });
    }
}
