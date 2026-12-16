using FileAssistant.App.Controls;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.FileCollections;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.FileInput;

public sealed class FileInputTransferEventArgs(IReadOnlyList<SearchFile> files) : EventArgs
{
    public IReadOnlyList<SearchFile> Files { get; } = files;
    public FileCollectionBundle Bundle { get; private init; } = FileCollectionBundle.FromFiles(files);
    public FileInputTransferEventArgs(FileCollectionBundle bundle) : this(bundle.Files) { Bundle = bundle; }
}

public sealed partial class FileInputView : UserControl
{
    private bool choosing;
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(WorkspaceViewModel), typeof(FileInputView),
        new PropertyMetadata(null, (owner, _) => { var view = (FileInputView)owner; view.Bindings.Update(); view.UpdateInspector(); view.AttachDisplayModel(); }));
    public WorkspaceViewModel ViewModel
    {
        get => (WorkspaceViewModel)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }
    public static readonly DependencyProperty OperationContentProperty = DependencyProperty.Register(nameof(OperationContent), typeof(UIElement),
        typeof(FileInputView), new PropertyMetadata(null, (owner, _) => ((FileInputView)owner).UpdateInspector()));
    public UIElement? OperationContent { get => (UIElement?)GetValue(OperationContentProperty); set => SetValue(OperationContentProperty, value); }
    public event EventHandler? SearchRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForCopyRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForConversionRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForNamingRequested;

    public FileInputView()
    {
        InitializeComponent();
        // Item containers handle selection gestures; navigation must also receive handled double taps.
        FileList.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(Files_DoubleTapped), handledEventsToo: true);
        Loaded += (_, _) => { App.PaneWidths.Reset += ResetWidths; UpdateHosting(); UpdateInspector(); AttachDisplayModel(); SetFileView(showTiles); };
        Unloaded += (_, _) => { App.PaneWidths.Reset -= ResetWidths; DetachDisplayModel(); };
        KeyDown += Input_KeyDown;
    }

    private void UpdateInspector()
    {
        if (!IsLoaded || ViewModel is null) return;
        var custom = OperationContent is not null;
        Inspector.ShowParameters(ViewModel.IsFunctionInput, hideSingleTabHeader: true);
        Inspector.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        OperationPresenter.Content = OperationContent;
        OperationPresenter.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        Controls.WorkspaceLocalization.SetText(InspectorTitle, OperationTitle.Length > 0 ? OperationTitle : ViewModel.Purpose == WorkspaceInputPurpose.Conversion ? "转换设置" : ViewModel.IsFunctionInput ? "复制设置" : "文件信息");
    }

    private void ResetWidths(object? sender, EventArgs e)
    {
        preferredFoldersWidth = null;
        UpdateFoldersWidth();
        ColumnWidths.Reset(FilesViewport.ActualWidth);
    }

    public void FocusQuery() => FilterSearch.FocusQuery();
    private FileInputColumnWidths ColumnWidths => (FileInputColumnWidths)Resources["FileColumns"];
    private void FilesViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateIslandWidth(e.NewSize.Width);
        ColumnWidths.FitViewport(e.NewSize.Width);
        if (!showTiles) TableContent.MinWidth = ColumnWidths.MinimumTableWidth;
        UpdateTileWidth();
    }
    private void FilesHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!showTiles) FilesHeaderRow.Height = new GridLength(e.NewSize.Height);
    }
    private void Column_ResizeRequested(object? sender, double delta)
    {
        ColumnWidths.Resize((string)((FrameworkElement)sender!).Tag, delta);
        if (!showTiles) TableContent.MinWidth = ColumnWidths.MinimumTableWidth;
    }

    private async void PickFiles_Click(object sender, RoutedEventArgs e) => await ChooseAsync(FileInputSources.PickFilesAsync);
    private async void PickFolder_Click(object sender, RoutedEventArgs e) => await ChooseAsync(FileInputSources.PickFolderAsync);
    private async Task ChooseAsync(Func<Task<IReadOnlyList<string>>> pick, Guid? folder = null)
    {
        if (choosing || !AcceptsFileInput || !ViewModel.CanReceiveFiles) return;
        choosing = true;
        var target = ViewModel;
        var destination = folder ?? target.CurrentFolderId;
        try
        {
            var paths = await pick();
            if (!AcceptsFileInput || !target.CanReceiveFiles) return;
            if (paths.Count > 0) await target.ImportPathsAsync(paths, destination);
        }
        catch (Exception) { target.InputFeedback = "无法打开文件选择器，请重试，或直接拖入文件。"; }
        finally { choosing = false; }
    }

    private async Task PasteAsync()
    {
        if (choosing || !AcceptsFileInput || !ViewModel.CanReceiveFiles) return;
        var target = ViewModel;
        var destination = target.CurrentFolderId;
        try
        {
            var paths = await FileInputSources.ReadAsync(Clipboard.GetContent());
            if (!AcceptsFileInput || !target.CanReceiveFiles) return;
            if (paths.Count == 0)
            {
                target.InputFeedback = T("剪贴板中没有可添加的文件。请复制文件，或每行一个完整文件路径。", "Copy files or paste one full path per line.");
                WorkspaceToast.Show(XamlRoot, ActualTheme, T("剪贴板中没有文件", "No files on the clipboard"), target.InputFeedback, InfoBarSeverity.Warning);
            }
            else await target.ImportPathsAsync(paths, destination);
        }
        catch (Exception)
        {
            target.InputFeedback = T("无法读取剪贴板，请重新复制文件后重试。", "Cannot read the clipboard. Copy the files again.");
            WorkspaceToast.Show(XamlRoot, ActualTheme, "", target.InputFeedback, InfoBarSeverity.Error);
        }
    }

    private async void Input_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!AcceptsFileInput || e.Key is not (VirtualKey.V or VirtualKey.Z) || Visibility != Visibility.Visible ||
            !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) return;
        // Text inputs keep their ordinary paste and undo behavior.
        if (EditingText()) return;
        e.Handled = true;
        if (e.Key == VirtualKey.Z) { if (!choosing && ViewModel.CanUndo) ViewModel.UndoCommand.Execute(null); }
        else await PasteAsync();
    }

    private bool EditingText()
    {
        if (XamlRoot is null) return false;
        for (var focus = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject; focus is not null; focus = VisualTreeHelper.GetParent(focus))
            if (focus is TextBox or RichEditBox or PasswordBox) return true;
        return false;
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        SetEmptyDropFan(true, isDrag: true);
        CollectionDragOver(e, ViewModel.CurrentFolderId);
    }

    private void Files_DragLeave(object sender, DragEventArgs e) => SetEmptyDropFan(false, isDrag: false);

    private async void Files_Drop(object sender, DragEventArgs e)
    {
        SetEmptyDropFan(false, isDrag: false);
        await CollectionDropAsync(e, ViewModel.CurrentFolderId);
    }

    private void EmptyState_PointerEntered(object sender, PointerRoutedEventArgs e) => SetEmptyDropFan(true, isDrag: false);
    private void EmptyState_PointerExited(object sender, PointerRoutedEventArgs e) => SetEmptyDropFan(false, isDrag: false);

    private bool dropMarchRunning;
    private void SetEmptyDropFan(bool fanned, bool isDrag = false)
    {
        if (EmptyStateCard is null) return;
        WorkspaceMotion.AnimateWidth(DispatcherQueue, EmptyFanLeftRotate.Angle, fanned ? -21 : -11, 220, a =>
        {
            var t = Math.Clamp((Math.Abs(a) - 11.0) / 10.0, 0, 1);
            EmptyFanLeftRotate.Angle = -11 - 10 * t;
            EmptyFanLeftTranslate.X = -15 - 11 * t;
            EmptyFanLeftTranslate.Y = 4 - 6 * t;
            EmptyFanRightRotate.Angle = 11 + 10 * t;
            EmptyFanRightTranslate.X = 15 + 11 * t;
            EmptyFanRightTranslate.Y = 4 - 6 * t;
            EmptyFanCenterTranslate.Y = -5 * t;
        });
        WorkspaceMotion.AnimateScale(EmptyFanCenter, fanned ? 1.07f : 1f, 200);
        if (EmptyMarchRect is not null) EmptyMarchRect.Opacity = isDrag ? 1 : fanned ? 0.5 : 0;
        if (DragDropOverlay is not null)
            DragDropOverlay.Visibility = isDrag && ViewModel?.ShowEmpty != true ? Visibility.Visible : Visibility.Collapsed;
        if (dropMarchRunning != isDrag)
        {
            dropMarchRunning = isDrag;
            if (Resources["DropMarchStoryboard"] is Microsoft.UI.Xaml.Media.Animation.Storyboard march)
            {
                if (isDrag && WorkspaceMotion.Enabled) march.Begin(); else march.Stop();
            }
        }
    }

    private async void QuickLook_Click(object sender, RoutedEventArgs e) => await OpenQuickLookAsync();

    internal async Task OpenQuickLookAsync(bool compare = false)
    {
        var format = (Core.Engines.ConversionTarget)App.Conversion.TargetFormatValue;
        (Core.Engines.ConversionTarget Target, int Quality)? conversion = compare &&
            ViewModel.Purpose == WorkspaceInputPurpose.Conversion && App.Conversion.ShowQuality
            ? (format, (int)App.Conversion.Quality) : null;
        var rows = ViewModel.HasSelection ? ViewModel.SelectedRows : ViewModel.VisibleFiles;
        var files = ViewModel.HasSelection && rows.Any(row => row.IsCollectionFolder) ? ViewModel.SelectedEntries
            : rows.Select(row => row.Source).OfType<SearchFile>().ToArray();
        if (files.Count > 0) await Preview.QuickLookDialog.ShowAsync(this, files, 0, compare, conversion);
    }

    private void SendSelected_Click(object sender, RoutedEventArgs e) => SendToCopy(ViewModel.ExportSelection());
    private void SendAll_Click(object sender, RoutedEventArgs e) => SendToCopy(ViewModel.ExportCurrentFolder());
    private void ConvertSelected_Click(object sender, RoutedEventArgs e) => SendToConversion(ViewModel.ExportSelection());
    private void ConvertAll_Click(object sender, RoutedEventArgs e) => SendToConversion(ViewModel.ExportCurrentFolder());
    private void RenameSelected_Click(object sender, RoutedEventArgs e) => SendToNaming(ViewModel.ExportSelection());
    private void RenameAll_Click(object sender, RoutedEventArgs e) => SendToNaming(ViewModel.ExportCurrentFolder());
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => ViewModel.SetSelection([]);
    private void SendToConversion(FileCollectionBundle bundle)
    { if (bundle.HasItems && ViewModel.CanReceiveFiles) FilesForConversionRequested?.Invoke(this, new(bundle)); }
    private void SendToCopy(FileCollectionBundle bundle)
    {
        if (bundle.HasItems && ViewModel.CanReceiveFiles) FilesForCopyRequested?.Invoke(this, new(bundle));
    }
    private void SendToNaming(FileCollectionBundle bundle)
    {
        if (bundle.HasItems && ViewModel.CanReceiveFiles) FilesForNamingRequested?.Invoke(this, new(bundle));
    }

    private async void AddToStaging_Click(object sender, RoutedEventArgs e)
    {
        if (choosing || !ViewModel.CanExportSelection) return;
        choosing = true;
        try
        {
            var report = await FileCollectionDialogs.ImportAsync(App.Workspace, ViewModel.ExportSelection(), this);
            if (report is not null) { ViewModel.ImportReport = report; ViewModel.InputFeedback = $"加入暂存区：{report.Summary}"; }
        }
        catch (Exception) { ViewModel.InputFeedback = "无法打开目标文件夹选择窗口，请稍后重试。"; }
        finally { choosing = false; }
    }

    private async void ImportFromStaging_Click(object sender, RoutedEventArgs e)
    {
        if (choosing || !AcceptsFileInput || !ViewModel.CanReceiveFiles) return;
        choosing = true;
        try
        {
            await FileCollectionDialogs.ImportFromAsync(App.Workspace, ViewModel, this);
        }
        catch (Exception ex) { ViewModel.InputFeedback = "暂时无法打开导入窗口：" + ex.Message; }
        finally { choosing = false; }
    }

    private async void QuickImportFromStaging_Requested(object? sender, StagingQuickImportEventArgs e)
    {
        if (choosing || !AcceptsFileInput || !ViewModel.CanReceiveFiles || !e.Bundle.HasItems) return;
        choosing = true;
        try
        {
            var report = await ViewModel.ImportBundleAsync(e.Bundle, ViewModel.CurrentFolderId, preserveFolders: true);
            if (!string.IsNullOrWhiteSpace(report.Summary))
                ViewModel.InputFeedback = $"从「{e.SourceLabel}」快捷导入：{report.Summary}";
        }
        catch (Exception) { ViewModel.InputFeedback = "快捷导入失败，请稍后重试。"; }
        finally { choosing = false; }
    }

    private async void ImportDetails_Click(object sender, RoutedEventArgs e)
    {
        if (choosing || !ViewModel.HasFooterMessage) return;
        choosing = true;
        try
        {
            var messages = new[] { ViewModel.InputFeedback, ViewModel.PersistenceMessage, ViewModel.UndoMessage }
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .ToArray();
            UIElement? customBody = ViewModel.HasImportDetails
                ? new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceCardBrush"),
                    BorderBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush"),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6),
                    Child = new ListView
                    {
                        ItemsSource = ViewModel.ImportReport.Items.OrderBy(item => item.Status switch
                        {
                            Core.Features.FileInput.FileImportStatus.Added => 2,
                            Core.Features.FileInput.FileImportStatus.Duplicate => 1,
                            _ => 0
                        }).ToArray(),
                        SelectionMode = ListViewSelectionMode.None,
                        MaxHeight = 280,
                        ItemTemplate = (DataTemplate)Resources["ImportResultTemplate"]
                    }
                }
                : null;
            await BentoDialog.ShowDetailsAsync(this, Settings.InterfaceText.Get("操作明细", "Operation details"),
                messages.Length > 0 ? string.Join("\n", messages) : null,
                entries: null, glyph: "\uE8FD", customBody: customBody);
        }
        catch (Exception) { ViewModel.InputFeedback = "暂时无法打开明细，请关闭其他弹窗后重试。"; }
        finally { choosing = false; }
    }

    private void FindFiles_Click(object sender, RoutedEventArgs e) => SearchRequested?.Invoke(this, EventArgs.Empty);
    private void SortColumn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<WorkspaceSortField>(tag, out var field))
            ViewModel?.ToggleSort(field);
    }
    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarqueeSelection.GetIsSelecting(FileList)) return;
        UpdateFileSelection(e.AddedItems.OfType<WorkspaceFile>().LastOrDefault());
    }
    private void Files_MarqueeCommitted(object? sender, EventArgs e) => UpdateFileSelection(FileList.SelectedItems.OfType<WorkspaceFile>().LastOrDefault());
    private void UpdateFileSelection(WorkspaceFile? current = null)
    {
        if (switchingView || ViewModel is null || ViewModel.IsRefreshingFiles) return;
        ViewModel.SetVisibleSelection(FileList.SelectedItems.OfType<WorkspaceFile>().ToArray(),
            current ?? FileList.SelectedItems.OfType<WorkspaceFile>().FirstOrDefault());
    }
    private async void Remove_Click(object sender, RoutedEventArgs e) => await RemoveSelectionAsync();
    private async void RemoveIslandSelection_Click(object sender, RoutedEventArgs e) => await RemoveSelectionAsync();
    private async void Remove_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (EditingText()) return; args.Handled = true; await RemoveSelectionAsync(); }
    private void SelectAll_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (EditingText()) return; FileList.SelectAll(); args.Handled = true; }
    private Task RemoveSelectionAsync() => RemoveItemsAsync(ViewModel.SelectedRows);

    private async Task RemoveItemsAsync(IReadOnlyList<WorkspaceFile> items)
    {
        if (!ViewModel.CanEditList || choosing || items.Count == 0) return;
        choosing = true;
        try
        {
            var hidden = Math.Max(0, items.Count - ViewModel.VisibleSelectedCount);
            if (hidden > 0 || App.Preferences.Current.ConfirmNonemptyGroup && items.Any(item => item.FolderId is { } id && ViewModel.FolderHasContents(id)))
            {
                var count = ViewModel.ExportItems(items).Files.Count;
                var confirmed = await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
                {
                    Title = hidden > 0 ? T($"移出全部 {items.Count:N0} 个勾选项？", $"Remove all {items.Count:N0} selected items?") : Settings.InterfaceText.Get("从列表移除文件夹及内容？", "Remove folders and contents from list?"),
                    Subtitle = hidden > 0 ? T(
                        $"其中 {hidden:N0} 项当前不可见。将移出所选引用及分组内容，原文件保留。可撤销。",
                        $"{hidden:N0} selected items are hidden. This removes references and group contents from the list. Originals are kept and you can undo.")
                        : Settings.InterfaceText.Get(
                        $"将移出所选文件夹及其中 {count:N0} 项。原文件和其他功能中的列表保留，可撤销本次操作。",
                        $"Removes selected folders and {count:N0} items from this list. Disk files remain untouched and you can undo."),
                    Glyph = "\uE74D",
                    Danger = false,
                    Badges = [new BentoDialogBadge(Settings.InterfaceText.Get($"涉及 {count:N0} 项", $"{count:N0} items"))],
                    PrimaryText = Settings.InterfaceText.Get("从列表移除", "Remove from list")
                });
                if (!confirmed) return;
            }
            ViewModel.RemoveFromList(items);
        }
        catch (Exception) { ViewModel.InputFeedback = "无法移出这些项目，请刷新列表后重试。"; }
        finally { choosing = false; }
    }
}
