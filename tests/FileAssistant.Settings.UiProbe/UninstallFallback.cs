using FileAssistant.App.Controls;
using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckUninstallFallback(WorkspacePage workspace)
    {
        var executable = Environment.GetEnvironmentVariable("FILEKITE_UNINSTALL_TEST_FIXTURE");
        Require(executable is not null && Path.GetFileName(executable) == "FileAssistant.Cleanup.Integration.exe" && File.Exists(executable),
            "The private uninstall fixture executable is required.");
        string id = Guid.NewGuid().ToString("N");
        var name = "FileAssistant Cleanup Fixture " + id;
        string registryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileAssistant-CleanupFixture-" + id;
        string fixture = Path.Combine(Path.GetTempPath(), "FileAssistant-CleanupIntegration", id);
        string install = Directory.CreateDirectory(Path.Combine(fixture, "installed")).FullName;
        string residue = Path.Combine(install, "residue.txt");
        string directProgram = Path.Combine(install, "program.exe");
        string directUninstaller = Path.Combine(install, "uninst.exe");
        string failed = Path.Combine(fixture, "wizard.flag");
        string succeeded = Path.Combine(fixture, "uninstalled.flag");
        var publisher = "Private Studio " + id;
        var settingsKey = @"Software\" + publisher + "\\" + name;
        File.WriteAllText(residue, "private uninstall UI fixture");

        try
        {
            Register();
            typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["cleanup"]);
            var host = (ContentPresenter)workspace.FindName("CleanupHost");
            await Until(() => host.Content is CleanupView, "Cleanup did not open.");
            var cleanup = (CleanupView)host.Content;
            var model = (CleanupViewModel)typeof(CleanupView).GetProperty("Model", InstancePrivate)!.GetValue(cleanup)!;
            var list = (ListView)cleanup.FindName("SoftwareList");
            await Until(() => list.Items.OfType<SoftwareRow>().Any(row => row.Item.Name == name),
                "The isolated installed software row was not found.", 35);
            ((FilterSearchBox)cleanup.FindName("Search")).Text = name;
            await Until(() => list.Items.Count == 1 && list.Items[0] is SoftwareRow row && row.Item.Name == name,
                "The UI did not filter to the isolated software row.");
            var quiet = (Button)cleanup.FindName("QuietVendorUninstall");
            var wizard = (Button)cleanup.FindName("OpenUninstallWizard");
            var refresh = (Button)cleanup.FindName("RefreshUninstallResult");
            var details = (Button)cleanup.FindName("UninstallResultDetails");
            var scan = (Button)cleanup.FindName("ScanUninstallResidue");
            var activate = typeof(CleanupView).GetMethod("ActivateSoftwareRowAsync", InstancePrivate)!;
            foreach (var (palette, mode, theme) in new[] { ("sand", AppearanceMode.Light, ElementTheme.Light), ("charcoal", AppearanceMode.Dark, ElementTheme.Dark) })
            {
                await Preferences.UpdateAsync(s => s with { Mode = mode, Palette = palette });
                await Until(() => cleanup.ActualTheme == theme, "Cleanup didn't change theme.");
                list.SelectedItem = list.Items.OfType<SoftwareRow>().Single(row => row.Item.Name == name);
                await Until(() => quiet.Visibility == Visibility.Visible && model.SelectedSoftware?.Name == name, "Fixture selection did not become actionable.");
                await Until(() => list.ContainerFromItem(list.SelectedItem) is ListViewItem, "The isolated software row was not realized.");
                var row = (ListViewItem)list.ContainerFromItem(list.SelectedItem);
                row.Focus(FocusState.Programmatic);
                bool HasDialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(cleanup.XamlRoot).Any(p => p.Child is ContentDialog);
                bool doubleClickOpened = await TargetedClickAsync(row, new(row.ActualWidth / 2, row.ActualHeight / 2), true, HasDialog);
                Log($"{palette}: native double-click opened confirmation = {doubleClickOpened}");
                Task activation = doubleClickOpened ? Task.CompletedTask : (Task)activate.Invoke(cleanup, [row.Content])!;
                var confirm = await WaitDialog(cleanup);
                Require(confirm.Content is not UninstallConfirmation, "Double-click offered a vendor command.");
                bool backdropDismissed = await TargetedClickAsync(cleanup, new(16, 80), false, () => !HasDialog());
                Log($"{palette}: targeted backdrop click dismissed confirmation = {backdropDismissed}");
                if (!backdropDismissed)
                    Require(await TargetedKeyAsync(0x1B, 0, () => !HasDialog()), "Escape did not dismiss the uninstall confirmation.");
                var promptActive = typeof(CleanupView).GetField("confirmingUninstall", InstancePrivate)!;
                await Until(() => promptActive.GetValue(cleanup) is false, "The confirmation had not finished dismissing.");
                Require(!File.Exists(failed), "Escape ran the uninstall command.");
                await activation;
                ((Expander)cleanup.FindName("VendorActionsCard")).IsExpanded = true;
                InvokeButton(quiet);
                await Accept("确认卸载");
                await Until(() => File.Exists(failed) && !model.IsBusy && model.Results.Any(result => result.Status == CleanupStatus.Failed) &&
                    wizard.Visibility == Visibility.Visible && wizard.IsEnabled, "A failed quiet command did not leave a usable wizard.", 35);
                Require(!model.CanScanResidue, "Residue check became active before registration removal.");
                var outcome = model.Results;
                InvokeButton(refresh);
                await Until(() => !model.IsBusy && model.SelectedIsInstalled && wizard.Visibility == Visibility.Visible, "Result refresh did not return to the registered state.");
                Require(ReferenceEquals(outcome, model.Results), "Refresh lost the uninstall details.");
                await VerifyResult(palette, "registered", wizard, "打开官方卸载向导");

                InvokeButton(details);
                var detailDialog = await WaitDialog(cleanup);
                await Settle(detailDialog);
                var detailName = AutomationProperties.GetName(detailDialog);
                var detailText = Elements(detailDialog).OfType<TextBlock>().Select(t => t.Text).ToArray();
                var detailList = Elements(detailDialog).OfType<ListView>().FirstOrDefault();
                Require(detailName == "处理详情" && detailText.Any(text => text.Contains(outcome[0].Message, StringComparison.Ordinal)),
                    $"Uninstall details did not show '{outcome[0].Message}'. Name: '{detailName}', text: [{string.Join(" | ", detailText)}], rows: {detailList?.Items.Count}, first container: {detailList?.ContainerFromIndex(0)?.GetType().Name}.");
                detailDialog.Hide();
                await Task.Delay(250);
                InvokeButton(wizard);
                await Accept("打开官方卸载向导");
                await Until(() => File.Exists(succeeded) && !model.IsBusy && model.CanScanResidue && scan.IsLoaded && scan.Visibility == Visibility.Visible,
                    "Wizard did not remove the fixture registration.", 35);
                using (var key = Registry.CurrentUser.OpenSubKey(registryPath))
                    Require(key is null && File.Exists(residue), "Unexpected registry or residue state.");
                await VerifyResult(palette, "removed", scan, "扫描软件残留");
                InvokeButton(scan);
                await Until(() => !model.IsBusy && model.ShowResidues && model.Residues.Length > 0, "Residue review did not load.", 35);
                Require(File.Exists(residue), "Review removed the unselected fixture residue.");
                evidence.Add(new { palette, doubleClickOpened, backdropDismissed, escapeDismissed = !backdropDismissed, registerRefresh = true, detailsRetained = true,
                    quietFailureShown = true, officialWizardSucceeded = true, registrationRemoved = true, candidates = model.Residues.Length });
                if (mode == AppearanceMode.Dark) continue;
                File.Delete(failed);
                File.Delete(succeeded);
                Register();
                model.BackToSoftware();
                await model.LoadSoftwareAsync();
            }

            Register(quiet: false);
            model.BackToSoftware();
            await model.LoadSoftwareAsync();
            var interactiveRow = list.Items.OfType<SoftwareRow>().Single(row => row.Item.Name == name);
            Require(!interactiveRow.Item.CanUninstallQuietly && interactiveRow.Item.CanOpenUninstallWizard,
                "The wizard-only fixture unexpectedly offers background uninstall.");
            Task interactiveActivation = (Task)activate.Invoke(cleanup, [interactiveRow])!;
            var interactiveDialog = await WaitDialog(cleanup);
            Require(interactiveDialog.Content is not UninstallConfirmation,
                "Wizard-only activation launched a vendor flow.");
            interactiveDialog.Hide();
            await interactiveActivation;
            using (var key = Registry.CurrentUser.OpenSubKey(registryPath))
                Require(key is not null, "Cancelling the wizard-only confirmation removed the fixture.");
            evidence.Add(new { wizardOnlyRowActivation = true, cancelledWithoutUninstall = true });

            File.WriteAllText(directProgram, "private UI fixture");
            File.WriteAllText(directUninstaller, "unusable vendor executable");
            using (var settings = Registry.CurrentUser.CreateSubKey(settingsKey))
                settings.SetValue("InstallDir", install);
            using (var sibling = Registry.CurrentUser.CreateSubKey(@"Software\" + publisher + @"\OtherProgram"))
                sibling.SetValue("Keep", "yes");
            using (var key = Registry.CurrentUser.OpenSubKey(registryPath, writable: true)!)
            {
                key.DeleteValue("InstallLocation", false);
                key.SetValue("UninstallString", $"\"{directUninstaller}\"");
                key.SetValue("DisplayIcon", $"\"{directProgram}\",0");
                key.SetValue("Publisher", publisher);
            }
            await model.LoadSoftwareAsync();
            var directRow = list.Items.OfType<SoftwareRow>().Single(row => row.Item.Name == name);
            Require(directRow.Item.CanDirectUninstall, "Double-click cannot offer direct uninstall for the fixture.");
            var directActivation = (Task)activate.Invoke(cleanup, [directRow])!;
            var directDialog = await WaitDialog(cleanup);
            Require(model.DirectPlan?.InstallPath == install && File.Exists(directProgram),
                "Activating the row did not prepare a read-only direct uninstall.");
            var content = (UninstallConfirmation)directDialog.Content;
            var options = (Button)content.FindName("DetailsToggle");
            var disclosure = (Border)content.FindName("DetailsBody");
            var footer = (Border)content.FindName("UninstallFooter");
            var explanation = (TextBlock)content.FindName("Explanation");
            var card = Elements(directDialog).OfType<Border>().Single(b => b.Name == "BackgroundElement");
            var residueList = (ListView)content.FindName("DirectResiduesList");
            Require(disclosure.Visibility == Visibility.Collapsed && residueList.SelectedItems.OfType<DialogResidueRow>().Any(r => r.Item.Path.EndsWith(settingsKey, StringComparison.OrdinalIgnoreCase)) &&
                explanation.Text.Contains("注册表") &&
                Equals(((Button)content.FindName("ConfirmUninstall")).Content, "卸载并清理"), "Unexpected default confirmation.");
            await Settle(content);
            await SavePng(card, "direct-uninstall-confirmation", minimumHeight: 140);
            InvokeButton(options);
            await Settle(content);
            var targetDetails = (TextBlock)content.FindName("TargetDetails");
            var method = (Border)content.FindName("DirectMethodSegment");
            double Y(FrameworkElement item) => item.TransformToVisual(content).TransformPoint(new(0, 0)).Y;
            Require(targetDetails.Text.Contains(registryPath, StringComparison.OrdinalIgnoreCase) &&
                targetDetails.ActualHeight > 0 && Y(targetDetails) >= Y(options) + options.ActualHeight - 1 &&
                Y(residueList) >= Y(targetDetails) + targetDetails.ActualHeight - 1 && method.Visibility == Visibility.Visible &&
                Y(method) >= Y(footer) && Y(footer) > Y(explanation) + explanation.ActualHeight, "Direct confirmation text overlaps.");
            await SavePng(card, "direct-uninstall-details", minimumHeight: 180);
            var layout = (Grid)content.FindName("Layout");
            layout.Width = 360;
            await Settle(content);
            Require(Y(residueList) >= Y(targetDetails) + targetDetails.ActualHeight - 1 &&
                Y(method) >= Y(footer), "Narrow confirmation text overlaps.");
            InvokeButton((Button)content.FindName("ConfirmUninstall"));
            await directActivation;
            Require(!model.IsBusy && model.CanScanResidue && !Directory.Exists(install) &&
                model.Results.All(item => item.Status == CleanupStatus.Succeeded) &&
                model.Results.Any(item => item.Path.EndsWith(settingsKey, StringComparison.OrdinalIgnoreCase)),
                "Direct uninstall did not finish independently of the vendor executable.");
            evidence.Add(new { directUninstallConfirmed = true, removedWithoutVendor = true, collapsedDetails = true });

            async Task Accept(string action)
            {
                var confirm = await WaitDialog(cleanup);
                Require(confirm.Content is UninstallConfirmation && AutomationProperties.GetName(confirm).Contains(name, StringComparison.Ordinal),
                    "Unexpected uninstall target.");
                InvokeButton(Elements(confirm).OfType<Button>().Single(b => b.Name == "ConfirmUninstall" && Equals(b.Content, action)));
            }

            async Task VerifyResult(string palette, string state, Button primary, string label)
            {
                var title = (TextBlock)cleanup.FindName("OptionsTitle");
                var card = (Border)cleanup.FindName("UninstallResultCard");
                await Settle(cleanup);
                await Until(() => title.Text == "本次处理结果" && card.ActualWidth > 200 && primary.ActualWidth > 200,
                    "The result heading, card, or action did not lay out.");
                var mainTitle = (TextBlock)cleanup.FindName("ListTitle");
                double Y(FrameworkElement item) => item.TransformToVisual(cleanup).TransformPoint(new(0, 0)).Y;
                Require(Math.Abs(Y(mainTitle) - Y(title)) < 3 && title.ActualHeight > 13,
                    $"Result heading is not aligned: {Y(mainTitle)} / {Y(title)}, height {title.ActualHeight}.");
                Require(Equals(primary.Content, label) && primary.HorizontalAlignment == HorizontalAlignment.Stretch &&
                    Equals(refresh.Content, "刷新列表") && Equals(details.Content, "查看详情") &&
                    Math.Abs(Y(refresh) - Y(details)) < 1 && primary.ActualWidth > refresh.ActualWidth + details.ActualWidth,
                    "Result actions are unexpected or incorrectly laid out.");
                var footer = (Border)cleanup.FindName("OptionsFooter");
                Require(footer.Background is SolidColorBrush clear && clear.Color.A == 0 &&
                    Equals(((Button)cleanup.FindName("ContinueSettings")).Content, "返回软件信息"), "Result footer is not transparent or lacks its return action.");
                await SaveWorkspacePhoto(palette + "-uninstall-" + state);
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(registryPath, false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\" + publisher, false);
            foreach (var file in new[] { residue, failed, succeeded, directProgram, directUninstaller })
                if (File.Exists(file)) File.Delete(file);
            if (Directory.Exists(install)) Directory.Delete(install);
            Directory.Delete(fixture);
        }

        void Register(bool quiet = true)
        {
            using var key = Registry.CurrentUser.CreateSubKey(registryPath);
            key.SetValue("DisplayName", name);
            key.SetValue("Publisher", "FileAssistant Isolated Tests");
            key.SetValue("DisplayVersion", "1.0");
            key.SetValue("EstimatedSize", 131072);
            key.SetValue("InstallLocation", install);
            key.SetValue("UninstallString", $"\"{executable}\" --uninstall-fixture {id}");
            if (quiet) key.SetValue("QuietUninstallString", $"\"{executable}\" --interactive-fixture {id}");
        }
    }
}
