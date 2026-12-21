using FileAssistant.App.Controls;
using FileAssistant.App.Features.Workspace;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FileAssistant.App.Features.FileInput;

public sealed partial class FileInputView
{
    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    private void UpdateFeedbackLabels(object? sender, EventArgs e)
    {
        if (ViewModel is not { } vm) return;
        InvalidBanner.Text = T($"所有分组中有 {vm.InvalidCount:N0} 条失效引用", $"{vm.InvalidCount:N0} missing references across all groups");
        RemoveInvalid.Content = T("一键移出全部失效引用", "Remove all missing references");
        ExitInvalid.Content = T("返回全部", "Show all");
        RetrySave.Content = T("重试保存", "Retry save");
        SaveErrorText.Text = T("保存失败，改动尚未保存", "Save failed. Changes are unsaved.");
        RegularSummary.Visibility = vm.CanRetrySave ? Visibility.Collapsed : Visibility.Visible;
        InputErrorHint.Text = T("文件可能已移动或无法访问。请返回列表核对路径。", "Files may have moved or become inaccessible. Return to the list to check their paths.");
        ToolTipService.SetToolTip(TileSortButton, T("排序", "Sort"));
        ToolTipService.SetToolTip(IslandOverflow, T("更多", "More"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TileSortButton, T("排序", "Sort"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(IslandOverflow, T("更多", "More"));
        UpdateIslandWidth(FilesViewport.ActualWidth);
    }

    private void ShowImportIssues()
    {
        var report = ViewModel.ImportReport;
        if (!report.HasIssues || !AcceptsFileInput || Visibility != Visibility.Visible) return;
        WorkspaceToast.Show(XamlRoot, ActualTheme, T($"已加入 {report.Added:N0} 项", $"{report.Added:N0} added"),
            T($"重复 {report.Duplicates:N0} · 失效 {report.Unavailable:N0} · 不支持 {report.Unsupported:N0}",
                $"{report.Duplicates:N0} duplicates · {report.Unavailable:N0} unavailable · {report.Unsupported:N0} unsupported"),
            InfoBarSeverity.Warning);
    }

    private void ShowRemoval(int revision, bool cleared)
    {
        var model = ViewModel;
        var undo = new Button { Content = T("撤销", "Undo"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
        undo.Click += (_, _) =>
        {
            if (!model.TryUndoRemoval(revision))
                WorkspaceToast.Show(XamlRoot, ActualTheme, T("列表已变化或正在导入，无法撤销此次移出。", "The list changed or an import is in progress. This removal cannot be undone."), severity: InfoBarSeverity.Warning);
        };
        WorkspaceToast.Show(XamlRoot, ActualTheme, cleared ? T("已清空当前分组", "Current group cleared") : T("已移出列表", "Removed from list"),
            T("原文件保留", "Original files kept"), InfoBarSeverity.Success, undo, 6000);
    }

    private void RemoveInvalid_Click(object sender, RoutedEventArgs e) => ViewModel.RemoveInvalidReferences();
    private void ExitInvalid_Click(object sender, RoutedEventArgs e) => ViewModel.ShowInvalidReferences(false);

    private const string DragKey = "FileAssistant.SoftwareFolderDrag";
    private sealed record InputDrag(string Token, WorkspaceViewModel Source, IReadOnlyList<WorkspaceFile> Items);
    private static InputDrag? currentDrag;
    private readonly DropTargetHighlight dropHighlight = new();
    private void ReferenceTools_Loaded(object sender, RoutedEventArgs e)
    {
        var label = Settings.InterfaceText.Get("检查失效引用、查看最近移出与撤销", "Check missing references, recent removals and undo");
        ToolTipService.SetToolTip((Button)sender, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName((Button)sender, label);
    }

    private void ReferenceTools_Opening(object sender, object args)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        void Add(string label, RoutedEventHandler click, bool enabled = true, string keys = "")
        {
            var item = new MenuFlyoutItem { Text = label, IsEnabled = enabled, KeyboardAcceleratorTextOverride = keys,
                Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"] };
            item.Click += click;
            menu.Items.Add(item);
        }
        var vm = ViewModel;
        Add(Settings.InterfaceText.Get("重新检查文件状态", "Check references"), RefreshReferences_Click, vm.HasAnyReferences);
        Add(vm.InvalidOnly ? Settings.InterfaceText.Get("显示全部引用", "Show all references") :
            Settings.InterfaceText.Get($"跨分组查看失效引用 ({vm.InvalidCount:N0})", $"Missing in all groups ({vm.InvalidCount:N0})"),
            (_, _) => vm.ShowInvalidReferences(!vm.InvalidOnly), vm.InvalidOnly || vm.InvalidCount > 0);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(Settings.InterfaceText.Get("查看最近移出的引用", "Recently removed references"), async (_, _) =>
        {
            if (choosing) return;
            choosing = true;
            try
            {
                await BentoDialog.ShowDetailsAsync(this, Settings.InterfaceText.Get("最近移出", "Recently removed"),
                    Settings.InterfaceText.Get("仅移出引用，原文件保留。这里最多列出最近一次移出的 512 条路径。",
                        "Originals are untouched. Up to 512 paths from the last removal are shown."),
                    entries: vm.RecentlyRemoved, glyph: "\uE81C");
            }
            catch (Exception error) { vm.InputFeedback = error.Message; }
            finally { choosing = false; }
        }, vm.RecentlyRemoved.Count > 0);
        Add(vm.CanUndoRemoval ? Settings.InterfaceText.Get("撤销移出并恢复分组", "Undo removal and restore groups") :
            Settings.InterfaceText.Get("撤销上一步", "Undo last change"), (_, _) => vm.UndoCommand.Execute(null), vm.CanUndo, "Ctrl+Z");
        if (!vm.CanUndoRemoval && vm.RecentlyRemoved.Count > 0)
            Add(Settings.InterfaceText.Get("重新加入当前分组", "Add back to current group"), async (_, _) => await vm.ImportPathsAsync(vm.RecentlyRemoved));
    }
    private async Task FolderDialogAsync(Func<Task> action)
    {
        if (choosing || !ViewModel.CanReceiveFiles) return;
        choosing = true;
        try { await action(); }
        catch (ArgumentException error) { ViewModel.InputFeedback = error.Message; }
        catch (Exception) { ViewModel.InputFeedback = "无法完成软件文件夹操作，请关闭其他弹窗后重试。"; }
        finally { choosing = false; }
    }
    private async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        await FolderDialogAsync(async () =>
        {
            await FileCollectionDialogs.RenameOrCreateAsync(ViewModel, this);
            if (ViewModel.HasCustomFolders) SetFoldersOpen(true, explicitChoice: true);
        });
    }
    private async void RenameFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CanRenameFolder) await FolderDialogAsync(() => FileCollectionDialogs.RenameOrCreateAsync(ViewModel, this, ViewModel.SelectedFolderIds.Single()));
    }
    private async void MoveFolder_Click(object sender, RoutedEventArgs e)
    { var items = ViewModel.SelectedRows; if (items.Count > 0) await FolderDialogAsync(() => FileCollectionDialogs.MoveAsync(ViewModel, items, this)); }
    private async void AlsoAdd_Click(object sender, RoutedEventArgs e)
    { var items = ViewModel.SelectedRows; if (items.Count > 0) await FolderDialogAsync(() => FileCollectionDialogs.MoveAsync(ViewModel, items, this, true)); }
    private async void DissolveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CanRenameFolder) await DissolveFolderAsync(ViewModel.SelectedFolderIds.Single());
    }
    private Task DissolveFolderAsync(Guid id) => FolderDialogAsync(async () =>
    {
        var confirmed = await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
        {
            Title = Settings.InterfaceText.Get("解散文件夹？", "Dissolve folder?"),
            Subtitle = Settings.InterfaceText.Get("内容将移到上一级，原文件位置不变。可撤销本次操作。", "Items will move up one level; original files on disk stay untouched. This can be undone."),
            Glyph = "\uE8B7",
            PrimaryText = Settings.InterfaceText.Get("解散", "Dissolve"),
            AutomationId = "DissolveFolderConfirm"
        });
        if (confirmed) ViewModel.DissolveFolder(id);
    });
    private async void RetrySave_Click(object sender, RoutedEventArgs e) => await ViewModel.FlushCollectionAsync();
    private async void RefreshReferences_Click(object sender, RoutedEventArgs e)
    {
        try { await ViewModel.RefreshReferencesAsync(); }
        catch (Exception) { ViewModel.InputFeedback = "检查失败，现有引用保留。请稍后重试。"; }
    }
    private void FolderUp_Click(object sender, RoutedEventArgs e) => ViewModel.GoUp();
    private void CollectionBreadcrumb_Click(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    { if (args.Item is FolderBreadcrumb folder) ViewModel.EnterFolder(folder.Id); }
    private static WorkspaceFile? RowAt(object? original)
    {
        for (var node = original as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is ListViewItem { Content: WorkspaceFile row }) return row;
        return null;
    }
    private async void Files_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (choosing || !ViewModel.CanReceiveFiles || RowAt(e.OriginalSource) is not { } row) return;
        if (row.FolderId is not { } id)
        {
            if (row.Source is { } file) { e.Handled = true; await FileActivation.OpenAsync(this, file); }
            return;
        }
        e.Handled = true;
        var target = ViewModel;
        // Finish the row selection gesture before replacing its item containers.
        DispatcherQueue.TryEnqueue(() => { if (!choosing && ReferenceEquals(ViewModel, target)) target.EnterFolder(id); });
    }
    private async void Files_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (EditingText()) return;
        if (e.Key == VirtualKey.Enter && ViewModel.SelectionCount == 1 && ViewModel.SelectedFolderIds.Count == 1) { ViewModel.EnterFolder(ViewModel.SelectedFolderIds[0]); e.Handled = true; }
        else if (e.Key == VirtualKey.Back) { ViewModel.GoUp(); e.Handled = true; }
        else if (e.Key == VirtualKey.F2 && ViewModel.CanRenameFolder)
        { e.Handled = true; await FolderDialogAsync(() => FileCollectionDialogs.RenameOrCreateAsync(ViewModel, this, ViewModel.SelectedFolderIds.Single())); }
    }
    private void Files_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var row = RowAt(e.OriginalSource);
        if (row is null) ViewModel.SetSelection([]);
        else if (!FileList.SelectedItems.Contains(row)) ViewModel.SetSelection([row]);
    }
    private void CollectionMenu_Opening(object sender, object e)
    {
        if (sender is not MenuFlyout menu) return;
        menu.Items.Clear();
        MenuFlyoutItem Item(string text, RoutedEventHandler click)
        {
            var item = new MenuFlyoutItem { Text = text, Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"], IsEnabled = ViewModel.CanReceiveFiles };
            item.Click += click; return item;
        }
        MenuFlyoutSubItem Submenu(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["ActionDropDownSubItemStyle"] };
        if (!ViewModel.HasSelection)
        {
            menu.Items.Add(Item(WorkspaceLocalization.Translate("新建文件夹…"), NewFolder_Click));
            menu.Items.Add(Item(WorkspaceLocalization.Translate("添加文件…"), PickFiles_Click));
            menu.Items.Add(Item(WorkspaceLocalization.Translate("添加文件夹…"), PickFolder_Click));
            return;
        }
        if (ViewModel.SelectedRows.All(row => row.Source is not null))
        {
            var files = ViewModel.SelectedRows.Select(row => row.Source!).ToArray();
            var primary = ViewModel.SelectedFile?.Source ?? files[0];
            void Run(Action action)
            {
                try { action(); }
                catch (Exception error) { WorkspaceToast.Show(XamlRoot, ActualTheme, T("操作失败", "Action failed"), error.Message, InfoBarSeverity.Error); }
            }
            var shell = new Infrastructure.Windows.WindowsFileInteraction();
            menu.Items.Add(Item(T("打开", "Open"), (_, _) => Run(() => shell.Open(primary))));
            menu.Items.Add(Item(T("定位", "Show in Explorer"), (_, _) => Run(() => shell.Reveal(primary))));
            menu.Items.Add(Item(T("复制路径", "Copy path"), (_, _) => Run(() =>
            {
                var data = new DataPackage();
                data.SetText(string.Join(Environment.NewLine, files.Select(file => file.FullPath)));
                Clipboard.SetContent(data);
            })));
            menu.Items.Add(Item(T("快速预览", "Quick Look"), QuickLook_Click));
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (ViewModel.IsStaging && !ViewModel.HasSamples)
            menu.Items.Add(Item(Presets.PresetDialog.Apply, Presets_Click));
        if (ViewModel.IsStaging && ViewModel.SelectedEntries.Any(file => !file.IsFolder))
            menu.Items.Add(Item(Checksums.ChecksumDialog.Title, async (_, _) => await Checksums.ChecksumDialog.ShowAsync(this, ViewModel.SelectedEntries)));
        if (ViewModel.CanRenameFolder)
        {
            menu.Items.Add(Item(WorkspaceLocalization.Translate("打开文件夹"), (_, _) => ViewModel.EnterFolder(ViewModel.SelectedFolderIds.Single())));
            menu.Items.Add(Item(WorkspaceLocalization.Translate("重命名…"), RenameFolder_Click));
        }
        if (!ViewModel.HasSamples)
        {
            menu.Items.Add(Item(WorkspaceLocalization.Translate("移动到…"), MoveFolder_Click));
            menu.Items.Add(Item(WorkspaceLocalization.Translate("添加到其他文件夹…"), AlsoAdd_Click));
            var send = Submenu(WorkspaceLocalization.Translate("用于功能"));
            if (!ViewModel.IsStaging) send.Items.Add(Item(WorkspaceLocalization.Translate("加入暂存区…"), AddToStaging_Click));
            if (ViewModel.Purpose != WorkspaceInputPurpose.Copy) send.Items.Add(Item(WorkspaceLocalization.Translate("复制与整理…"), SendSelected_Click));
            if (ViewModel.Purpose != WorkspaceInputPurpose.Conversion) send.Items.Add(Item(WorkspaceLocalization.Translate("格式转换…"), ConvertSelected_Click));
            if (ViewModel.Purpose != WorkspaceInputPurpose.Rename) send.Items.Add(Item(WorkspaceLocalization.Translate("批量改名…"), RenameSelected_Click));
            var cleanup = Item(WorkspaceLocalization.Translate("加入清理清单"), (_, _) => App.Cleanup.AddPaths(ViewModel.ExportSelection().Files.Select(file => file.FullPath), navigate: true));
            cleanup.IsEnabled = App.LoadedCleanup?.IsBusy != true && ViewModel.CanExportSelection;
            send.Items.Add(cleanup);
            menu.Items.Add(send);
            var more = Submenu(WorkspaceLocalization.Translate("更多"));
            if (ViewModel.CanRenameFolder) more.Items.Add(Item(WorkspaceLocalization.Translate("解散文件夹，内容移到上一级…"), DissolveFolder_Click));
            more.Items.Add(Item(WorkspaceLocalization.Translate("重新检查文件状态"), RefreshReferences_Click));
            menu.Items.Add(more);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(WorkspaceLocalization.Translate("从列表移除"), Remove_Click));
    }
    private void Files_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        var items = e.Items.OfType<WorkspaceFile>().ToArray();
        e.Cancel = !StartInputDrag(items, e.Data);
    }
    private bool StartInputDrag(IReadOnlyList<WorkspaceFile> items, DataPackage data)
    {
        if (!AcceptsFileInput || !ViewModel.CanReceiveFiles || choosing || ViewModel.HasSamples || items.Count == 0) return false;
        currentDrag = new(Guid.NewGuid().ToString("N"), ViewModel, items);
        data.SetData(DragKey, currentDrag.Token);
        data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
        return true;
    }
    private void Files_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) { currentDrag = null; ClearDropHighlight(); }
    private static InputDrag? InternalDrag(DataPackageView data) => currentDrag is { } drag && data.Contains(DragKey) ? drag : null;
    private bool CanDrop(DataPackageView data, Guid destination)
    {
        var drag = InternalDrag(data);
        return AcceptsFileInput && ViewModel.CanReceiveFiles && !choosing && ViewModel.HasFolder(destination) && (drag is not null || FileInputSources.CanRead(data)) &&
            (drag is null || drag.Source != ViewModel || ViewModel.CanMoveTo(drag.Items.Where(item => item.FolderId is not null).Select(item => item.FolderId!.Value).ToArray(), destination));
    }
    private bool CollectionDragOver(DragEventArgs e, Guid destination)
    {
        var drag = InternalDrag(e.DataView); var valid = CanDrop(e.DataView, destination);
        e.AcceptedOperation = !valid ? DataPackageOperation.None : drag?.Source == ViewModel ? DataPackageOperation.Move : DataPackageOperation.Copy;
        var name = ViewModel.HasFolder(destination) ? destination == Guid.Empty ? WorkspaceLocalization.Translate(ViewModel.Title) : ViewModel.FolderName(destination) : T("此位置", "this location");
        e.DragUIOverride.Caption = !valid ? T("不能加入此位置", "Cannot drop here")
            : drag?.Source == ViewModel ? T($"移入“{name}” · 原文件位置不变", $"Move references to {name} · originals stay in place")
            : T($"加入“{name}” · 原文件位置不变", $"Add to {name} · originals stay in place");
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
        return valid;
    }
    private void ClearDropHighlight() => dropHighlight.Clear();
    private void Row_DragOver(object sender, DragEventArgs e)
    {
        if (sender is Panel { Tag: WorkspaceFile { EntryId: { } anchor } } file &&
            InternalDrag(e.DataView) is { } drag && drag.Source == ViewModel && ViewModel.IsStaging &&
            drag.Items.All(row => row.EntryId != null && row.OwnerFolderId == ViewModel.CurrentFolderId))
        {
            e.Handled = true;
            bool valid = ViewModel.CanReorder && !drag.Items.Any(row => row.EntryId == anchor);
            e.AcceptedOperation = valid ? DataPackageOperation.Move : DataPackageOperation.None;
            e.DragUIOverride.Caption = !valid ? Settings.InterfaceText.Get("请在默认顺序下拖到其他文件", "Use default order and drop on another file") :
                e.GetPosition(file).Y < file.ActualHeight / 2 ? Settings.InterfaceText.Get("移到此项之前", "Insert before") : Settings.InterfaceText.Get("移到此项之后", "Insert after");
            e.DragUIOverride.IsCaptionVisible = true;
            if (valid) dropHighlight.Show(file); else ClearDropHighlight();
            return;
        }
        if (sender is not Panel { Tag: WorkspaceFile { FolderId: { } id } } panel) return;
        if (!CollectionDragOver(e, id)) { ClearDropHighlight(); return; }
        dropHighlight.Show(panel);
    }
    private void Row_DragLeave(object sender, DragEventArgs e) => ClearDropHighlight();
    private async void Row_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: WorkspaceFile row } file) return;
        if (row.FolderId is { } id) { await CollectionDropAsync(e, id); return; }
        if (row.EntryId is not { } anchor || InternalDrag(e.DataView) is not { } drag ||
            drag.Source != ViewModel || !ViewModel.CanReorder || drag.Items.Any(item => item.EntryId == null)) return;
        var after = e.GetPosition(file).Y >= file.ActualHeight / 2;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            if (await e.DataView.GetDataAsync(DragKey) is not string token || token != drag.Token || currentDrag != drag) return;
            ViewModel.ReorderRows(drag.Items, anchor, after);
            e.AcceptedOperation = DataPackageOperation.Move;
        }
        catch (Exception error) { e.AcceptedOperation = DataPackageOperation.None; ViewModel.InputFeedback = error.Message; }
        finally { ClearDropHighlight(); currentDrag = null; deferral.Complete(); }
    }
    private async Task CollectionDropAsync(DragEventArgs e, Guid destination)
    {
        ClearDropHighlight();
        if (!CanDrop(e.DataView, destination)) { e.Handled = true; e.AcceptedOperation = DataPackageOperation.None; return; }
        var deferral = e.GetDeferral(); e.Handled = true;
        try
        {
            if (InternalDrag(e.DataView) is { } drag)
            {
                if (await e.DataView.GetDataAsync(DragKey) is not string token || token != drag.Token || !CanDrop(e.DataView, destination))
                { e.AcceptedOperation = DataPackageOperation.None; return; }
                if (drag.Source == ViewModel) { e.AcceptedOperation = DataPackageOperation.Move; ViewModel.MoveItemsTo(drag.Items, destination); }
                else { e.AcceptedOperation = DataPackageOperation.Copy; await ViewModel.ImportBundleAsync(drag.Source.ExportItems(drag.Items), destination, true); }
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                var paths = await FileInputSources.ReadAsync(e.DataView);
                if (!CanDrop(e.DataView, destination)) { e.AcceptedOperation = DataPackageOperation.None; return; }
                if (paths.Count == 0) ViewModel.InputFeedback = "未发现可添加的文件。";
                else await ViewModel.ImportPathsAsync(paths, destination);
            }
        }
        catch (ArgumentException error) { e.AcceptedOperation = DataPackageOperation.None; ViewModel.InputFeedback = error.Message; }
        catch (Exception) { e.AcceptedOperation = DataPackageOperation.None; ViewModel.InputFeedback = "无法加入或移动这些项目，请重新选择目标文件夹。"; }
        finally { currentDrag = null; deferral.Complete(); }
    }
}
