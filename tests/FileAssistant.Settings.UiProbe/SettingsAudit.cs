using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckSettingsAudit(FrameworkElement root, WorkspacePage workspace)
    {
        string[] pages = ["general", "appearance", "shortcuts", "wheel", "batch", "search", "engines", "ai", "storage", "about"];
        string[] engines = ["magick", "ffmpeg", "pdf", "bcu", "libreoffice"];
        foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark })
        {
            await Preferences.UpdateAsync(settings => settings with
            {
                Mode = mode,
                Language = InterfaceLanguage.SimplifiedChinese,
                CheckUpdatesAtStartup = false,
                PrewarmIndex = false
            });
            await Until(() => root.ActualTheme == (mode == AppearanceMode.Light ? ElementTheme.Light : ElementTheme.Dark),
                "Settings audit did not enter " + mode + ".");

            var dialogField = typeof(WorkspacePage).GetField("settingsDialog", InstancePrivate)!;
            Log($"{mode}: clicking the main Settings and Engine Management button.");
            var gear = (Button)workspace.FindName("TitleSettingsButton");
            gear.Focus(FocusState.Programmatic);
            bool gearPointer = await TargetedClickAsync(gear, Center(gear), false, () => SettingsDialog.IsOpen);
            if (!gearPointer) InvokeButton(gear);
            var dialog = await GetOpenedDialog();
            var nav = WithId<ToggleButton>(dialog, "Settings.Nav.engines");
            nav.Focus(FocusState.Programmatic);
            bool enginesPointer = await TargetedClickAsync(nav, Center(nav), false, () => nav.IsChecked == true);
            if (!enginesPointer) await Navigate(dialog, "engines");
            await CheckEngineRows(dialog, engines);
            await CloseDialog(dialog);

            Log($"{mode}: opening settings directly at Engines from the conversion command.");
            Conversion.OpenEngineManagementCommand.Execute(null);
            dialog = await GetOpenedDialog();
            Require(Part<TextBlock>(dialog, "PageTitle").Text == "引擎管理", "Direct Engine Management route selected the wrong category.");
            await CheckEngineRows(dialog, engines);

            foreach (var page in pages)
            {
                Log($"{mode}: selecting settings category {page}.");
                await Navigate(dialog, page);
                Require(SettingsDialog.IsOpen, "Settings closed while entering " + page + ".");
                if (page == "engines") await CheckEngineRows(dialog, engines);
            }

            await Navigate(dialog, "storage");
            var manage = Elements(dialog).OfType<Button>().Single(b => Equals(b.Content, "管理引擎"));
            Log($"{mode}: clicking Manage engines in Storage & Data.");
            manage.Focus(FocusState.Programmatic);
            bool storagePointer = await TargetedClickAsync(manage, Center(manage), false,
                () => Part<TextBlock>(dialog, "PageTitle").Text == "引擎管理");
            if (!storagePointer) InvokeButton(manage);
            await Until(() => Part<TextBlock>(dialog, "PageTitle").Text == "引擎管理", "Storage shortcut did not open Engine Management.");
            await CheckEngineRows(dialog, engines);

            var search = Part<TextBox>(dialog, "SettingsSearch");
            search.Text = "FFmpeg";
            await Settle(dialog);
            Require(Part<TextBlock>(dialog, "PageTitle").Text == "搜索结果" &&
                Elements(dialog).OfType<EnginesView>().Any(), "Settings search did not show the engine group.");
            await Navigate(dialog, "engines");

            await CloseDialog(dialog);
            evidence.Add(new { theme = mode.ToString(), gearEntry = true, directEngineEntry = true, categories = pages,
                storageEntry = true, engineSearch = true, checkedRows = engines, gearPointer, enginesPointer, storagePointer });

            async Task<SettingsDialog> GetOpenedDialog()
            {
                await Until(() => SettingsDialog.IsOpen, "Settings did not open.");
                var current = (SettingsDialog)dialogField.GetValue(workspace)!;
                await Settle(current);
                return current;
            }

            async Task CloseDialog(SettingsDialog current)
            {
                current.Hide();
                await Until(() => dialogField.GetValue(workspace) is null, "Settings did not close.");
            }
        }
    }

    private static Windows.Foundation.Point Center(FrameworkElement element) => new(element.ActualWidth / 2, element.ActualHeight / 2);

    private static async Task CheckEngineRows(SettingsDialog dialog, string[] engines)
    {
        var recheck = Elements(dialog).OfType<Button>().Single(b => Equals(b.Content, "重新检查"));
        await Until(() => recheck.IsEnabled, "Initial engine check did not complete.");
        foreach (var id in engines)
        {
            var row = WithId<Expander>(dialog, "Settings.Engine." + id);
            row.IsExpanded = true;
            await Settle(dialog);
            Require(row.IsExpanded && row.Content is FrameworkElement { ActualHeight: > 0 }, "Engine details did not open: " + id);
            row.IsExpanded = false;
        }
        InvokeButton(recheck);
        await Until(() => recheck.IsEnabled, "Manual engine check did not complete.");
    }
}
