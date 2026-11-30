using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Duplicates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FileAssistant.App.Features.Duplicates;

public sealed partial class DuplicateView : UserControl
{
    private const string LeftWidthPreferenceKey = "Duplicates.LeftPane";
    private const double DefaultLeftWidth = 204;
    private const double MinLeftWidth = 156;
    private const double MaxLeftWidth = 300;
    private const int PageSize = 60;

    private string scopePath = "";
    private string? referenceFile;
    private string queryText = "";
    private int selectedCategory; // 0 = all, 1..4 = CleanupKind + 1
    private string? selectedLocationRoot;
    private int sortMode; // 0 = reclaim desc, 1 = count desc, 2 = size desc, 3 = name asc
    private bool galleryMode;
    private bool leftPaneOpen = true;
    private double? preferredLeftWidth = App.PaneWidths.GetWidth(LeftWidthPreferenceKey);
    private bool syncingSelection;

    private CancellationTokenSource? operation, pairLifetime, heroLifetime;
    private CancellationTokenSource visuals = new();
    private readonly Dictionary<string, DuplicateArtwork> thumbnails = new(StringComparer.Ordinal);
    private Task running = Task.CompletedTask;
    private readonly DuplicateScanner scanner = new(exactCachePath: Path.Combine(App.ProfileDirectory, "duplicate-hashes.v1.bin"));
    private IReadOnlyList<DuplicateGroup> groups = [];
    private CleanupGroup[] review = [], filtered = [];
    private int groupPage;
    private DuplicateGroupRow? selectedGroup;
    private DuplicateCopyRow[] selectedCopies = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer filterTimer;
    private string[] priorityDirs = [];
    private bool active, recycling;
    private int navigation;

    public DuplicateView()
    {
        InitializeComponent();
        filterTimer = DispatcherQueue.CreateTimer();
        filterTimer.Interval = TimeSpan.FromMilliseconds(120);
        filterTimer.IsRepeating = false;
        filterTimer.Tick += (_, _) => { if (active && operation is null && HasResults) ApplyFiltersAndShowPage(0); };
        Mode.ItemsSource = new[] { new SelectionOption(0, "精确重复文件") };
        KeepRule.ItemsSource = new[]
        {
            new SelectionOption(0, "智能保留原件"),
            new SelectionOption(1, "最新修改"),
            new SelectionOption(2, "最早创建"),
            new SelectionOption(3, "最短路径"),
            new SelectionOption(4, "目录优先")
        };
        SortMenu.ItemsSource = new[]
        {
            new SelectionOption(0, "可释放空间 ↓"),
            new SelectionOption(1, "副本数量 ↓"),
            new SelectionOption(2, "单份大小 ↓"),
            new SelectionOption(3, "文件名称 A-Z")
        };

        Similarity.ValueChanged += (_, _) =>
        {
            Percent.Text = $"{(int)Similarity.Value}%";
            InvalidateScopeIfIdle();
        };
        ActualThemeChanged += (_, _) =>
        {
            RebuildLeftScopeNav();
            if (HasResults) RebuildLeftFilterNav();
            RenderPair();
        };
        Loaded += (_, _) =>
        {
            ApplyLeftPaneGeometry();
            RebuildLeftScopeNav();
            UpdateScopeDisplays();
        };
    }

    private bool HasResults => review.Length > 0 && ReceiptStage.Visibility != Visibility.Visible;

    private void InvalidateScopeIfIdle()
    {
        if (operation is null && groups.Count > 0) ResetToEmpty();
    }

    internal async Task OpenScopeAsync(string? directory, string? file, bool start)
    {
        int revision = ++navigation;
        if (!recycling) operation?.Cancel();
        await running;
        if (revision != navigation || App.Stopping.IsCancellationRequested) return;

        referenceFile = file;
        scopePath = file ?? directory ?? "";
        if (file is not null) Mode.SelectedValue = 0;
        Mode.IsEnabled = file is null;
        SearchFilterBox.Text = scopePath;
        ModeChanged(null, EventArgs.Empty);
        UpdateScopeDisplays();
        if (start) StartScan();
    }

    internal void SetVisible(bool value)
    {
        if (active == value) return;
        active = value;
        if (!active)
        {
            filterTimer.Stop();
            Expanded.Visibility = Visibility.Collapsed;
            ClearVisuals();
            selectedGroup = null;
            selectedCopies = [];
            ResultList.ItemsSource = GalleryStage.ItemsSource = CopiesList.ItemsSource = null;
            if (operation is null) scanner.TrimDriveCache();
        }
        else
        {
            RebuildLeftScopeNav();
            if (HasResults) ShowPage(groupPage);
        }
    }

    internal async Task StopAsync()
    {
        ++navigation;
        operation?.Cancel();
        if (active) SetVisible(false);
        else ClearVisuals();
        await running;
        scanner.TrimDriveCache();
    }

    private void ClearVisuals()
    {
        visuals.Cancel();
        visuals.Dispose();
        visuals = new();
        thumbnails.Clear();
        pairLifetime?.Cancel();
        heroLifetime?.Cancel();
        HeroImage.Source = null;
        LargePair.Children.Clear();
    }

    private void ModeChanged(object? sender, EventArgs e)
    {
        SimilarityPanel.Visibility = Mode.SelectedValue == 1 ? Visibility.Visible : Visibility.Collapsed;
        Percent.Text = $"{(int)Similarity.Value}%";
        if (Mode.SelectedValue == 1 && !galleryMode) SetGalleryMode(true);
        ResetToEmpty();
    }

    private async void BrowseClicked(object sender, RoutedEventArgs e)
    {
        if (operation is not null) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            if (await picker.PickSingleFolderAsync() is { } folder)
                await OpenScopeAsync(folder.Path, null, start: false);
        }
        catch (Exception error) { StatusText.Text = error.Message; }
    }

    private void StartScan_Click(object sender, RoutedEventArgs e) => StartScan();

    private async void PrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
        {
            operation.Cancel();
            return;
        }
        if (HasResults)
            await CleanCurrentSelectionAsync();
        else
            StartScan();
    }

    private void ChangeScope_Click(object sender, RoutedEventArgs e)
    {
        if (operation is not null) return;
        ResetToEmpty();
    }

    private void StartScan()
    {
        if (operation is not null) return;
        string? scope = referenceFile is null ? scopePath.Trim().Trim('"') : null;
        if (scope is null && referenceFile is null)
        {
            var typed = SearchFilterBox.Text.Trim().Trim('"');
            if (Directory.Exists(typed)) { scopePath = typed; scope = typed; }
        }
        if (scope is not null && (!Path.IsPathFullyQualified(scope) || !Directory.Exists(scope)))
        {
            StatusText.Text = "请先在左侧选择磁盘/目录，或拖入文件夹后再开始查重。";
            return;
        }
        ResetToEmpty(preserveScope: true);
        var mode = (DuplicateMode)Mode.SelectedValue;
        int threshold = (int)Similarity.Value;
        running = RunAsync(async token =>
        {
            StatusText.Text = "正在从共享索引筛选候选文件…";
            EmptyTitle.Text = "正在筛选候选文件…";
            Progress.IsIndeterminate = true;
            var (protection, skipScope) = await Task.Run(() =>
            {
                var policy = DuplicatePathPolicy.Capture();
                return (policy, (referenceFile ?? scope) is { } path && policy.IsProtected(path));
            }, token);
            if (skipScope)
            {
                EmptyTitle.Text = "已跳过受保护位置";
                StatusText.Text = "此位置由 Windows 或软件管理，已跳过。";
                return;
            }
            bool includeSmall = IncludeSmall.IsChecked == true || referenceFile != null;
            var candidates = await App.Index!.FindDuplicateCandidatesAsync(scope, mode, referenceFile, token,
                includeSmall ? 0 : CleanupReview.SmallLimit, protection);
            var reporter = new Progress<DuplicateProgress>(p =>
            {
                if (token.IsCancellationRequested || operation?.Token != token) return;
                Progress.IsIndeterminate = false;
                Progress.Maximum = Math.Max(1, p.Total);
                Progress.Value = p.Done;
                EmptyTitle.Text = p.Stage == "SHA-256" ? "正在校验文件内容…" : p.Stage;
                StatusText.Text = p.GroupBytes > 0
                    ? $"SHA-256 · 本组 {FileDisplay.Size(p.GroupBytesRead)} / {FileDisplay.Size(p.GroupBytes)} · 已处理 {p.Done:N0} / {p.Total:N0} 项"
                    : $"{p.Stage}  {p.Done:N0} / {p.Total:N0}";
            });
            var rule = (OriginalRule)KeepRule.SelectedValue;
            var (report, prepared) = await Task.Run(async () =>
            {
                bool adaptive = mode == DuplicateMode.Exact && scope is not null &&
                    Path.GetPathRoot(scope) is { Length: 3 } drive && char.IsAsciiLetter(drive[0]) &&
                    Path.TrimEndingDirectorySeparator(scope).Equals(drive, StringComparison.OrdinalIgnoreCase) &&
                    new DriveInfo(drive).DriveType == DriveType.Fixed;
                var found = await scanner.ScanAsync(candidates, mode, threshold, referenceFile, reporter, token, adaptive).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return (found, CleanupReview.Prepare(found.Groups, includeSmall, rule, priorityDirs, token));
            }, token);
            token.ThrowIfCancellationRequested();
            groups = report.Groups;
            review = prepared;
            selectedCategory = 0;
            selectedLocationRoot = null;
            queryText = "";
            SearchFilterBox.Text = "";
            SearchFilterBox.PlaceholderText = "筛选重复文件名或路径...";
            ShowResultsStage();
            if (report.Skipped > 0)
                StatusText.Text = mode == DuplicateMode.SimilarImages
                    ? $"已跳过 {report.Skipped:N0} 张无法读取、格式不支持或已变化的图片。"
                    : $"有 {report.Skipped:N0} 项无法访问或已变化，已安全跳过。";
        });
    }

    private async Task RunAsync(Func<CancellationToken, Task> run)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(App.Stopping);
        operation = source;
        SetBusyChrome(true);
        try { await run(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            StatusText.Text = "已取消扫描";
            if (EmptyStage.Visibility == Visibility.Visible) EmptyTitle.Text = "扫描已取消，可重新开始";
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
            if (EmptyStage.Visibility == Visibility.Visible) EmptyTitle.Text = "操作未完成";
            App.ReportFailure(error);
        }
        finally
        {
            operation = null;
            recycling = false;
            if (!active) scanner.TrimDriveCache();
            SetBusyChrome(false);
        }
    }

    private void SetBusyChrome(bool busy)
    {
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Mode.IsEnabled = !busy && referenceFile is null;
        Similarity.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
        ChangeScopeButton.IsEnabled = !busy;
        IncludeSmall.IsEnabled = !busy;
        KeepRule.IsEnabled = !busy;
        EmptyScanButton.IsEnabled = !busy;
        ResultList.IsEnabled = GalleryStage.IsEnabled = !busy;
        if (busy)
        {
            PrimaryActionButton.Content = "取消";
            PrimaryActionButton.IsEnabled = true;
        }
        else
        {
            UpdateFooterSummary();
        }
    }

    private void ResetToEmpty(bool preserveScope = true)
    {
        filterTimer?.Stop();
        ClearVisuals();
        selectedGroup = null;
        selectedCopies = [];
        groups = [];
        review = [];
        filtered = [];
        groupPage = 0;
        selectedCategory = 0;
        selectedLocationRoot = null;
        queryText = "";

        if (!preserveScope) { scopePath = ""; referenceFile = null; }
        ResultList.ItemsSource = null;
        GalleryStage.ItemsSource = null;
        CopiesList.ItemsSource = null;

        ListStage.Visibility = GalleryStage.Visibility = ReceiptStage.Visibility = Expanded.Visibility = Visibility.Collapsed;
        EmptyStage.Visibility = Visibility.Visible;
        SortBar.Visibility = Visibility.Collapsed;
        GroupPager.Visibility = Visibility.Collapsed;
        ChangeScopeButton.Visibility = Visibility.Collapsed;

        LeftPaneTitle.Text = "扫描范围";
        LeftScopePanel.Visibility = Visibility.Visible;
        LeftFilterPanel.Visibility = Visibility.Collapsed;

        RightPaneTitle.Text = "查重规则";
        ScopeInfoCard.Visibility = Visibility.Visible;
        InspectorPanel.Visibility = Visibility.Collapsed;

        SearchFilterBox.PlaceholderText = "输入目录路径（如 D:\\项目），或左侧快捷选择...";
        if (SearchFilterBox.Text != scopePath) SearchFilterBox.Text = scopePath;
        EmptyTitle.Text = "拖入文件夹或磁盘，开始文件查重";
        StatusText.Text = "仅移入回收站 · 可保留原件或回收整组";
        UpdateScopeDisplays();
        UpdateFooterSummary();
    }

    private void Workspace_DragOver(object sender, DragEventArgs e)
    {
        if (operation is not null || !FileInputSources.CanRead(e.DataView)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "设为查重范围";
        e.DragUIOverride.IsCaptionVisible = true;
        e.Handled = true;
    }

    private async void Workspace_Drop(object sender, DragEventArgs e)
    {
        if (operation is not null || !FileInputSources.CanRead(e.DataView)) return;
        var deferral = e.GetDeferral();
        e.Handled = true;
        try
        {
            var dropped = await FileInputSources.ReadAsync(e.DataView);
            var dir = dropped.FirstOrDefault(Directory.Exists);
            var file = dir is null ? dropped.FirstOrDefault(File.Exists) : null;
            if (dir is not null || file is not null)
                await OpenScopeAsync(dir, file, start: false);
        }
        catch (Exception error) { StatusText.Text = error.Message; }
        finally { deferral.Complete(); }
    }

    private void ScopeBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || operation is not null) return;
        if (!HasResults)
        {
            scopePath = SearchFilterBox.Text.Trim().Trim('"');
            UpdateScopeDisplays();
            StartScan();
        }
    }

    private void SearchFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (operation is not null) return;
        if (HasResults)
        {
            var next = SearchFilterBox.Text.Trim();
            if (next == queryText) return;
            queryText = next;
            filterTimer.Stop();
            filterTimer.Start();
        }
        else
        {
            var text = SearchFilterBox.Text.Trim().Trim('"');
            if (!string.Equals(scopePath, text, StringComparison.Ordinal))
            {
                scopePath = text;
                UpdateScopeDisplays();
            }
        }
    }

    private void ToggleLeftPane_Click(object sender, RoutedEventArgs e)
    {
        leftPaneOpen = !leftPaneOpen;
        ApplyLeftPaneGeometry();
    }

    private void ToggleRightPane_Click(object sender, RoutedEventArgs e)
    {
        RightResizablePane.IsPaneOpen = !RightResizablePane.IsPaneOpen;
    }

    private void LeftPane_Resize(object? sender, double delta)
    {
        if (!leftPaneOpen || !double.IsFinite(delta)) return;
        var current = preferredLeftWidth ?? DefaultLeftWidth;
        preferredLeftWidth = Math.Clamp(current + delta, MinLeftWidth, MaxLeftWidth);
        App.PaneWidths.SetWidth(LeftWidthPreferenceKey, preferredLeftWidth);
        ApplyLeftPaneGeometry();
    }

    private void LeftPane_ResetRequested(object? sender, EventArgs e)
    {
        preferredLeftWidth = null;
        App.PaneWidths.SetWidth(LeftWidthPreferenceKey, null);
        ApplyLeftPaneGeometry();
    }

    private void ApplyLeftPaneGeometry()
    {
        if (LeftPane is null) return;
        if (!leftPaneOpen)
        {
            LeftPane.Visibility = Visibility.Collapsed;
            LeftCollapsed.Visibility = Visibility.Visible;
            LeftResize.Visibility = Visibility.Collapsed;
            LeftColumn.Width = new GridLength(42);
            LeftGapColumn.Width = new GridLength(0);
            Grid.SetColumn(CenterSurface, 2);
            Grid.SetColumnSpan(CenterSurface, 1);
            CenterSurface.Margin = new Thickness(0);
            return;
        }
        var width = Math.Clamp(preferredLeftWidth ?? DefaultLeftWidth, MinLeftWidth, MaxLeftWidth);
        LeftPane.Visibility = Visibility.Visible;
        LeftCollapsed.Visibility = Visibility.Collapsed;
        LeftResize.Visibility = Visibility.Visible;
        LeftGapColumn.Width = new GridLength(ResizeHandle.HitTargetThickness);
        LeftColumn.Width = new GridLength(Math.Max(0, width - ResizeHandle.HitTargetOverlap));
        Grid.SetColumn(CenterSurface, 1);
        Grid.SetColumnSpan(CenterSurface, 2);
        CenterSurface.Margin = new Thickness(ResizeHandle.HitTargetOverlap, 0, 0, 0);
    }

    private void CompareClicked(object sender, RoutedEventArgs e) => ToggleCompare();
    private void ResultList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => ToggleCompare();

    private void ToggleCompare()
    {
        if (selectedGroup is null) return;
        Expanded.Visibility = Expanded.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        RenderPair();
        (Expanded.Visibility == Visibility.Visible ? CloseExpanded : PrimaryActionButton).Focus(FocusState.Programmatic);
    }

    private void PageKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox || operation is not null || e.Key == VirtualKey.Space && e.OriginalSource is Button) return;
        if (e.Key == VirtualKey.A &&
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) &&
            SelectionListFor(e.OriginalSource) is { } list)
        {
            list.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key == VirtualKey.Space && selectedGroup is not null || e.Key == VirtualKey.Escape && Expanded.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            ToggleCompare();
        }
    }

    internal Task ShortcutAsync(ShortcutAction action)
    {
        if (action is ShortcutAction.QuickLook or ShortcutAction.Compare) ToggleCompare();
        else if (action == ShortcutAction.Filter) SearchFilterBox.Focus(FocusState.Programmatic);
        else if (action == ShortcutAction.Refresh && operation is null && !string.IsNullOrWhiteSpace(scopePath)) StartScan();
        return Task.CompletedTask;
    }

    private async void RenderPair()
    {
        pairLifetime?.Cancel();
        LargePair.Children.Clear();
        if (!active || selectedGroup is null || Expanded.Visibility != Visibility.Visible) return;
        var original = selectedGroup.Review.Original;
        var other = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().FirstOrDefault(row => row.File != original)?.File
            ?? selectedGroup.Group.Files.FirstOrDefault(f => !ReferenceEquals(f, original)) ?? original;
        using var source = CancellationTokenSource.CreateLinkedTokenSource(visuals.Token);
        pairLifetime = source;
        try
        {
            var a = BuildCompareCardAsync(LargePair, original, "★ 保留原件", 0, source.Token);
            var b = BuildCompareCardAsync(LargePair, other, "将移入回收站", 1, source.Token);
            await Task.WhenAll(a, b);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        finally { if (pairLifetime == source) pairLifetime = null; }
    }

    private async Task BuildCompareCardAsync(Grid into, DuplicateFile file, string label, int column, CancellationToken token)
    {
        Brush Brush(string name) => WorkspaceMaterials.ThemeBrush(ActualTheme, name);
        TextBlock MakeText(string value, bool muted = false) => new()
        {
            Text = value,
            FontSize = muted ? 11.5 : 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush(muted ? "WorkspaceSecondaryBrush" : "WorkspaceTextBrush")
        };

        var panel = new StackPanel { Spacing = 6 };
        Grid.SetColumn(panel, column);
        into.Children.Add(panel);
        panel.Children.Add(MakeText(label));

        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(6) };
        var frame = new Border
        {
            Height = Math.Max(140, ActualHeight - 210),
            Background = Brush("WorkspaceCardBrush"),
            BorderBrush = Brush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = new FontIcon { Glyph = "\uE8A5", FontSize = 44, Foreground = Brush("WorkspaceSecondaryBrush") }
        };
        panel.Children.Add(frame);

        var name = Path.GetFileName(file.Path);
        var title = MakeText(name);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        ToolTipService.SetToolTip(title, file.Path);
        panel.Children.Add(title);

        var dims = MakeText("", muted: true);
        panel.Children.Add(dims);
        panel.Children.Add(MakeText($"{FileDisplay.Size(file.Size)}  ·  {DateTime.FromFileTimeUtc(file.Stamp.Modified).ToLocalTime():yyyy-MM-dd HH:mm}", muted: true));
        var dir = MakeText(Path.GetDirectoryName(file.Path) ?? "", muted: true);
        ToolTipService.SetToolTip(dir, file.Path);
        panel.Children.Add(dir);

        var art = await DuplicateArtwork.LoadAsync(file.Path, 820, true, token, imageFallback: true);
        token.ThrowIfCancellationRequested();
        if (art.ContentImage && art.Bitmap is not null)
        {
            frame.Child = image;
            image.Source = art.Bitmap;
        }
        if (art.Dimensions.Length > 0) dims.Text = art.Dimensions + " px";
        else dims.Visibility = Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(art.Text))
        {
            var excerpt = MakeText(art.Text);
            excerpt.TextWrapping = TextWrapping.Wrap;
            excerpt.MaxLines = 12;
            panel.Children.Add(excerpt);
        }
    }
}
