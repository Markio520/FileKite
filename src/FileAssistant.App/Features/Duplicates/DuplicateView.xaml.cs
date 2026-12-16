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
    private sealed record ViewState(CleanupGroup? Inspected, HashSet<CleanupGroup> Selected,
        HashSet<DuplicateFile> Copies, double GroupOffset, double CopyOffset);
    private ViewState? suspendedView;
    private bool pendingFilter;
    private int pageRevision;
    private readonly HashSet<DuplicateFile> manualKeepers = [];

    private CancellationTokenSource? operation, pairLifetime, heroLifetime;
    private Tasks.ProcessingJob? activeJob;
    private CancellationTokenSource visuals = new();
    private const int ThumbnailCacheCapacity = 128;
    private readonly Dictionary<string, (DuplicateArtwork Art, LinkedListNode<string> Node)> thumbnails = new(StringComparer.Ordinal);
    private readonly LinkedList<string> thumbnailLru = new();
    private Task running = Task.CompletedTask;
    private readonly DuplicateScanner scanner = new(exactCachePath: Path.Combine(App.ProfileDirectory, "duplicate-hashes.v1.bin"));
    private IReadOnlyList<DuplicateGroup> groups = [];
    private CleanupGroup[] review = [], filtered = [];
    private int groupPage;
    private DuplicateGroupRow? selectedGroup;
    private DuplicateCopyRow[] selectedCopies = [];
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer filterTimer;
    private string[] priorityDirs = [];
    private bool active, recycling, confirmingScope, scannedSmall;
    private int navigation;

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    public DuplicateView()
    {
        InitializeComponent();
        filterTimer = DispatcherQueue.CreateTimer();
        filterTimer.Interval = TimeSpan.FromMilliseconds(120);
        filterTimer.IsRepeating = false;
        filterTimer.Tick += (_, _) => { if (active && operation is null && HasResults) ApplyFiltersAndShowPage(0); };
        ApplyLanguage();
        Loaded += (_, _) => { App.Preferences.Changed += OnLanguageChanged; ApplyLanguage(); };
        Unloaded += (_, _) => App.Preferences.Changed -= OnLanguageChanged;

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

    private void OnLanguageChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyLanguage);

    private void ApplyLanguage()
    {
        var savedKeep = KeepRule.SelectedValue;
        var savedSort = SortMenu.SelectedValue;
        Mode.ItemsSource = new[] { new SelectionOption(0, T("精确重复文件", "Exact duplicates")) };
        KeepRule.ItemsSource = new[]
        {
            new SelectionOption(0, T("智能保留原件", "Smart keep original")),
            new SelectionOption(1, T("最新修改", "Newest modified")),
            new SelectionOption(2, T("最早创建", "Oldest created")),
            new SelectionOption(3, T("最短路径", "Shortest path")),
            new SelectionOption(4, T("目录优先", "Priority folder"))
        };
        SortMenu.ItemsSource = new[]
        {
            new SelectionOption(0, T("可释放空间 ↓", "Reclaimable ↓")),
            new SelectionOption(1, T("副本数量 ↓", "Copies ↓")),
            new SelectionOption(2, T("单份大小 ↓", "File size ↓")),
            new SelectionOption(3, T("文件名称 A-Z", "Name A–Z"))
        };
        KeepRule.SelectedValue = savedKeep >= 0 ? savedKeep : 0;
        SortMenu.SelectedValue = savedSort >= 0 ? savedSort : 0;
        SearchFilterBox.PlaceholderText = T("输入目录路径，或扫描后筛选文件名...", "Enter a folder path, or filter results after scan...");
        SwitchToFolderButton.Content = T("改扫目录", "Scan folder");
        ClearCopySelection.Content = T("取消选择", "Clear selection");
        ChangeScopeButton.Content = T("更改范围", "Change scope");
        LeftPaneTitle.Text = HasResults ? T("分类与位置", "Categories & folders") : T("扫描范围", "Scan scope");
        RightPaneTitle.Text = HasResults ? T("副本对比与清理", "Compare & clean") : T("查重规则", "Scan rules");
        UpdateColumnHeaders();
        RebuildLeftScopeNav();
        if (HasResults)
        {
            RebuildLeftFilterNav();
            UpdateResultSummary();
            UpdateHero();
        }
        else if (operation is null)
        {
            UpdateScopeDisplays();
            EmptyTitle.Text = T("拖入文件夹或磁盘，开始文件查重", "Drop folders or drives to find duplicates");
            EmptySubtitle.Text = T("复用本机共享索引，纯本地校验文件内容，不上传也不改动原件", "Uses the local shared index to verify file contents offline without modifying originals.");
            EmptyScanButton.Content = T("开始查重", "Start scan");
            StatusText.Text = T("仅移入回收站 · 可保留原件或回收整组", "Recycle Bin only · Keep originals or clean whole groups");
        }
        UpdateFooterSummary();
    }

    private bool HasResults => review.Length > 0 && ReceiptStage.Visibility != Visibility.Visible;

    private void InvalidateScopeIfIdle()
    {
        if (operation is null && groups.Count > 0) ResetToEmpty();
    }

    internal async Task OpenScopeAsync(string? directory, string? file, bool start)
    {
        if (recycling || confirmingScope || confirmingRecycle || editingRule) return;
        if (HasAnalysisResults)
        {
            int before = navigation;
            confirmingScope = true;
            try
            {
                if (!await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
                {
                    Title = T("更改查重范围？", "Change scan scope?"),
                    Subtitle = T("将停止当前扫描并清空查重结果和保留标记。磁盘上的文件不受影响。",
                        "Any running scan will stop. Results and keeper marks will be cleared. Files on disk are unaffected."),
                    PrimaryText = T("更改范围", "Change scope"),
                    AutomationId = "DuplicateChangeScopeConfirm"
                }) || before != navigation || !active || recycling) return;
            }
            finally { confirmingScope = false; }
        }
        int revision = ++navigation;
        CancelOperation();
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
            pageRevision++;
            pendingFilter = filterTimer.IsRunning;
            filterTimer.Stop();
            if (HasResults)
                suspendedView = new(selectedGroup?.Review,
                    GroupList.SelectedItems.OfType<DuplicateGroupRow>().Select(row => row.Review).ToHashSet(),
                    CopiesList.SelectedItems.OfType<DuplicateCopyRow>().Select(row => row.File).ToHashSet(),
                    MarqueeSelection.FindScroller(GroupList)?.VerticalOffset ?? 0,
                    MarqueeSelection.FindScroller(CopiesList)?.VerticalOffset ?? 0);
            Expanded.Visibility = Visibility.Collapsed;
            ClearVisuals();
            selectedGroup = null;
            selectedCopies = [];
            ResultList.ItemsSource = GalleryStage.ItemsSource = CopiesList.ItemsSource = null;
            if (operation is null) scanner.TrimDriveCache();
        }
        else
        {
            var restore = suspendedView;
            suspendedView = null;
            if (!HasResults) RebuildLeftScopeNav();
            else if (pendingFilter) ApplyFiltersAndShowPage(0);
            else ShowPage(groupPage, restore?.Selected, restore);
            pendingFilter = false;
        }
    }

    internal bool HasAnalysisResults => groups.Count > 0 || review.Length > 0 || manualKeepers.Count > 0 || operation is not null;
    internal bool IsProcessing => operation is not null || recycling;
    internal Task PendingWork => running;

    internal void ReleaseIdleCache()
    {
        if (IsProcessing) return;
        thumbnails.Clear();
        thumbnailLru.Clear();
        scanner.TrimDriveCache();
    }

    internal async Task<bool> ReleaseAnalysisAsync()
    {
        if (recycling) return false;
        bool hadData = HasAnalysisResults || thumbnails.Count > 0;
        ++navigation;
        CancelOperation();
        await running;
        ResetToEmpty(preserveScope: true);
        scanner.TrimDriveCache();
        return hadData;
    }

    internal async Task StopAsync()
    {
        ++navigation;
        CancelOperation();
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
        thumbnailLru.Clear();
        pairLifetime?.Cancel();
        heroLifetime?.Cancel();
        HeroImage.Source = null;
        LargePair.Children.Clear();
        LargePair.RowDefinitions.Clear();
        LargePair.ColumnDefinitions.Clear();
    }

    private void ModeChanged(object? sender, EventArgs e)
    {
        if (sender != null && HasResults) return;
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

    private void CancelOperation()
    {
        if (activeJob is { } job) job.Cancel();
        else operation?.Cancel();
    }

    private async void PrimaryAction_Click(object sender, RoutedEventArgs e)
    {
        if (operation is not null)
        {
            CancelOperation();
            return;
        }
        if (HasResults)
            await CleanCurrentSelectionAsync();
        else
            StartScan();
    }

    private async void ChangeScope_Click(object sender, RoutedEventArgs e) =>
        await OpenScopeAsync(referenceFile != null ? Path.GetDirectoryName(referenceFile) : scopePath, null, start: false);

    private async void SwitchToFolder_Click(object sender, RoutedEventArgs e)
    {
        if (referenceFile != null)
            await OpenScopeAsync(Path.GetDirectoryName(referenceFile), null, start: false);
    }

    private void StartScan()
    {
        if (operation is not null || confirmingScope || confirmingRecycle || editingRule) return;
        if (!HasResults) ReadScopeText();
        string? scope = referenceFile is null ? scopePath.Trim().Trim('"') : null;
        if (scope is not null && (!Path.IsPathFullyQualified(scope) || !Directory.Exists(scope)))
        {
            StatusText.Text = T("请先在左侧选择磁盘/目录，或拖入文件夹后再开始查重。", "Select a drive/folder on the left or drop a folder to start scanning.");
            return;
        }
        // Cancellation must leave the previous identities available for a retry.
        ResetToEmpty(preserveKeepers: true);
        var mode = (DuplicateMode)Mode.SelectedValue;
        int threshold = (int)Similarity.Value;
        running = RunAsync(async token =>
        {
            StatusText.Text = T("正在从共享索引筛选候选文件…", "Finding duplicate candidates from the local index…");
            activeJob?.ReportScan(StatusText.Text);
            EmptyTitle.Text = T("正在筛选候选文件…", "Finding candidates…");
            Progress.IsIndeterminate = true;
            var (protection, skipScope) = await Task.Run(() =>
            {
                var policy = DuplicatePathPolicy.Capture();
                return (policy, (referenceFile ?? scope) is { } path && policy.IsProtected(path));
            }, token);
            if (skipScope)
            {
                EmptyTitle.Text = T("已跳过受保护位置", "Protected location skipped");
                StatusText.Text = T("此位置由 Windows 或软件管理，已跳过。", "This location is managed by Windows or an installed app and was skipped.");
                activeJob?.Complete(EmptyTitle.Text, [StatusText.Text], true);
                return;
            }
            bool includeSmall = IncludeSmall.IsChecked == true || referenceFile != null;
            var candidates = await App.Index!.FindDuplicateCandidatesAsync(scope, mode, referenceFile, token,
                includeSmall ? 0 : CleanupReview.SmallLimit, protection);
            var reporter = new Progress<DuplicateProgress>(p =>
            {
                if (token.IsCancellationRequested || operation?.Token != token) return;
                Progress.IsIndeterminate = p.Total <= 0;
                Progress.Maximum = Math.Max(1, p.Total);
                Progress.Value = p.Done;
                EmptyTitle.Text = p.Stage == "SHA-256" ? T("正在校验文件内容…", "Verifying file contents…") : p.Stage;
                StatusText.Text = p.GroupBytes > 0
                    ? T(
                        $"SHA-256 · 本组 {FileDisplay.Size(p.GroupBytesRead)} / {FileDisplay.Size(p.GroupBytes)} · 已处理 {p.Done:N0} / {p.Total:N0} 项",
                        $"SHA-256 · Group {FileDisplay.Size(p.GroupBytesRead)} / {FileDisplay.Size(p.GroupBytes)} · {p.Done:N0} / {p.Total:N0}")
                    : $"{p.Stage}  {p.Done:N0} / {p.Total:N0}";
                activeJob?.ReportScan(StatusText.Text, p.Done, p.Total);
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
            scannedSmall = includeSmall;
            groups = report.Groups;
            review = prepared;
            // Only a successful rescan can replace keepers. Match the full stamp, not just the path.
            var keepers = manualKeepers.ToHashSet();
            manualKeepers.Clear();
            RestoreKeepers(keepers);
            selectedCategory = 0;
            selectedLocationRoot = null;
            queryText = "";
            SearchFilterBox.Text = "";
            SearchFilterBox.PlaceholderText = T("筛选重复文件名或路径...", "Filter duplicate file names or paths...");
            ShowResultsStage();
            if (report.Skipped > 0)
                StatusText.Text = mode == DuplicateMode.SimilarImages
                    ? T($"已跳过 {report.Skipped:N0} 张无法读取、格式不支持或已变化的图片。", $"Skipped {report.Skipped:N0} unreadable, unsupported, or changed images.")
                    : T($"有 {report.Skipped:N0} 项无法访问或已变化，已安全跳过。", $"Safely skipped {report.Skipped:N0} inaccessible or changed items.");
        }, "文件查重");
    }

    private async Task RunAsync(Func<CancellationToken, Task> run, string? name = null)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(App.Stopping);
        operation = source;
        SetBusyChrome(true);
        activeJob = name == null ? null : App.Jobs.Start(() =>
        {
            PrimaryActionButton.Content = T("正在取消…", "Cancelling…");
            PrimaryActionButton.IsEnabled = false;
            source.Cancel();
        }, name, batch: false, page: "duplicates");
        try
        {
            await run(source.Token);
            if (activeJob is { IsRunning: true } job)
            {
                if (source.IsCancellationRequested) job.Cancelled("操作已取消。");
                else job.Complete(T($"找到 {groups.Count:N0} 组", $"Found {groups.Count:N0} groups"), [StatusText.Text], false);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            StatusText.Text = T("已取消扫描", "Scan cancelled");
            activeJob?.Cancelled(StatusText.Text);
            if (EmptyStage.Visibility == Visibility.Visible) EmptyTitle.Text = T("扫描已取消，可重新开始", "Scan cancelled — ready to retry");
        }
        catch (Exception error)
        {
            StatusText.Text = error.Message;
            activeJob?.Fail(error.Message);
            if (EmptyStage.Visibility == Visibility.Visible) EmptyTitle.Text = T("操作未完成", "Operation incomplete");
            App.ReportFailure(error);
        }
        finally
        {
            activeJob = null;
            operation = null;
            recycling = false;
            if (!active) scanner.TrimDriveCache();
            SetBusyChrome(false);
        }
    }

    private bool dupHashRunning;
    private void SetBusyChrome(bool busy)
    {
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        EmptyIdleIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        DupHashScanner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (dupHashRunning != busy)
        {
            dupHashRunning = busy;
            if (busy)
            {
                WorkspaceMotion.PlayFadeScaleSettle(DupHashScanner, 200);
                WorkspaceMotion.PlayStageEntrance(Progress, 1);
            }
            if (Resources["DupHashScanStoryboard"] is Microsoft.UI.Xaml.Media.Animation.Storyboard board)
            {
                if (busy && Controls.WorkspaceMotion.Enabled) board.Begin(); else board.Stop();
            }
        }
        SearchFilterBox.IsEnabled = !busy;
        SwitchToFolderButton.IsEnabled = !busy;
        Mode.IsEnabled = !busy && referenceFile is null;
        Similarity.IsEnabled = !busy;
        BrowseButton.IsEnabled = !busy;
        ChangeScopeButton.IsEnabled = !busy;
        IncludeSmall.IsEnabled = !busy;
        KeepRule.IsEnabled = !busy;
        EmptyScanButton.IsEnabled = !busy && !string.IsNullOrWhiteSpace(scopePath);
        ResultList.IsEnabled = GalleryStage.IsEnabled = !busy;
        if (busy)
        {
            PrimaryActionButton.Content = T("取消", "Cancel");
            PrimaryActionButton.IsEnabled = true;
        }
        else
        {
            UpdateFooterSummary();
        }
    }

    private void ResetToEmpty(bool preserveScope = true, bool preserveKeepers = false)
    {
        filterTimer?.Stop();
        suspendedView = null;
        pageRevision++;
        pendingFilter = false;
        if (!preserveKeepers) manualKeepers.Clear();
        ClearVisuals();
        selectedGroup = null;
        selectedCopies = [];
        groups = [];
        scannedSmall = false;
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
        ChangeScopeButton.Visibility = CurrentScanScope.Visibility = Visibility.Collapsed;
        Mode.IsEnabled = referenceFile is null && operation is null;

        LeftPaneTitle.Text = T("扫描范围", "Scan scope");
        LeftScopePanel.Visibility = Visibility.Visible;
        LeftFilterPanel.Visibility = Visibility.Collapsed;

        RightPaneTitle.Text = T("查重规则", "Scan rules");
        ScopeInfoCard.Visibility = Visibility.Visible;
        InspectorPanel.Visibility = Visibility.Collapsed;

        SearchFilterBox.PlaceholderText = T("输入目录路径（如 D:\\项目），或左侧快捷选择...", "Enter a folder path (e.g. D:\\Projects) or pick on the left...");
        if (SearchFilterBox.Text != scopePath) SearchFilterBox.Text = scopePath;
        EmptyTitle.Text = T("拖入文件夹或磁盘，开始文件查重", "Drop folders or drives to find duplicates");
        StatusText.Text = T("仅移入回收站 · 可保留原件或回收整组", "Recycle Bin only · Keep originals or clean whole groups");
        UpdateScopeDisplays();
        UpdateFooterSummary();
    }

    private void Workspace_DragOver(object sender, DragEventArgs e)
    {
        if (operation is not null || !FileInputSources.CanRead(e.DataView)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = T("设为查重范围", "Set as scan scope");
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
            ReadScopeText();
            StartScan();
        }
    }

    private void SearchFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (operation is not null || ReceiptStage.Visibility == Visibility.Visible) return;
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
            ReadScopeText();
        }
    }

    private void ReadScopeText()
    {
        scopePath = SearchFilterBox.Text.Trim().Trim('"');
        if (referenceFile != null && !DuplicateScope.MatchesReference(referenceFile, scopePath))
        {
            referenceFile = null;
            Mode.IsEnabled = true;
        }
        UpdateScopeDisplays();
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

    private bool? lastLeftPaneOpen;

    private void ApplyLeftPaneGeometry()
    {
        if (LeftPane is null) return;
        var width = Math.Clamp(preferredLeftWidth ?? DefaultLeftWidth, MinLeftWidth, MaxLeftWidth);
        WorkspaceMotion.UpdateLeftSidePane(
            this,
            ActualWidth,
            LeftColumn,
            LeftGapColumn,
            LeftPane,
            LeftCollapsed,
            LeftResize,
            CenterSurface,
            leftPaneOpen,
            ref lastLeftPaneOpen,
            width,
            collapsedWidth: 42);
    }

    private void CompareClicked(object sender, RoutedEventArgs e) => ToggleCompare();
    private void ResultList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => ToggleCompare();

    private void ToggleCompare()
    {
        bool opening = Expanded.Visibility != Visibility.Visible;
        if (opening && selectedGroup is null) return;
        Expanded.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
        if (opening)
        {
            WorkspaceMotion.PlayFadeScaleSettle(Expanded, 190);
            RenderPair();
        }
        else
        {
            pairLifetime?.Cancel();
            LargePair.Children.Clear();
            LargePair.RowDefinitions.Clear();
            LargePair.ColumnDefinitions.Clear();
        }
        (opening ? CloseExpanded : PrimaryActionButton).Focus(FocusState.Programmatic);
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
        LargePair.RowDefinitions.Clear();
        LargePair.ColumnDefinitions.Clear();
        if (!active || selectedGroup is null || Expanded.Visibility != Visibility.Visible) return;

        var group = selectedGroup;
        var copies = selectedCopies.Length > 0 ? selectedCopies : group.CreateCopies();
        // Order keeper first so the reference original is always top-left.
        var selected = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToHashSet();
        var ordered = copies.OrderByDescending(c => c.IsKeeper).ThenByDescending(selected.Contains).ToArray();
        int count = ordered.Length;
        if (count == 0) return;

        ExpandedTitle.Text = T(
            $"全屏对比 · {group.Name}（共 {count:N0} 份）",
            $"Compare all · {group.Name} ({count:N0} copies)");
        ExpandedSubtitle.Text = T(
            $"单份 {group.SingleSizeText} · 可释放 {group.ReclaimText} · 点击任意卡片徽章可切换保留原件",
            $"{group.SingleSizeText} each · Reclaim {group.ReclaimText} · Click any card badge to switch original");
        bool blocked = DuplicateScope.BlocksSelection(selected.Count, count, selected.Any(copy => copy.IsKeeper));
        ExpandedCleanBtn.IsEnabled = !blocked || selected.Count == 1;
        ExpandedCleanBtn.Content = selected.Count == count || selected.Count == 0 && !group.Review.KeepsOriginal
            ? T("回收整组…", "Recycle whole group…")
            : selected.Count == 0 || blocked && selected.Count == 1
                ? T("清理本组副本…", "Clean group copies…")
                : blocked ? T("保留原件受保护", "Original protected")
                : T($"清理所选 {selected.Count:N0} 份…", $"Clean {selected.Count:N0} selected files…");

        int columns = count switch
        {
            <= 2 => Math.Max(1, count),
            <= 4 => 2,
            <= 6 => ActualWidth >= 920 ? 3 : 2,
            _ => ActualWidth >= 1240 ? 4 : ActualWidth >= 860 ? 3 : 2
        };
        int rows = (count + columns - 1) / columns;
        for (int c = 0; c < columns; c++)
            LargePair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int r = 0; r < rows; r++)
            LargePair.RowDefinitions.Add(new RowDefinition { Height = count <= 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });

        double frameHeight = count <= 2
            ? Math.Max(200, ActualHeight - 250)
            : count <= 4 ? 228 : 184;
        int decodeEdge = count <= 2 ? 820 : 440;

        using var source = CancellationTokenSource.CreateLinkedTokenSource(visuals.Token);
        pairLifetime = source;
        using var decodeGate = new SemaphoreSlim(3, 3);
        try
        {
            var tasks = new List<Task>(count);
            for (int i = 0; i < count; i++)
            {
                int row = i / columns;
                int col = i % columns;
                tasks.Add(BuildCompareCardAsync(LargePair, ordered[i], i + 1, row, col, frameHeight, decodeEdge, decodeGate, source.Token));
            }
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error)
        {
            App.LogWarning("Duplicates.Compare", error);
            if (active && pairLifetime == source) StatusText.Text = T("部分副本无法预览。", "Some copies could not be previewed.");
        }
        finally { if (pairLifetime == source) pairLifetime = null; }
    }

    private async Task BuildCompareCardAsync(
        Grid into,
        DuplicateCopyRow copyRow,
        int index,
        int row,
        int column,
        double frameHeight,
        int decodeEdge,
        SemaphoreSlim decodeGate,
        CancellationToken token)
    {
        var file = copyRow.File;
        Brush Brush(string name) => WorkspaceMaterials.ThemeBrush(ActualTheme, name);
        TextBlock MakeText(string value, bool muted = false) => new()
        {
            Text = value,
            FontSize = muted ? 11.5 : 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Brush(muted ? "WorkspaceSecondaryBrush" : "WorkspaceTextBrush")
        };

        var card = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(10),
            Background = Brush("WorkspaceCardBrush"),
            BorderBrush = Brush(copyRow.IsKeeper ? "WorkspaceSuccessBrush" : "WorkspaceBorderBrush"),
            BorderThickness = new Thickness(copyRow.IsKeeper ? 1.5 : 1)
        };
        Grid.SetRow(card, row);
        Grid.SetColumn(card, column);

        var panel = new StackPanel { Spacing = 7 };
        card.Child = panel;
        into.Children.Add(card);

        // Card header: interactive keeper toggle badge + quick reveal & copy path
        var header = new Grid { ColumnSpacing = 6 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badgeBtn = new Button
        {
            Content = copyRow.IsKeeper ? T("★ 保留原件", "★ Original") : T($"副本 #{index} · 设为原件", $"Copy #{index} · Keep"),
            Background = Brush(copyRow.IsKeeper ? "OpSuccessSoftBrush" : "WorkspaceSubtleBrush"),
            Foreground = Brush(copyRow.IsKeeper ? "WorkspaceSuccessBrush" : "WorkspaceSecondaryBrush"),
            Padding = new Thickness(8, 2, 8, 2),
            CornerRadius = new CornerRadius(10),
            MinHeight = 22,
            MinWidth = 0,
            FontSize = 11.5,
            FontWeight = copyRow.IsKeeper ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"]
        };
        ToolTipService.SetToolTip(badgeBtn, copyRow.IsKeeper ? T("点击取消保留原件", "Click to unmark original") : T("点击设为保留原件", "Click to mark as original"));
        badgeBtn.Click += (_, _) => ChooseKeeper(copyRow);
        header.Children.Add(badgeBtn);

        var revealBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uED25", FontSize = 12 },
            Padding = new Thickness(6, 3, 6, 3),
            MinHeight = 24,
            MinWidth = 26,
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"]
        };
        ToolTipService.SetToolTip(revealBtn, T("打开所在位置", "Open containing folder"));
        revealBtn.Click += (_, _) =>
        {
            try
            {
                new Infrastructure.Windows.WindowsFileInteraction().Reveal(
                    new Core.Features.Search.SearchFile(file.Path, false, file.Size, DateTimeOffset.FromFileTime(file.Stamp.Modified)));
            }
            catch (Exception error) { StatusText.Text = error.Message; }
        };
        Grid.SetColumn(revealBtn, 1);
        header.Children.Add(revealBtn);

        var copyBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE8C8", FontSize = 12 },
            Padding = new Thickness(6, 3, 6, 3),
            MinHeight = 24,
            MinWidth = 26,
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"]
        };
        ToolTipService.SetToolTip(copyBtn, T("复制完整路径", "Copy full path"));
        copyBtn.Click += (_, _) =>
        {
            try
            {
                new Infrastructure.Windows.WindowsFileInteraction().CopyText(file.Path);
                WorkspaceMotion.FlashCopied(copyBtn);
            }
            catch (Exception error) { StatusText.Text = error.Message; }
        };
        Grid.SetColumn(copyBtn, 2);
        header.Children.Add(copyBtn);
        panel.Children.Add(header);

        var image = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(4) };
        var frame = new Border
        {
            Height = frameHeight,
            Background = Brush("WorkspaceSubtleBrush"),
            BorderBrush = Brush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Child = new FontIcon { Glyph = "\uE8A5", FontSize = 36, Foreground = Brush("WorkspaceSecondaryBrush") }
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

        await decodeGate.WaitAsync(token);
        DuplicateArtwork art;
        try
        {
            art = await DuplicateArtwork.LoadAsync(file.Path, decodeEdge, true, token, imageFallback: true);
        }
        finally { decodeGate.Release(); }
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
            excerpt.MaxLines = 8;
            panel.Children.Add(excerpt);
        }
    }
}
