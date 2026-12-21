using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;

namespace FileAssistant.App.Features.Search;

public sealed partial class SearchView : UserControl
{
    private async void PresetName_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        if (ViewModel.SavePresetCommand.CanExecute(null)) await ViewModel.SavePresetCommand.ExecuteAsync(null);
    }

    private bool active, composingQuery;
    private bool choosingFolder;
    private object? savedResults;
    private double savedVerticalOffset;
    private double savedHorizontalOffset;
    private int lastSearchSelCount;
    private SearchResultItem[]? indexSelection;
    private SearchResultItem? indexDetail;
    private double indexOffset;
    private ScrollViewer? resultScroll;
    private SearchResultItem? scrollAnchor;
    private int anchorIndex;
    private double priorOffset;
    private bool restoringScroll;
    private int activation;
    public SearchViewModel ViewModel => App.Search;
    public event EventHandler<FileInputTransferEventArgs>? FilesForConversionRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForCopyRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForNamingRequested;

    public SearchView()
    {
        InitializeComponent();
        ResultsList.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(Results_DoubleTapped), true);
        Loaded += (_, _) =>
        {
            ResultsList.ApplyTemplate();
            resultScroll = FindScrollViewer(ResultsList);
            if (resultScroll is not null) resultScroll.ViewChanged += ResultScrollChanged;
            ViewModel.ReadSelection = ReadSelection;
            ViewModel.PropertyChanged += SearchState_Changed;
            ViewModel.IndexRowsChanging += SaveIndexSelection;
            ViewModel.IndexRowsChanged += RestoreIndexSelection;
            WorkspaceLocalization.LanguageChanged += SearchLanguage_Changed;
            UpdatePresetPrompt();
            UpdateSearchChrome();
            if (active) StartLocationNavigation();
        };
        Unloaded += (_, _) =>
        {
            if (resultScroll is not null) resultScroll.ViewChanged -= ResultScrollChanged;
            resultScroll = null;
            if (ViewModel.ReadSelection == ReadSelection) ViewModel.ReadSelection = null;
            ViewModel.PropertyChanged -= SearchState_Changed;
            ViewModel.IndexRowsChanging -= SaveIndexSelection;
            ViewModel.IndexRowsChanged -= RestoreIndexSelection;
            WorkspaceLocalization.LanguageChanged -= SearchLanguage_Changed;
            StopLocationNavigation();
        };
    }

    private IReadOnlyList<SearchResultItem> ReadSelection() => ResultsList.SelectedItems.OfType<SearchResultItem>().ToArray();

    private void ResultScrollChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (resultScroll is not { } scroll) return;
        var previous = priorOffset;
        priorOffset = scroll.VerticalOffset;
        if (!active || restoringScroll || indexSelection is not null || ViewModel.HasPageError ||
            scroll.ScrollableHeight <= 0 || MarqueeSelection.GetIsSelecting(ResultsList)) return;
        if (priorOffset > previous && scroll.ScrollableHeight - priorOffset <= 160 && ViewModel.CanLoadMore)
            ViewModel.LoadMoreCommand.Execute(null);
        else if (priorOffset < previous && priorOffset <= 160 && ViewModel.CanLoadPrevious)
            ViewModel.LoadPreviousCommand.Execute(null);
    }

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);
    private void UpdatePresetPrompt()
    {
        // Only the first row is UI text. The remaining rows are user-defined names.
        ViewModel.PresetOptions[0] = new(-1, T("选择常用条件", "Choose a saved search"));
        PresetPicker.RefreshDisplayOptions();
    }

    private void SearchLanguage_Changed(object? sender, EventArgs e)
    {
        UpdatePresetPrompt();
        if (LocationsTree.RootNodes.Count >= 2)
        {
            LocationsTree.RootNodes[0].Content = new SearchLocationNode(T("全部索引", "All indexed"), "", "\uE774", Scope: SearchScope.Everything);
            LocationsTree.RootNodes[1].Content = new SearchLocationNode(T("文件暂存区", "Staging area"), "", "\uE8B7", Scope: SearchScope.Batch);
        }
        UpdateSearchChrome();
    }
    public void Activate(bool focusQuery = true)
    {
        active = true;
        var current = ++activation;
        ViewModel.Activate();
        StartLocationNavigation();
        if (focusQuery) QueryBox.Focus(FocusState.Programmatic);
        // Restore after the collapsed page has been measured, only for the same result collection.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!active || activation != current || !ReferenceEquals(savedResults, ViewModel.Results)) return;
            ResultsList.UpdateLayout();
            restoringScroll = true;
            priorOffset = savedVerticalOffset;
            (resultScroll ?? FindScrollViewer(ResultsList))?.ChangeView(null, savedVerticalOffset, null, true);
            ResultsViewport.ChangeView(savedHorizontalOffset, null, null, true);
            savedResults = null;
            DispatcherQueue.TryEnqueue(() => restoringScroll = false);
        });
    }
    public void Deactivate()
    {
        if (!active) return;
        active = false;
        savedResults = ViewModel.Results;
        savedVerticalOffset = (resultScroll ?? FindScrollViewer(ResultsList))?.VerticalOffset ?? 0;
        savedHorizontalOffset = ResultsViewport.HorizontalOffset;
        ViewModel.Deactivate();
        StopLocationNavigation();
    }

    internal bool ReleaseCachedResults()
    {
        savedResults = null;
        return ViewModel.ReleaseCachedResults();
    }
    public void FocusQuery() => QueryBox.Focus(FocusState.Programmatic);
    private void ToggleDetails_Click(object sender, RoutedEventArgs e) => ViewModel.ShowDetails = !ViewModel.ShowDetails;
    private void ToggleSources_Click(object sender, RoutedEventArgs e) => SourcesHost.IsPaneOpen = !SourcesHost.IsPaneOpen;

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (choosingFolder) return;
        choosingFolder = true;
        AddFolderButton.IsEnabled = false;
        try
        {
            var paths = await FileInputSources.PickFolderAsync();
            if (paths.Count > 0) ViewModel.UseFolder(paths[0]);
        }
        catch (Exception) { ViewModel.Feedback = "无法打开文件夹选择器，请重试，或从左侧目录导航选择文件夹。"; }
        finally
        {
            choosingFolder = false;
            AddFolderButton.IsEnabled = true;
            if (active) AddFolderButton.Focus(FocusState.Programmatic);
        }
    }
    private void Results_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (indexSelection is not null || MarqueeSelection.GetIsSelecting(ResultsList)) return;
        UpdateResultSelection(e.AddedItems.OfType<SearchResultItem>().LastOrDefault());
    }

    private void SaveIndexSelection()
    {
        indexSelection = ResultsList.SelectedItems.OfType<SearchResultItem>().ToArray();
        indexDetail = ViewModel.SelectedItem;
        indexOffset = resultScroll?.VerticalOffset ?? 0;
        anchorIndex = (ResultsList.ItemsPanelRoot as ItemsStackPanel)?.FirstVisibleIndex ?? -1;
        if (ViewModel.PreviousPageAnchor is { } ordinary) anchorIndex = Math.Max(ordinary, anchorIndex);
        scrollAnchor = anchorIndex >= 0 && anchorIndex < ViewModel.Results.Count ? ViewModel.Results[anchorIndex] : null;
    }

    private void RestoreIndexSelection()
    {
        if (indexSelection is null) return;
        try
        {
            if (indexSelection.Length > 0 || ResultsList.SelectedItems.Count > 0)
            {
                // WinUI can drop selected items on an ObservableCollection.Move.
                var wanted = indexSelection.ToHashSet();
                wanted.IntersectWith(ViewModel.Results);
                var selected = ResultsList.SelectedItems.OfType<SearchResultItem>().ToHashSet();
                foreach (var row in selected)
                    if (!wanted.Contains(row)) ResultsList.SelectedItems.Remove(row);
                foreach (var row in wanted)
                    if (!selected.Contains(row)) ResultsList.SelectedItems.Add(row);
                var detail = indexDetail is not null && wanted.Contains(indexDetail) ? indexDetail : wanted.FirstOrDefault();
                if (ViewModel.SelectedItem != detail || ViewModel.SelectionCount != wanted.Count || lastSearchSelCount != wanted.Count)
                    UpdateResultSelection(detail);
            }
            if (resultScroll is not { } scroll) return;
            var next = scrollAnchor is null ? -1 : ViewModel.Results.IndexOf(scrollAnchor);
            if (next >= 0 && next != anchorIndex && (indexOffset > 0 || ViewModel.PreviousPageAnchor.HasValue))
            {
                // Keep the same realized file under the pointer when recycling a page.
                var height = ResultsList.ContainerFromIndex(anchorIndex) is ListViewItem row && row.ActualHeight > 0
                    ? row.ActualHeight + row.Margin.Top + row.Margin.Bottom : 42;
                indexOffset = Math.Max(0, indexOffset + (next - anchorIndex) * height);
            }
            scrollAnchor = null;
            ResultsList.UpdateLayout();
            if (Math.Abs(scroll.VerticalOffset - indexOffset) > 0.5)
            {
                restoringScroll = true;
                scroll.ChangeView(null, indexOffset, null, true);
                DispatcherQueue.TryEnqueue(() => restoringScroll = false);
            }
        }
        finally { indexSelection = null; indexDetail = null; }
    }
    private void Results_MarqueeCommitted(object? sender, EventArgs e) => UpdateResultSelection(ResultsList.SelectedItems.OfType<SearchResultItem>().LastOrDefault());
    private void UpdateResultSelection(SearchResultItem? current = null)
    {
        var prev = lastSearchSelCount;
        ViewModel.SelectionCount = ResultsList.SelectedItems.Count;
        ViewModel.SelectedItem = current ?? ResultsList.SelectedItems.OfType<SearchResultItem>().FirstOrDefault();
        lastSearchSelCount = ViewModel.SelectionCount;
        WorkspaceMotion.AnimateSpringIsland(SearchFloatingIsland, ViewModel.HasSelection);
        if (lastSearchSelCount > 0 && lastSearchSelCount != prev)
            WorkspaceMotion.PlayPopBounce(SearchIslandSummaryText, 1.14f);
    }

    private async void QuickLookSearch_Click(object sender, RoutedEventArgs e) => await OpenSearchQuickLookAsync();

    public async Task RunShortcutAsync(ShortcutAction action)
    {
        switch (action)
        {
            case ShortcutAction.QuickLook when ViewModel.CanUseResults:
            case ShortcutAction.Compare when ViewModel.CanUseResults:
                await OpenSearchQuickLookAsync(action == ShortcutAction.Compare);
                break;
            case ShortcutAction.Refresh:
                RefreshLocations();
                if (ViewModel.RefreshCommand.CanExecute(null)) await ViewModel.RefreshCommand.ExecuteAsync(null);
                break;
            case ShortcutAction.Filter:
                FocusQuery();
                break;
        }
    }

    private async Task OpenSearchQuickLookAsync(bool compare = false)
    {
        var selected = SelectedSearchFiles();
        if (selected.Length > 0) await Preview.QuickLookDialog.ShowAsync(this, selected, 0, compare: compare, contentQuery: ViewModel.PreviewContent);
    }
    private async void Add_Click(object sender, RoutedEventArgs e) => await ViewModel.AddSelectionAsync(ResultsList.SelectedItems.OfType<SearchResultItem>().ToArray());
    internal SearchFile[] SelectedSearchFiles() => ResultsList.SelectedItems.OfType<SearchResultItem>().Select(item => item.File).ToArray();
    private void ConvertSelection_Click(object sender, RoutedEventArgs e)
    { if (SelectedSearchFiles() is { Length: > 0 } files) FilesForConversionRequested?.Invoke(this, new(files)); }
    private void RenameSelection_Click(object sender, RoutedEventArgs e)
    { if (SelectedSearchFiles() is { Length: > 0 } files) FilesForNamingRequested?.Invoke(this, new(files)); }
    private void CopySelectionToOrganize_Click(object sender, RoutedEventArgs e)
    { if (SelectedSearchFiles() is { Length: > 0 } files) FilesForCopyRequested?.Invoke(this, new(files)); }
    private void CopyPathSelection_Click(object sender, RoutedEventArgs e)
    {
        var items = ResultsList.SelectedItems.OfType<SearchResultItem>().ToArray();
        if (items.Length == 0) return;
        ViewModel.CopySelection(items, false);
        Controls.WorkspaceMotion.FlashCopied(sender as Button);
    }
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => ResultsList.SelectedItems.Clear();
    private void OpenSelected_Click(object sender, RoutedEventArgs e) { if (ViewModel.SelectedItem is { } item) ViewModel.OpenFile(item); }
    private void RevealSelected_Click(object sender, RoutedEventArgs e) { if (ViewModel.SelectedItem is { } item) ViewModel.OpenLocation(item); }
    private void ResultsHeader_SizeChanged(object sender, SizeChangedEventArgs e) => ResultsHeaderRow.Height = new GridLength(e.NewSize.Height);
    private void ResultsViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        ViewModel.ColumnWidths.FitViewport(width);
        IslandSecondary.Visibility = SearchSelectHint.Visibility = width < 720 ? Visibility.Collapsed : Visibility.Visible;
        IslandMore.Visibility = width < 720 ? Visibility.Visible : Visibility.Collapsed;
        SearchIslandSummaryText.Visibility = IslandDivider.Visibility = width < 450 ? Visibility.Collapsed : Visibility.Visible;
        IslandPrimary.Visibility = width < 270 ? Visibility.Collapsed : Visibility.Visible;
        MorePreview.Visibility = width < 270 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Column_ResizeRequested(object? sender, double delta)
        => ViewModel.ColumnWidths.Resize((string)((FrameworkElement)sender!).Tag, delta);

    private ListViewItem? ResultContainer(object? source)
    {
        var element = source as DependencyObject;
        while (element is not null && element != ResultsList)
        {
            if (element is ListViewItem container) return container;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private void Results_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (!ViewModel.CanUseResults) return;
        var pointer = e.TryGetPosition(ResultsList, out var position);
        var container = ResultContainer(pointer ? e.OriginalSource : FocusManager.GetFocusedElement(XamlRoot));
        var target = container?.Content as SearchResultItem ?? (pointer ? null : ViewModel.SelectedItem);
        if (target is null || !ViewModel.Results.Contains(target)) return;
        if (!ResultsList.SelectedItems.Contains(target))
        {
            ResultsList.SelectedItems.Clear();
            ResultsList.SelectedItems.Add(target);
        }
        var selection = ResultsList.SelectedItems.OfType<SearchResultItem>().ToArray();
        var menu = new MenuFlyout();
        MenuFlyoutItem Item(string text, string glyph, Action action, bool enabled = true, string keys = "")
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled, KeyboardAcceleratorTextOverride = keys };
            item.Click += (_, _) => { if (active && ViewModel.IsCurrentSelection(selection)) action(); };
            return item;
        }
        menu.Items.Add(Item(target.File.IsFolder ? T("打开文件夹", "Open folder") : T("打开文件", "Open file"), "\uE8E5", () => ViewModel.OpenFile(target), selection.Length == 1, "Enter"));
        menu.Items.Add(Item(T("快速预览", "Quick Look"), "\uE890", async () => await OpenSearchQuickLookAsync(), selection.Length > 0, App.Preferences.Current.Shortcuts.QuickLook));
        menu.Items.Add(Item(Checksums.ChecksumDialog.Title, "\uE9D9", async () =>
            await Checksums.ChecksumDialog.ShowAsync(this, selection.Select(row => row.File)), selection.Any(row => !row.File.IsFolder)));
        menu.Items.Add(Item(T("打开所在文件夹", "Open containing folder"), "\uED25", () => ViewModel.OpenLocation(target), selection.Length == 1, "Ctrl+Enter"));
        menu.Items.Add(Item(target.File.IsFolder ? T("在此目录查重", "Find duplicates here") : T("查找相同副本", "Find duplicate copies"), "\uE721",
            () => App.ShowDuplicates(target.File.IsFolder ? target.File.FullPath : null, target.File.IsFolder ? null : target.File.FullPath), selection.Length == 1));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(T("复制完整路径", "Copy full path"), "\uE8C8", () => ViewModel.CopySelection(selection, false), keys: "Ctrl+C"));
        menu.Items.Add(Item(T("复制文件名", "Copy file name"), "\uE8A5", () => ViewModel.CopySelection(selection, true)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item(T("加入暂存区", "Add to Staging"), "\uE710", async () => await ViewModel.AddSelectionAsync(selection), ViewModel.CanAdd, "Ctrl+S"));
        menu.Items.Add(Item(T("用于格式转换", "Send to Convert"), "\uE8AB", () => FilesForConversionRequested?.Invoke(this, new(selection.Select(item => item.File).ToArray()))));
        menu.Items.Add(Item(T("用于批量改名", "Send to Rename"), "\uE70F", () => FilesForNamingRequested?.Invoke(this, new(selection.Select(item => item.File).ToArray()))));
        menu.Items.Add(Item(T("用于复制与整理", "Send to Copy & organize"), "\uE8C8", () => FilesForCopyRequested?.Invoke(this, new(selection.Select(item => item.File).ToArray()))));
        menu.Items.Add(Item(T("加入清理清单", "Add to Cleanup"), "\uE74D", () => App.Cleanup.AddPaths(selection.Select(item => item.File.FullPath), navigate: true), App.LoadedCleanup?.IsBusy != true));
        if (pointer) menu.ShowAt(ResultsList, new FlyoutShowOptions { Position = position });
        else menu.ShowAt(container ?? (FrameworkElement)ResultsList);
        e.Handled = true;
    }

    private async void Results_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!ViewModel.CanUseResults || ResultContainer(e.OriginalSource)?.Content is not SearchResultItem item) return;
        e.Handled = true;
        if (item.File.IsFolder) ViewModel.OpenFile(item);
        else await FileActivation.OpenAsync(this, item.File, ViewModel.PreviewContent);
    }
    private void Open_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (ResultsList.SelectedItems.Count == 1 && ViewModel.SelectedItem is { } item) ViewModel.OpenFile(item);
        e.Handled = true;
    }
    private async void ResultAction_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (!active || !ViewModel.CanUseResults || ResultsList.SelectedItems.Count == 0) return;
        e.Handled = true;
        if (sender.Key == Windows.System.VirtualKey.C) ViewModel.CopySelection(ReadSelection(), false);
        else if (sender.Key == Windows.System.VirtualKey.S) await ViewModel.AddSelectionAsync(ReadSelection());
        else if (ResultsList.SelectedItems.Count == 1 && ViewModel.SelectedItem is { } item) ViewModel.OpenLocation(item);
    }
    private void SortHeader_Click(object sender, RoutedEventArgs e) => ViewModel.SortBy((SearchSort)int.Parse((string)((Button)sender).Tag));
    private void ClearDate_Click(object sender, RoutedEventArgs e)
    {
        if ((string)((Button)sender).Tag == "From") ViewModel.CustomDateFrom = null;
        else ViewModel.CustomDateThrough = null;
    }
    private void SelectAll_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { ResultsList.SelectAll(); args.Handled = true; }
    private void Refresh_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { if (ViewModel.RefreshCommand.CanExecute(null)) ViewModel.RefreshCommand.Execute(null); RefreshLocations(); args.Handled = true; }
    private void Results_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || composingQuery) return;
        if (ViewModel.IsBusy) ViewModel.CancelCommand.Execute(null);
        else ResultsList.SelectedItems.Clear();
        QueryBox.Focus(FocusState.Keyboard);
        e.Handled = true;
    }

    private void Query_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (composingQuery) return;
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            Results_PreviewKeyDown(sender, e);
            return;
        }
        if (e.Key != Windows.System.VirtualKey.Down || !ViewModel.CanUseResults || ResultsList.Items.Count == 0) return;
        e.Handled = true;
        if (ResultsList.SelectedIndex < 0) ResultsList.SelectedIndex = 0;
        var item = ResultsList.SelectedItem;
        ResultsList.ScrollIntoView(item);
        ResultsList.UpdateLayout();
        if (ResultsList.ContainerFromItem(item) is ListViewItem row) row.Focus(FocusState.Keyboard);
        else ResultsList.Focus(FocusState.Keyboard);
    }

    private void Query_CompositionStarted(TextBox sender, TextCompositionStartedEventArgs args) =>
        ViewModel.SetInputComposition(composingQuery = true);
    private void Query_CompositionEnded(TextBox sender, TextCompositionEndedEventArgs args) => ViewModel.SetInputComposition(composingQuery = false);
}
