using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FileAssistant.App.Features.Outputs;

public sealed partial class OutputsView : UserControl
{
    public OutputsViewModel ViewModel => App.Outputs;
    public event EventHandler<FileInputTransferEventArgs>? FilesForConversionRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForCopyRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForNamingRequested;
    public OutputsView()
    {
        InitializeComponent();
        Files.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(Files_DoubleTapped), true);
        Loaded += (_, _) => Inspector.ShowParameters(false, hideSingleTabHeader: true);
    }

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    private void OutputViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        IslandSecondary.Visibility = width < 660 ? Visibility.Collapsed : Visibility.Visible;
        IslandMore.Visibility = width < 660 ? Visibility.Visible : Visibility.Collapsed;
        OutputIslandSummaryText.Visibility = IslandDivider.Visibility = width < 450 ? Visibility.Collapsed : Visibility.Visible;
        IslandPrimary.Visibility = width < 270 ? Visibility.Collapsed : Visibility.Visible;
        MoreStage.Visibility = width < 270 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SearchText = "";
        ViewModel.TaskId = 0;
        FocusQuery();
    }

    private async void ClearRecords_Click(object sender, RoutedEventArgs e)
    {
        var count = ViewModel.TotalCount;
        if (count == 0 || !await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
        {
            Title = T($"清空全部 {count:N0} 条输出记录？", $"Clear all {count:N0} output records?"),
            Subtitle = T("所有任务的输出记录都将清空。磁盘上的文件会保留。", "This clears the history for every task. Files on disk are kept."),
            PrimaryText = T("清空记录", "Clear records"),
            AutomationId = "ClearOutputRecords"
        })) return;
        if (ViewModel.TotalCount == count) ViewModel.ClearRecordsCommand.Execute(null);
        else ViewModel.Feedback = "记录已变化，请重新确认。";
    }

    private void Files_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        bool pointer = e.TryGetPosition(Files, out var point);
        var source = pointer ? e.OriginalSource : FocusManager.GetFocusedElement(XamlRoot);
        var node = source as DependencyObject;
        while (node != null && node != Files && node is not ListViewItem)
            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
        if (node is not ListViewItem { Content: OutputEntry entry } container || !Files.Items.Contains(entry)) return;
        if (!Files.SelectedItems.Contains(entry))
        {
            Files.SelectedItems.Clear();
            Files.SelectedItems.Add(entry);
        }
        UpdateFileSelection();
        var selection = Files.SelectedItems.Cast<OutputEntry>().ToArray();
        var menu = new MenuFlyout();
        void Add(string label, RoutedEventHandler handler, bool single = false)
        {
            var item = new MenuFlyoutItem { Text = label, RequestedTheme = ActualTheme, IsEnabled = !single || selection.Length == 1 };
            item.Click += (s, args) =>
            {
                if (IsLoaded && Files.SelectedItems.Cast<OutputEntry>().SequenceEqual(selection))
                    handler(s, args);
            };
            menu.Items.Add(item);
        }
        Add(T("打开", "Open"), (_, _) => ViewModel.OpenCommand.Execute(null), true);
        Add(T("定位", "Show in folder"), (_, _) => ViewModel.RevealCommand.Execute(null), true);
        Add(T("复制路径", "Copy paths"), (_, _) => ViewModel.CopyPathCommand.Execute(null));
        Add(T("快速预览", "Quick Look"), async (_, _) =>
            await Preview.QuickLookDialog.ShowAsync(this, selection.Select(row => row.File).ToArray(), Array.IndexOf(selection, entry)));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(T("加入暂存区", "Add to Staging"), AddToStaging_Click);
        Add(T("批量改名", "Rename"), Rename_Click);
        Add(T("格式转换", "Convert"), Convert_Click);
        Add(T("复制整理", "Copy & organize"), Copy_Click);
        if (pointer) menu.ShowAt(Files, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = point });
        else menu.ShowAt(container);
        e.Handled = true;
    }
    public void FocusQuery() => Query.Focus(FocusState.Programmatic);
    private void ToggleDetails_Click(object sender, RoutedEventArgs e) => DetailsHost.IsPaneOpen = !DetailsHost.IsPaneOpen;
    private void ToggleSources_Click(object sender, RoutedEventArgs e) => SourcesHost.IsPaneOpen = !SourcesHost.IsPaneOpen;
    private void SourceTask_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var list = (ListView)sender;
        if (list.SelectedItem is SelectionOption source) ViewModel.TaskId = source.Value;
        else if (list.Items.Count > 0) list.SelectedIndex = 0;
    }

    private void Files_SelectionChanged(object sender, SelectionChangedEventArgs e)
    { if (!MarqueeSelection.GetIsSelecting(Files)) UpdateFileSelection(); }
    private void Files_MarqueeCommitted(object? sender, EventArgs e) => UpdateFileSelection();
    private void UpdateFileSelection() => ViewModel.SetSelection(Files.SelectedItems.Cast<OutputEntry>().ToArray());
    private async void Files_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        for (var element = e.OriginalSource as DependencyObject; element is not null && element != Files;
            element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is not ListViewItem { Content: OutputEntry entry }) continue;
            e.Handled = true;
            await FileActivation.OpenAsync(this, entry.File);
            break;
        }
    }
    private async void AddToStaging_Click(object sender, RoutedEventArgs e)
    {
        var report = await FileCollectionDialogs.ImportAsync(App.Workspace, Core.Features.FileCollections.FileCollectionBundle.FromFiles(ViewModel.SelectedFiles), this);
        if (report is not null) ViewModel.Feedback = report.Summary;
    }
    private void Convert_Click(object sender, RoutedEventArgs e) => FilesForConversionRequested?.Invoke(this, new(ViewModel.SelectedFiles));
    private void Copy_Click(object sender, RoutedEventArgs e) => FilesForCopyRequested?.Invoke(this, new(ViewModel.SelectedFiles));
    private void Rename_Click(object sender, RoutedEventArgs e) => FilesForNamingRequested?.Invoke(this, new(ViewModel.SelectedFiles));
    private void ConvertAll_Click(object sender, RoutedEventArgs e) { if (ViewModel.VisibleOutputFiles.Count > 0) FilesForConversionRequested?.Invoke(this, new(ViewModel.VisibleOutputFiles)); }
    private void CopyAll_Click(object sender, RoutedEventArgs e) { if (ViewModel.VisibleOutputFiles.Count > 0) FilesForCopyRequested?.Invoke(this, new(ViewModel.VisibleOutputFiles)); }
    private void RenameAll_Click(object sender, RoutedEventArgs e) { if (ViewModel.VisibleOutputFiles.Count > 0) FilesForNamingRequested?.Invoke(this, new(ViewModel.VisibleOutputFiles)); }
    private void CopyPath_Click(object sender, RoutedEventArgs e) => WorkspaceMotion.FlashCopied(sender as Button);
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => Files.SelectedItems.Clear();
}
