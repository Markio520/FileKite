using System.ComponentModel;
using FileAssistant.App.Features.Workspace;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.FileInput;

public sealed partial class FileInputView
{
    private bool showTiles;
    private bool foldersOpen;
    private bool? userFoldersOpen;
    private bool switchingView;
    private WorkspaceViewModel? displayModel;
    private long cascadeUntilTicks;
    private int lastVisibleCount;
    private int lastIslandSelectionCount;

    private bool EffectiveFoldersOpen => HasFolderSidebar && (userFoldersOpen ?? (ShowAlternateContent
        ? wasCompact != true
        : ViewModel?.HasCustomFolders == true && wasCompact != true));

    private void AttachDisplayModel()
    {
        if (!IsLoaded || ReferenceEquals(displayModel, ViewModel)) return;
        DetachDisplayModel();
        displayModel = ViewModel;
        if (displayModel is null) return;
        userFoldersOpen = null;
        LoadPaneWidths(displayModel.Purpose);
        displayModel.PropertyChanged += DisplayModelChanged;
        displayModel.ReferencesRemoved += ShowRemoval;
        Controls.WorkspaceLocalization.LanguageChanged += UpdateFeedbackLabels;
        UpdateFeedbackLabels(null, EventArgs.Empty);
        displayModel.VisibleFilesRefreshed += RestoreVisibleSelection;
        lastVisibleCount = displayModel.VisibleFiles.Count;
        lastIslandSelectionCount = displayModel.SelectionCount;
        Controls.WorkspaceMotion.AnimateSpringIsland(FloatingActionIsland, displayModel.ShowFloatingIsland);
        ResetFolderNavigation();
        UpdateFolderNavigation();
        UpdateFoldersWidth();
    }

    private void DetachDisplayModel()
    {
        if (displayModel is not null) { displayModel.PropertyChanged -= DisplayModelChanged; displayModel.VisibleFilesRefreshed -= RestoreVisibleSelection; }
        if (displayModel is not null) displayModel.ReferencesRemoved -= ShowRemoval;
        Controls.WorkspaceLocalization.LanguageChanged -= UpdateFeedbackLabels;
        displayModel = null;
    }

    private void DisplayModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WorkspaceViewModel.InvalidCount) or nameof(WorkspaceViewModel.CanRetrySave)) UpdateFeedbackLabels(sender, EventArgs.Empty);
        if (e.PropertyName == nameof(WorkspaceViewModel.ImportReport)) ShowImportIssues();
        if (e.PropertyName == nameof(WorkspaceViewModel.SelectedRows)) RestoreVisibleSelection(sender, EventArgs.Empty);
        if (e.PropertyName == nameof(WorkspaceViewModel.ShowFloatingIsland))
            Controls.WorkspaceMotion.AnimateSpringIsland(FloatingActionIsland, ViewModel.ShowFloatingIsland);
        if (e.PropertyName == nameof(WorkspaceViewModel.SelectionCount))
        {
            var next = ViewModel.SelectionCount;
            if (next > 0 && next != lastIslandSelectionCount) Controls.WorkspaceMotion.PlayPopBounce(IslandSummaryBadge, 1.16f);
            lastIslandSelectionCount = next;
        }
        if (e.PropertyName == nameof(WorkspaceViewModel.CollectionRevision) ||
            e.PropertyName == nameof(WorkspaceViewModel.BatchSummary) && ViewModel.HasSamples)
        {
            var count = ViewModel.VisibleFiles.Count;
            if (count > lastVisibleCount) cascadeUntilTicks = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 2;
            lastVisibleCount = count;
            QueueFolderNavigationUpdate();
            UpdateFoldersWidth();
        }
    }

    private void FileList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.ItemContainer is null) return;
        if (showTiles) Controls.WorkspaceMotion.AttachHoverLift(args.ItemContainer, -3f);
        if (System.Diagnostics.Stopwatch.GetTimestamp() < cascadeUntilTicks && args.ItemIndex < 12)
            Controls.WorkspaceMotion.PlayCascadeItemEntrance(args.ItemContainer, args.ItemIndex);
    }

    private void RestoreVisibleSelection(object? sender, EventArgs e)
    {
        if (switchingView || ViewModel.IsRefreshingFiles) return;
        switchingView = true;
        try
        {
            var desired = ViewModel.VisibleFiles.Where(ViewModel.IsRowSelected).ToHashSet();
            var current = FileList.SelectedItems.OfType<WorkspaceFile>().ToHashSet();
            foreach (var old in FileList.SelectedItems.OfType<WorkspaceFile>().ToArray())
                if (!desired.Contains(old)) FileList.SelectedItems.Remove(old);
            foreach (var row in desired) if (!current.Contains(row)) FileList.SelectedItems.Add(row);
        }
        finally { switchingView = false; }
    }

    private void ToggleFolderDrawer_Click(object sender, RoutedEventArgs e) => SetFoldersOpen(!EffectiveFoldersOpen, explicitChoice: true);
    private void CollapseFolders_Click(object sender, RoutedEventArgs e) => SetFoldersOpen(false, explicitChoice: true);
    private void ExpandFolders_Click(object sender, RoutedEventArgs e) => SetFoldersOpen(true, explicitChoice: true);

    private void DrawerToggle_DragOver(object sender, DragEventArgs e)
    {
        if (!EffectiveFoldersOpen && CanDrop(e.DataView, Guid.Empty)) SetFoldersOpen(true, explicitChoice: true);
        FolderTree_DragOver(sender, e);
    }

    private void SetFoldersOpen(bool open, bool explicitChoice = false)
    {
        if (explicitChoice) userFoldersOpen = open;
        foldersOpen = EffectiveFoldersOpen;
        UpdateFoldersWidth();
    }

    private void CollapseInspector_Click(object sender, RoutedEventArgs e) => DetailsHost.IsPaneOpen = false;
    private void ExpandInspector_Click(object sender, RoutedEventArgs e) => DetailsHost.IsPaneOpen = true;
    private void ListMode_Click(object sender, RoutedEventArgs e) => SetFileView(false);
    public void ShowListView() => SetFileView(false);
    private void TileMode_Click(object sender, RoutedEventArgs e) => SetFileView(true);

    private void SetFileView(bool tiles)
    {
        var template = (DataTemplate)Resources[tiles ? "FileTileTemplate" : "FileTableTemplate"];
        ListModeButton.IsChecked = !tiles;
        TileModeButton.IsChecked = tiles;
        if (showTiles == tiles && ReferenceEquals(FileList.ItemTemplate, template)) return;
        var selection = FileList.SelectedItems.OfType<WorkspaceFile>().ToArray();
        switchingView = true;
        try
        {
            showTiles = tiles;
            TileSortButton.Visibility = tiles ? Visibility.Visible : Visibility.Collapsed;
            FilesHeader.Visibility = tiles ? Visibility.Collapsed : Visibility.Visible;
            FilesHeaderRow.Height = tiles ? new GridLength(0) : GridLength.Auto;
            FilesViewport.HorizontalScrollMode = tiles ? ScrollMode.Disabled : ScrollMode.Enabled;
            FilesViewport.HorizontalScrollBarVisibility = tiles ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            TableContent.MinWidth = tiles ? 0 : ColumnWidths.MinimumTableWidth;
            FileList.ItemTemplate = template;
            FileList.ItemsPanel = (ItemsPanelTemplate)Resources[tiles ? "FileTilePanel" : "FileTablePanel"];
            FileList.ItemContainerStyle = (Style)Application.Current.Resources[tiles ? "WorkspaceTileItemStyle" : "WorkspaceListItemStyle"];
            foreach (var item in selection)
                if (FileList.Items.Contains(item) && !FileList.SelectedItems.Contains(item)) FileList.SelectedItems.Add(item);
        }
        finally { switchingView = false; }
        DispatcherQueue.TryEnqueue(UpdateTileWidth);
    }

    private bool tileHeightPending;
    private void TileEditor_Loaded(object sender, RoutedEventArgs e)
    {
        var editor = (TextBox)sender;
        if (editor.GetValue(EditorCallbackProperty) is null)
            editor.SetValue(EditorCallbackProperty, editor.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => QueueTileHeight()));
        QueueTileHeight();
    }

    private static readonly DependencyProperty EditorCallbackProperty = DependencyProperty.RegisterAttached(
        "EditorCallback", typeof(object), typeof(FileInputView), new PropertyMetadata(null));

    private void TileEditor_Unloaded(object sender, RoutedEventArgs e)
    {
        var editor = (TextBox)sender;
        if (editor.GetValue(EditorCallbackProperty) is not long token) return;
        editor.UnregisterPropertyChangedCallback(VisibilityProperty, token);
        editor.ClearValue(EditorCallbackProperty);
    }

    private void QueueTileHeight()
    {
        if (tileHeightPending || !showTiles) return;
        tileHeightPending = DispatcherQueue.TryEnqueue(() =>
        {
            tileHeightPending = false;
            UpdateTileWidth();
        });
    }

    private void TileSort_Opening(object sender, object args)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        void Add(WorkspaceSortField field, string label)
        {
            var current = ViewModel.SortField == field;
            var item = new MenuFlyoutItem
            {
                Text = label + (current ? field == WorkspaceSortField.Default ? " ✓" : ViewModel.SortDescending ? " ↓" : " ↑" : ""),
                Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"]
            };
            item.Click += (_, _) => ViewModel.ToggleSort(field);
            menu.Items.Add(item);
        }
        Add(WorkspaceSortField.Default, T("默认顺序", "Default order"));
        Add(WorkspaceSortField.Name, T("文件名", "Name"));
        Add(WorkspaceSortField.Type, T("类型", "Type"));
        Add(WorkspaceSortField.Size, T("大小", "Size"));
    }

    private void UpdateIslandWidth(double width)
    {
        bool compact = width < (Settings.InterfaceText.IsEnglish ? 800 : 640);
        IslandSecondary.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        IslandOverflow.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        IslandSummaryText.MaxWidth = compact ? Math.Clamp(width - 250, 40, 230) : 190;
    }

    private void IslandOverflow_Opening(object sender, object args)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        void Add(string text, RoutedEventHandler click, bool enabled)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled, Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"] };
            item.Click += click;
            menu.Items.Add(item);
        }
        Add(T("快速预览", "Quick Look"), QuickLook_Click, ViewModel.CanPreviewSelection);
        if (ViewModel.IsFunctionInput) Add(T("加入暂存", "Add to staging"), AddToStaging_Click, ViewModel.CanExportSelection);
        if (ViewModel.IsNotConversionInput) Add(T("转格式", "Convert"), ConvertSelected_Click, ViewModel.CanExportSelection);
        if (ViewModel.IsNotRenameInput) Add(T("批量改名", "Batch rename"), RenameSelected_Click, ViewModel.CanExportSelection);
        if (ViewModel.IsNotCopyInput) Add(T("复制整理", "Copy and organize"), SendSelected_Click, ViewModel.CanExportSelection);
    }

    private void FileList_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTileWidth();
    private void UpdateTileWidth()
    {
        if (!showTiles || FileList.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        var width = Math.Max(1, FileList.ActualWidth - 18);
        var columns = Math.Max(1, (int)(width / 184));
        panel.ItemWidth = Math.Floor(width / columns);
        panel.ItemHeight = ViewModel.Purpose == WorkspaceInputPurpose.Rename ? ViewModel.VisibleFiles.Any(x => x.NamePreview.CanEditName) ? 280 : 234
            : ViewModel.Purpose is WorkspaceInputPurpose.Copy or WorkspaceInputPurpose.Conversion ? 234 : 192;
    }
}
