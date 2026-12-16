using System.Diagnostics;
using System.Text.Json;
using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Settings;
using FileAssistant.Indexing.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckCleanupNavigation(WorkspacePage workspace)
    {
        var open = (ToggleButton)workspace.FindName("LeftCleanupNav");
        var home = (ToggleButton)workspace.FindName("LeftWorkspaceNav");
        var host = (ContentPresenter)workspace.FindName("CleanupHost");
        var timer = Stopwatch.StartNew();
        InvokeButton(open);
        await Until(() => host.Content is CleanupView { IsLoaded: true }, "Cleanup page did not load.");
        double firstOpenMs = timer.Elapsed.TotalMilliseconds;
        await Until(() => Cleanup.HasLoaded && !Cleanup.IsBusy, "Installed software scan did not finish.", 25);
        int installedApps = Cleanup.Software.Length;

        var view = (CleanupView)host.Content;
        InvokeButton((ToggleButton)view.FindName("FilesTab"));
        var ownership = (ToggleSwitch)view.FindName("TakeOwnershipSwitch");
        var elevation = (ToggleSwitch)view.FindName("AdministratorSwitch");
        Require(ownership.IsOn == Cleanup.TakeOwnership && elevation.IsOn == Cleanup.Elevated, "Permission switches did not reflect the model.");
        ownership.IsOn = !ownership.IsOn;
        Require(ownership.IsOn == Cleanup.TakeOwnership, "Ownership switch did not update the model.");
        ownership.IsOn = !ownership.IsOn;

        var fixture = Directory.CreateDirectory(profile + "-samples").FullName;
        var folder = Directory.CreateDirectory(Path.Join(fixture, "nested-folder")).FullName;
        var nested = Path.Join(folder, "nested.txt");
        var standalone = Path.Join(fixture, "standalone.txt");
        File.WriteAllText(nested, "child");
        File.WriteAllText(standalone, "standalone");
        Cleanup.AddPaths([folder, nested, standalone]);
        await Cleanup.PlanAsync();
        Require(Cleanup.Plan?.Roots.Count == 2,
            $"Expected two cleanup roots, got {Cleanup.Plan?.Roots.Count}: {string.Join(" / ", Cleanup.Plan?.Issues.Select(i => i.Message) ?? [Cleanup.Message])}");
        var rows = ((ListView)view.FindName("FilesList")).Items.OfType<CleanupFileRow>().ToArray();
        Require(rows.Any(row => row.Path == nested && row.Detail is "已包含在上级目标中" or "Included in parent target"), "Nested target lost its plan detail.");
        Require(File.Exists(nested) && File.Exists(standalone), "Preview changed the files.");

        InvokeButton((ToggleButton)view.FindName("SoftwareTab"));
        string[] otherPages = ["LeftSearchNav", "LeftSpaceNav", "LeftDuplicateNav", "LeftCopyNav", "LeftConversionNav", "LeftNamingNav", "LeftOutputsNav"];
        foreach (string name in otherPages)
        {
            var tab = (ToggleButton)workspace.FindName(name);
            InvokeButton(tab);
            Require(tab.IsChecked == true && host.Visibility == Visibility.Collapsed, $"Could not navigate to {name}.");
            await Task.Delay(70);
            InvokeButton(open);
            Require(ReferenceEquals(view, host.Content) && host.Visibility == Visibility.Visible, $"Cleanup failed to reopen from {name}.");
        }
        InvokeButton(home);
        Require(host.Visibility == Visibility.Collapsed, "Cleanup did not close when leaving the page.");
        evidence.Add(new { firstOpenMs, installedApps, permissionToggle = true, nestedPlanDetail = true, otherPages, cleanupReopens = otherPages.Length });
    }

    private static string SeedLauncherSpaceFiles()
    {
        string root = Directory.CreateDirectory(Path.Join(profile, "launcher-fixture")).FullName;
        string alpha = Path.Join(root, "kiteprobe alpha.txt");
        string beta = Path.Join(root, "kiteprobe beta.txt");
        File.WriteAllText(alpha, "first preview");
        File.WriteAllText(beta, "second preview");
        File.WriteAllText(Path.Join(profile, "launcher-history.json"),
            JsonSerializer.Serialize(new[] { new LauncherUse(alpha, 1), new LauncherUse(beta, 1) }));
        return root;
    }

    private async Task CheckLauncherSpace(SharedIndexEngine index)
    {
        await index.SynchronizeAsync();
        var indexed = await index.SearchAsync(LauncherCatalog.Request(LauncherFilter.Applications, ":doc kiteprobe"), [], null, CancellationToken.None);
        Log($"Launcher fixture index: {string.Join(", ", indexed.Items.Select(item => item.Name))}");
        await Preferences.UpdateAsync(s => s with { PrewarmIndex = false, CheckUpdatesAtStartup = false,
            Shortcuts = s.Shortcuts with { GlobalSearch = "Ctrl+Alt+F10" } });
        typeof(MainApp).GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        Window.AppWindow.Hide();
        var launcherField = typeof(MainApp).GetField("launcher", InstancePrivate)!;
        SendWaveMessage(WindowHandle, 0x0312, (int)ShortcutAction.GlobalSearch + 101, 0);
        await Until(() => launcherField.GetValue(this) is LauncherWindow { AppWindow.IsVisible: true }, "Global search did not open the launcher.");
        var launcher = (LauncherWindow)launcherField.GetValue(this)!;
        var surface = (FrameworkElement)launcher.Content;
        var query = (TextBox)surface.FindName("Query");
        var results = (ListView)surface.FindName("Results");
        var status = (TextBlock)surface.FindName("Status");
        var recent = (ListView)surface.FindName("RecentList");
        ContentDialog? Preview() => VisualTreeHelper.GetOpenPopupsForXamlRoot(surface.XamlRoot)
            .Select(popup => popup.Child).OfType<ContentDialog>().FirstOrDefault();

        await Until(() => surface.XamlRoot is not null && recent.Items.Count == 2, "Launcher home did not finish loading.");
        await Settle(surface);
        query.Text = ":doc kiteprobe";
        await Task.Delay(280);
        Log($"Launcher text: {query.Text}; shown: {launcher.AppWindow.IsVisible}; results: {results.Items.Count}; selection: {results.SelectedIndex}; status: {status.Text}");
        await Until(() => results.Items.Count > 0 || status.Text.Length > 0, "Search produced neither results nor status.");
        await Until(() => results.Items.Count == 2 && results.SelectedIndex == 0, "Expected two results with the first highlighted.");
        query.Focus(FocusState.Programmatic);
        query.SelectionStart = query.Text.Length;
        Require(await TargetedKeyAsync(0x20, 0, () => query.Text.EndsWith(' ') || Preview() is not null)
            && query.Text.EndsWith(' ') && Preview() is null, "An automatic result intercepted a typed space.");
        query.Text += "alpha";
        await Until(() => results.Items.Count == 1 && ((LauncherRow)results.Items[0]).Item.Path.EndsWith("alpha.txt"), "The query containing a space did not find the file.");
        query.Text = ":doc kiteprobe";
        await Until(() => results.Items.Count == 2 && results.SelectedIndex == 0, "Search did not reset.");
        Require(await TargetedKeyAsync(0x28, 0, () => results.SelectedIndex == 1), "Down did not explicitly select the second result.");
        Require(await TargetedKeyAsync(0x20, 0, () => Preview() is not null), "Space did not preview the keyboard-selected result.");
        var dialog = Preview()!;
        string expected = Path.GetFileName(((LauncherRow)results.SelectedItem).Item.Path);
        await Until(() => Elements(dialog).OfType<TextBlock>().Any(t => t.Text == expected), "Preview opened a different result.");
        dialog.Hide();
        await Until(() => Preview() is null, "Preview did not close.");

        query.Text = ":doc kiteprobe ";
        await Until(() => results.SelectedIndex == 0 && results.ContainerFromIndex(1) is ListViewItem, "The results did not render again.");
        await Settle(surface);
        launcher.Activate();
        query.Focus(FocusState.Programmatic);
        var launcherHandle = WinRT.Interop.WindowNative.GetWindowHandle(launcher);
        results.SelectedIndex = 1;
        Require(results.SelectedItem is LauncherRow, "List selection did not choose a result.");
        Require(await TargetedKeyAsync(0x20, 0, () => Preview() is not null), "Space did not preview the explicitly selected result.");
        Preview()!.Hide();
        await Until(() => Preview() is null, "The selected result preview did not close.");
        query.Text = ":doc kiteprobe";
        query.Focus(FocusState.Programmatic);
        await Until(() => results.SelectedIndex == 0, "Search did not settle after returning to the input.");
        query.SelectionStart = query.Text.Length;
        Require(await TargetedKeyAsync(0x20, 0, () => query.Text.EndsWith(' ') || Preview() is not null)
            && query.Text.EndsWith(' ') && Preview() is null, "Returning to the search box did not restore space for typing.");

        SendWaveMessage(launcherHandle, 0x0010, 0, 0);
        await Until(() => launcherField.GetValue(this) is null, "Closed launcher retained its window.");
        evidence.Add(new { automaticHighlightAllowsSpace = true, whitespaceQueryReturnsMatch = true, keyboardPreview = expected, listSelectionPreview = true, refocusAllowsSpace = true, retired = true });
    }

    private static async Task MeasureForegroundNavigation(WorkspacePage workspace)
    {
        var search = (ToggleButton)workspace.FindName("LeftSearchNav");
        var staging = (ToggleButton)workspace.FindName("LeftWorkspaceNav");
        InvokeButton(search);
        InvokeButton(staging);
        await Task.Delay(2400);

        int before = GC.CollectionCount(2);
        using var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        for (int i = 0; i < 3; i++)
        {
            InvokeButton(search);
            await Task.Delay(150);
            InvokeButton(staging);
            await Task.Delay(2400);
        }
        process.Refresh();
        evidence.Add(new { switches = 6, maximumGenerationCollections = GC.CollectionCount(2) - before,
            cpuMs = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds, privateBytes = process.PrivateMemorySize64 });
    }
}
