using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Settings;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FileAssistant.App.Features.Workspace;

public sealed partial class WorkspacePage
{
    private bool initialModuleApplied;

    internal void RebindShortcuts()
    {
        KeyboardAccelerators.Clear();
        var shortcuts = App.Preferences.Current.Shortcuts;
        foreach (var action in Enum.GetValues<ShortcutAction>().Except(ShortcutBindings.GlobalActions))
        {
            if (!ShortcutChord.TryParse(shortcuts.Get(action), out var chord)) continue;
            var mods = VirtualKeyModifiers.None;
            if ((chord.Modifiers & 1) != 0) mods |= VirtualKeyModifiers.Menu;
            if ((chord.Modifiers & 2) != 0) mods |= VirtualKeyModifiers.Control;
            if ((chord.Modifiers & 4) != 0) mods |= VirtualKeyModifiers.Shift;
            if ((chord.Modifiers & 8) != 0) mods |= VirtualKeyModifiers.Windows;
            var accel = new KeyboardAccelerator { Key = (VirtualKey)chord.Key, Modifiers = mods };
            accel.Invoked += async (_, args) =>
            {
                if (settingsDialog is not null || AnyModalOpen()) return;
                if (mods == VirtualKeyModifiers.None && chord.Key is not (>= 0x70 and <= 0x87) && EditingText()) return;
                args.Handled = true;
                try { await RunShortcutAsync(action); } catch (Exception error) { App.ReportFailure(error); }
            };
            KeyboardAccelerators.Add(accel);
        }
    }

    private bool AnyModalOpen() => XamlRoot is not null && VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
        .Any(p => p.IsOpen && (p.Child is ContentDialog || Descendant<ContentDialog>(p.Child) is not null));

    private bool EditingText()
    {
        for (var node = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is TextBox or RichEditBox or PasswordBox) return true;
        return false;
    }

    internal void OpenDuplicates(string? directory, string? reference)
    {
        NavigateTo("duplicates");
        _ = duplicatePanel?.OpenScopeAsync(directory, reference, start: true);
    }

    internal Task StopDuplicatesAsync() => duplicatePanel?.StopAsync() ?? Task.CompletedTask;
    internal bool IsProcessingDuplicates => duplicatePanel?.IsProcessing == true;

    internal string[] SelectedWheelPaths()
    {
        if (currentPage == "search") return SearchPanel?.SelectedSearchFiles().Select(file => file.FullPath).ToArray() ?? [];
        if (currentPage == "outputs") return App.Outputs.SelectedFiles.Select(file => file.FullPath).ToArray();
        var input = currentPage switch
        {
            "workspace" => App.Workspace, "organize" => App.CopyInput, "convert" => App.Conversion.Input,
            "naming" when App.Naming.IsRename => App.Naming.Input, _ => null
        };
        return input?.SelectedEntries.Select(f => f.FullPath).ToArray() ?? [];
    }
    internal void RestoreDuplicatesAfterFailedClose() => duplicatePanel?.SetVisible(currentPage == "duplicates");

    internal void OpenGlobalSearch()
    {
        settingsDialog?.Hide();
        App.Search.ScopeIndex = (int)SearchScope.Everything;
        NavigateTo("search");
        DispatcherQueue.TryEnqueue(() => SearchPanel?.FocusQuery());
    }

    private async Task RunShortcutAsync(ShortcutAction action)
    {
        if (action == ShortcutAction.Settings) { await OpenSettingsAsync(); return; }
        if (action == ShortcutAction.Filter)
        {
            switch (currentPage)
            {
                case "search": SearchPanel?.FocusQuery(); break;
                case "organize": CopyPanel?.FocusQuery(); break;
                case "naming": NamingPanel?.FocusQuery(); break;
                case "convert": ConversionPanel?.FocusQuery(); break;
                case "outputs": OutputsPanel?.FocusQuery(); break;
                case "space": if (spacePanel is not null) await spacePanel.RunShortcutAsync(action); break;
                case "duplicates": if (duplicatePanel is not null) await duplicatePanel.ShortcutAsync(action); break;
                case "cleanup": cleanupPanel?.FocusQuery(); break;
                default: StagingPanel?.FocusQuery(); break;
            }
            return;
        }
        if (currentPage == "search" && SearchPanel is not null) { await SearchPanel.RunShortcutAsync(action); return; }
        if (currentPage == "space" && spacePanel is not null) { await spacePanel.RunShortcutAsync(action); return; }
        if (currentPage == "duplicates" && duplicatePanel is not null) { await duplicatePanel.ShortcutAsync(action); return; }
        if (currentPage == "cleanup" && action == ShortcutAction.Refresh)
        {
            if (!App.Cleanup.IsBusy)
            {
                if (App.Cleanup.FilesMode) await App.Cleanup.PlanAsync();
                else if (App.Cleanup.ShowResidues && App.Cleanup.CanScanResidue) await App.Cleanup.ScanResidueAsync();
                else await App.Cleanup.LoadSoftwareAsync();
            }
            return;
        }
        if (currentPage == "outputs")
        {
            if (action is ShortcutAction.QuickLook or ShortcutAction.Compare)
                await Preview.QuickLookDialog.ShowAsync(this, App.Outputs.SelectedFiles, 0, action == ShortcutAction.Compare);
            else if (action == ShortcutAction.Refresh) App.Outputs.RefreshDisplay();
            return;
        }
        var input = currentPage switch
        {
            "workspace" => StagingPanel,
            "convert" => Descendant<FileInputView>(ConversionPanel),
            "organize" => Descendant<FileInputView>(CopyPanel),
            "naming" => Descendant<FileInputView>(NamingPanel),
            _ => null
        };
        if (input is null) return;
        if (action == ShortcutAction.Refresh) await input.ViewModel.RefreshReferencesAsync();
        if (action is ShortcutAction.QuickLook or ShortcutAction.Compare) await input.OpenQuickLookAsync(action == ShortcutAction.Compare);
    }

    private static T? Descendant<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (Descendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private void ResetRailWidth(object? sender, EventArgs e)
    {
        preferredRailWidth = null;
        UpdateNavigationLayout(false);
    }

    private void External_DragOver(object sender, DragEventArgs e)
    {
        if (e.Handled || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var target = currentPage == "duplicates" || currentPage == "cleanup" && App.Cleanup.FilesMode ||
            App.Preferences.Current.DropTarget == DropDestination.CurrentModule ? currentPage : "workspace";
        if (target == "cleanup" && RejectBusyCleanup(e)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.Caption = target switch
        {
            "duplicates" => InterfaceText.Get("设为查重范围", "Set as scan scope"),
            "cleanup" => InterfaceText.Get("加入清理清单", "Add to cleanup list"),
            "convert" => InterfaceText.Get("加入格式转换", "Add to Convert"),
            "organize" => InterfaceText.Get("加入复制与整理", "Add to Copy & organize"),
            "naming" => InterfaceText.Get("加入批量改名", "Add to Rename"),
            _ => InterfaceText.Get("加入暂存区", "Add to Staging")
        };
    }

    private static bool RejectBusyCleanup(DragEventArgs e)
    {
        if (!App.Cleanup.IsBusy) return false;
        e.AcceptedOperation = DataPackageOperation.None;
        e.DragUIOverride.Caption = InterfaceText.Get("清理正在进行，请完成后再添加", "Cleanup is busy. Add files when it finishes.");
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
        return true;
    }

    private async void External_Drop(object sender, DragEventArgs e)
    {
        if (e.Handled || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var def = e.GetDeferral();
        e.Handled = true;
        try { await ImportWindowDropAsync(e.DataView); }
        catch (Exception error) { App.ReportFailure(error); }
        finally { def.Complete(); }
    }

    private async Task ImportWindowDropAsync(DataPackageView data)
    {
        if (currentPage == "cleanup" && App.Cleanup.FilesMode && cleanupPanel is not null)
        {
            if (!App.Cleanup.IsBusy) await cleanupPanel.ImportDropAsync(data);
            else WorkspaceToast.Show(XamlRoot, ActualTheme, InterfaceText.Get("清理正在进行，请完成后再添加", "Wait for cleanup to finish."));
            return;
        }
        if (currentPage == "duplicates" && duplicatePanel is not null)
        {
            var dropped = await FileInputSources.ReadAsync(data);
            var dir = dropped.FirstOrDefault(Directory.Exists);
            var file = dir is null ? dropped.FirstOrDefault(File.Exists) : null;
            if (dir is not null || file is not null)
                await duplicatePanel.OpenScopeAsync(dir, file, start: false);
            return;
        }
        await ImportExternalAsync(await FileInputSources.ReadAsync(data), App.Preferences.Current.DropTarget);
    }

    internal async Task ImportExplorerAsync(ExplorerActivation request)
    {
        if (request.Action == ExplorerAction.Analyze)
        {
            NavigateTo("space");
            if (spacePanel is { } view)
                foreach (var directory in request.Paths.Where(Directory.Exists)) await view.ScanFromExplorerAsync(directory);
            return;
        }
        if (request.Action is ExplorerAction.Search or ExplorerAction.Create or ExplorerAction.Duplicates)
        {
            var directories = request.Paths.Where(Directory.Exists).ToArray();
            if (directories.Length == 0) return;
            string directory = directories[0];
            if (directories.Length > 1)
            {
                var list = new ListView { ItemsSource = directories, SelectedIndex = 0, MaxHeight = 300 };
                var picker = new ContentDialog { XamlRoot = XamlRoot, Title = "选择本次操作的位置", Content = list,
                    PrimaryButtonText = "打开", CloseButtonText = "取消", RequestedTheme = ActualTheme };
                if (await picker.ShowAsync() != ContentDialogResult.Primary || list.SelectedItem is not string selected) return;
                directory = selected;
            }
            if (request.Action == ExplorerAction.Search) { NavigateTo("search"); App.Search.UseFolder(directory); }
            else if (request.Action == ExplorerAction.Create)
            {
                NavigateTo("naming");
                if (!App.Naming.IsBusy) { App.Naming.ModeValue = (int)Core.Features.CreateOrRename.NamingMode.Create; App.Naming.Destination = directory; }
            }
            else { NavigateTo("duplicates"); if (duplicatePanel is not null) await duplicatePanel.OpenScopeAsync(directory, null, start: false); }
            return;
        }
        await ImportIntoModuleAsync(request.Action, request.Paths);
    }

    internal async Task<Core.Features.FileInput.FileImportReport> ImportIntoModuleAsync(ExplorerAction action, IReadOnlyList<string> paths)
    {
        string module = action switch { ExplorerAction.Rename => "naming", ExplorerAction.Convert => "convert", ExplorerAction.Organize => "organize", _ => "workspace" };
        if (action == ExplorerAction.Rename && !App.Naming.IsBusy) App.Naming.ModeValue = (int)Core.Features.CreateOrRename.NamingMode.Rename;
        NavigateTo(module);
        var input = module switch { "naming" => App.Naming.Input, "convert" => App.Conversion.Input, "organize" => App.CopyInput, _ => App.Workspace };
        return await input.QueueImportPathsAsync(paths, App.InputStopping);
    }

    internal async Task ImportExternalAsync(IReadOnlyList<string> paths, DropDestination dest)
    {
        if (paths.Count == 0) return;
        var page = dest == DropDestination.CurrentModule ? currentPage : "workspace";
        if (dest != DropDestination.SilentStaging && page is not ("convert" or "organize" or "naming" or "cleanup")) NavigateTo("workspace");
        if (page == "cleanup") { App.Cleanup.AddPaths(paths, navigate: true); return; }
        var input = page switch { "convert" => App.Conversion.Input, "organize" => App.CopyInput, "naming" => App.Naming.Input, _ => App.Workspace };
        var token = App.InputStopping;
        try
        {
            var result = await input.QueueImportPathsAsync(paths, token);
            if (dest == DropDestination.SilentStaging)
                WorkspaceToast.Show(XamlRoot, ActualTheme, InterfaceText.Get("暂存区", "Staging"),
                    WorkspaceLocalization.Translate(result.Summary), result.HasIssues ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
