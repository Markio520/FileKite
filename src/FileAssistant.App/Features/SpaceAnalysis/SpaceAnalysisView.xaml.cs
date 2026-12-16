using System.Globalization;
using System.IO;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FileAssistant.App.Features.SpaceAnalysis;

public sealed partial class SpaceAnalysisView : UserControl
{
    private const int PageSize = 250;
    private const double MinimumMapHeight = 96;
    private const double DefaultMapHeight = 174;
    private readonly SpaceAnalysisViewModel model = App.Space;
    private IReadOnlyList<SpaceDrive> drives = [];
    private SpaceVolume? selectedVolume;
    private string measuredRoot = "";
    private long volumeReadAt;
    private bool active;
    private bool rendering;
    private bool showingDialog;
    private bool foldersOpen = true;
    private double? preferredFolderWidth = App.PaneWidths.GetWidth(FolderWidthKey);
    private double mapHeight = DefaultMapHeight;
    private double reopenMapHeight = DefaultMapHeight;
    private double centerViewportHeight = double.PositiveInfinity;
    private SpaceSnapshot? shownSnapshot;
    private SpaceQueryResult? shownResult;
    private IReadOnlyList<SpaceTypeTotal>? shownTypes;
    private readonly List<SpaceUsageSegment> segments = [];
    private SpaceRow[] pageRows = [];
    private int shownFolder = -1;
    private int displayRevision = -1;
    private int page;
    private int? inspecting;
    private sealed record BrowseState(string Folder, SpaceView View, int Page, double Offset,
        HashSet<(string Path, SpaceIdentity Identity)> Selected, string? InspectedPath);
    private BrowseState? suspendedBrowse;

    public event EventHandler<string>? NavigateRequested;

    public SpaceAnalysisView()
    {
        InitializeComponent();
        Treemap.TileContextRequested += Treemap_ContextRequested;
        Center.EffectiveViewportChanged += (_, e) =>
        {
            if (centerViewportHeight == e.EffectiveViewport.Height) return;
            centerViewportHeight = e.EffectiveViewport.Height;
            UpdateMapHeight();
        };
        KindMenu.ItemsSource = Enum.GetValues<SpaceKind>().Where(kind => kind != SpaceKind.Folder)
            .Select(kind => new SelectionOption((int)kind, SpaceKinds.Label(kind))).ToArray();
        Loaded += (_, _) => { model.Changed += ModelChanged; WorkspaceLocalization.LanguageChanged += OnLanguageChanged; model.SetIndexViewActive(active); Render(); };
        Unloaded += (_, _) => { model.SetIndexViewActive(false); model.Changed -= ModelChanged; WorkspaceLocalization.LanguageChanged -= OnLanguageChanged; FilePreview.File = null; };
        ActualThemeChanged += (_, _) => { shownTypes = null; shownGrowthReport = null; Render(); };
    }

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);
    private void OnLanguageChanged(object? sender, EventArgs e) { shownTypes = null; shownGrowthReport = null; shownBaselines = null; Treemap.RefreshDisplay(); Render(); }

    public void SetActive(bool value)
    {
        if (active == value) return;
        if (!value && shownSnapshot is { } snapshot && shownResult is not null)
        {
            suspendedBrowse = new(snapshot.PathOf(model.Folder), model.View, page,
                MarqueeSelection.FindScroller(Rows)?.VerticalOffset ?? 0,
                Rows.SelectedItems.OfType<SpaceRow>().Select(row => (row.Path, row.Identity)).ToHashSet(),
                pageRows.FirstOrDefault(row => row.Id == inspecting)?.Path);
        }
        active = value;
        model.SetIndexViewActive(value);
        if (value)
        {
            try
            {
                drives = model.GetDrives();
                DriveMenu.ItemsSource = new[] { new SelectionOption(0, "选择磁盘") }.Concat(drives.Select((drive, index) =>
                    new SelectionOption(index + 1, drive.Label, drive.Root))).ToArray();
                UpdateDriveSelection();
            }
            catch (Exception error) { model.ShowMessage(T("无法列出磁盘。", "Unable to list drives. ") + error.Message); }
            Render();
        }
        else
        {
            UpdateRadarAnimation(false);
            FilePreview.File = null;
        }
    }

    public void FocusScope()
    {
        if (model.IsBusy) return;
        ScopeBox.Focus(FocusState.Programmatic);
    }

    internal void ReleaseVisualTreeCache()
    {
        FilePreview.File = null;
        if (model.Snapshot is not null) return;
        suspendedBrowse = null;
        Treemap.SetData(null, null);
        RebuildTree(null);
        shownSnapshot = null;
        shownResult = null;
        shownTypes = null;
        shownFolder = -1;
        inspecting = null;
        pageRows = [];
        Rows.ItemsSource = Types.ItemsSource = GrowthRows.ItemsSource = Crumbs.ItemsSource = null;
        shownGrowthReport = null;
        shownBaselines = null;
        RenderDistributionBar(null, []);
    }

    private void PathHeader_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0)
            FolderHeader.Height = InspectorHeader.Height = e.NewSize.Height;
    }

    private void ModelChanged(object? sender, EventArgs e)
    {
        // Cleanup can replace a scan while this page is hidden. Its old visual tree must release that snapshot too.
        if (!active && shownSnapshot is not null && !ReferenceEquals(shownSnapshot, model.Snapshot))
        {
            Treemap.SetData(null, null);
            RebuildTree(null);
            shownSnapshot = null;
            shownResult = null;
            shownTypes = null;
            shownFolder = -1;
            inspecting = null;
            pageRows = [];
            Rows.ItemsSource = Types.ItemsSource = GrowthRows.ItemsSource = Crumbs.ItemsSource = null;
            shownGrowthReport = null;
            shownBaselines = null;
            RenderDistributionBar(null, []);
        }
        Render();
    }
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private static double Percentage(long part, long total) => total > 0 ? Math.Clamp(100.0 * part / total, 0, 100) : 0;

    private void Render()
    {
        if (!active || rendering || Feedback is null) return;
        rendering = true;
        try
        {
            var snapshot = model.Snapshot;
            var busy = model.IsBusy;
            DriveMenu.IsEnabled = ScopeBox.IsEnabled = BrowseButton.IsEnabled = !busy;
            RefreshMigrationsBadge();
            ScanButton.IsEnabled = !busy && ReadScope().Length > 0;
            var rescanning = snapshot is not null && string.Equals(snapshot.Root, ReadScope(), StringComparison.OrdinalIgnoreCase);
            ScanButton.Content = rescanning ? T("重新扫描", "Rescan") : T("开始扫描", "Start scan");
            ScanButton.Visibility = Show(!busy);
            ScanButton.Style = (Style)Application.Current.Resources[rescanning ? "WorkspaceToolbarButtonStyle" : "WorkspaceToolbarAccentStyle"];
            CancelButton.Visibility = Show(busy);
            CancelButton.IsEnabled = !model.IsCancelling;
            CancelButton.Content = model.IsCancelling ? T("正在停止…", "Stopping…") : model.Recycling ? T("停止后续项目", "Stop remaining") : T("取消扫描", "Cancel scan");
            ScanIndicator.Visibility = Show(busy);
            ScanIndicator.IsIndeterminate = !model.Recycling;
            UpdateRadarAnimation(busy);
            if (model.Recycling && model.RecycleProgress is { } work)
            {
                ScanIndicator.Maximum = Math.Max(1, work.Total);
                ScanIndicator.Value = work.Finished;
            }

            RenderSummary(snapshot);
            bool displayChanged = displayRevision != model.DisplayRevision;
            displayRevision = model.DisplayRevision;
            bool indexUpdate = !busy && shownSnapshot is not null && snapshot is not null &&
                !ReferenceEquals(shownSnapshot, snapshot);
            if (!ReferenceEquals(snapshot, shownSnapshot) || displayChanged)
            {
                var expanded = (indexUpdate || displayChanged) && snapshot != null && shownSnapshot != null ? folderNodes.Where(pair => pair.Key != 0 && pair.Value.IsExpanded)
                    .Select(pair => shownSnapshot!.PathOf(pair.Key)).ToArray() : [];
                shownSnapshot = snapshot;
                shownFolder = -1;
                shownTypes = null;
                RebuildTree(snapshot);
                foreach (var path in expanded)
                    if (snapshot!.Find(path) is { } id && snapshot.Entries[id].IsDirectory)
                    {
                        ShowFolder(snapshot, id);
                        if (!folderBranches.ContainsKey(id)) LoadChildren(snapshot, id);
                        folderNodes[id].IsExpanded = true;
                    }
            }
            if (snapshot is not null && shownFolder != model.Folder)
            {
                shownFolder = model.Folder;
                ShowFolder(snapshot, model.Folder);
            }
            else if (snapshot is null) Crumbs.ItemsSource = null;
            ParentButton.IsEnabled = !busy && snapshot is not null && model.Folder > 0;
            Folders.IsEnabled = !busy;
            Rows.IsEnabled = !busy;
            DirectoryTab.IsChecked = model.View == SpaceView.Directory;
            LargeTab.IsChecked = model.View == SpaceView.LargeFiles;
            TypeTab.IsChecked = model.View == SpaceView.Types;
            GrowthTab.IsChecked = model.View == SpaceView.Growth;
            DirectoryTab.IsEnabled = LargeTab.IsEnabled = TypeTab.IsEnabled = GrowthTab.IsEnabled = snapshot is not null && !busy;
            KindMenu.SelectedValue = (int)model.Filter.Kind;
            var hasBounds = model.Filter.Minimum.HasValue || model.Filter.Maximum.HasValue ||
                model.Filter.ModifiedFrom.HasValue || model.Filter.ModifiedBefore.HasValue;
            var metric = model.LogicalSize ? T("大小与日期", "Size & date") : T("占用与日期", "Space & date");
            FilterButton.Content = metric + (hasBounds ? T(" · 已筛选", " · Filtered") : "");
            FilterSizeHeading.Text = model.LogicalSize ? T("文件逻辑大小（MiB）", "Logical file size (MiB)") : T("磁盘占用（MiB）", "Allocated space (MiB)");
            Filters.Visibility = Show(snapshot is not null && model.View == SpaceView.LargeFiles);
            SummaryBanner.Visibility = Show(snapshot is not null || busy);
            ScanSummary.Visibility = Visibility.Visible;
            KindMenu.IsEnabled = FilterButton.IsEnabled = !busy;

            var showTypes = snapshot is not null && model.View == SpaceView.Types;
            var showGrowth = snapshot is not null && model.View == SpaceView.Growth;
            Rows.Visibility = Show(snapshot is not null && !showTypes && !showGrowth);
            Types.Visibility = Show(showTypes);
            GrowthPanel.Visibility = Show(showGrowth);
            ListHeader.Visibility = Show(!showTypes && !showGrowth);
            RenderGrowth(snapshot, showGrowth, busy);
            var highlight = model.Result is not null && !busy ? model.TakeHighlight() : null;
            if (model.Result is not null && groupedTarget is { } targetGroup)
            {
                groupedTarget = null;
                if (ReferenceEquals(targetGroup.Snapshot, snapshot) && targetGroup.Folder == model.Folder)
                    highlight = model.FirstGroupedRow(targetGroup.Individual);
            }
            var restore = suspendedBrowse;
            if (snapshot is not null && model.Result is not null)
            {
                suspendedBrowse = null;
                if (restore is not null && (highlight.HasValue || restore.View != model.View ||
                    !string.Equals(restore.Folder, snapshot.PathOf(model.Folder), StringComparison.OrdinalIgnoreCase)))
                    restore = null;
            }
            else restore = null;
            if (!ReferenceEquals(shownResult, model.Result) || displayChanged || restore is not null)
            {
                shownResult = model.Result;
                page = indexUpdate || displayChanged || restore is not null
                    ? Math.Min(restore?.Page ?? page, Math.Max(0, ((shownResult?.Indices.Length ?? 0) - 1) / PageSize)) : 0;
                if (highlight is { } id) SeekPage(id);
                FillPage(indexUpdate || displayChanged || restore is not null, displayChanged, restore);
            }
            if (highlight is { } target)
            {
                var before = page;
                SeekPage(target);
                if (before != page) FillPage();
                if (pageRows.FirstOrDefault(row => row.Id == target) is { } row)
                {
                    Rows.SelectedItems.Clear();
                    Rows.SelectedItems.Add(row);
                    inspecting = target;
                    Rows.ScrollIntoView(row);
                }
            }
            if (!ReferenceEquals(shownTypes, model.TypeTotals))
            {
                shownTypes = model.TypeTotals;
                RenderDistributionBar(snapshot, shownTypes);
                if (snapshot is not null)
                {
                    var total = snapshot.Entries[0].TotalBytes(model.LogicalSize);
                    Types.ItemsSource = shownTypes.Select(group => new SpaceTypeRow(group.Kind, WorkspaceLocalization.Translate(SpaceKinds.Label(group.Kind)),
                        T($"{group.Count:N0} 个文件", $"{group.Count:N0} files"), SpaceLabels.Size(group.Bytes), Percentage(group.Bytes, total),
                        group.Unknown == 0 ? "" : T($"{group.Unknown:N0} 个占用未知", $"{group.Unknown:N0} unknown"), SpaceChartColors.SegmentBrush(group.Kind, ActualTheme))).ToArray();
                }
                else Types.ItemsSource = null;
            }

            StorageBarHost.IsHitTestVisible = SegmentLegend.IsHitTestVisible = !busy;
            foreach (var segment in segments)
            {
                segment.Bar.IsEnabled = segment.Legend.IsEnabled = !busy;
                segment.SetSelected(model.View == SpaceView.LargeFiles && model.Filter.Kind == segment.Kind);
            }
            RenderListState(snapshot, showTypes, showGrowth);
            RenderMap(snapshot);
            if (displayChanged) Treemap.RefreshDisplay();
            RenderInspector();
            RenderFooter();
        }
        finally { rendering = false; }
    }

    private void RenderSummary(SpaceSnapshot? snapshot)
    {
        var scope = ReadScope();
        if (!string.Equals(measuredRoot, scope, StringComparison.OrdinalIgnoreCase) || Environment.TickCount64 - volumeReadAt > 2000)
        {
            measuredRoot = scope;
            volumeReadAt = Environment.TickCount64;
            selectedVolume = SpaceVolume.ReadLocalRoot(scope);
        }
        IssuesButton.Visibility = Show(snapshot is { IsPartial: true });
        IssuesButton.Content = snapshot is { Skipped: > 0 } ? T($"扫描详情 · {snapshot.Skipped:N0}", $"Scan details · {snapshot.Skipped:N0}") : T("扫描详情", "Scan details");
        VolumeSummary.Visibility = Show(snapshot is not null || model.Scanning || model.Recycling || selectedVolume is not null);
        if (model.Scanning && model.ScanProgress is { } progress)
        {
            ScopeSummary.Text = selectedVolume is { } scanning ? Capacity(scanning) : progress.Stage;
            VolumeSummary.Text = T(
                $"{progress.Stage} · 已统计 {SpaceLabels.Size(progress.Bytes)} · {progress.Files:N0} 个文件 · {progress.Folders:N0} 个目录 · 跳过或变化 {progress.Skipped:N0} · {SpaceLabels.Elapsed(progress.Elapsed)}",
                $"{progress.Stage} · {SpaceLabels.Size(progress.Bytes)} scanned · {progress.Files:N0} files · {progress.Folders:N0} folders · {progress.Skipped:N0} skipped · {SpaceLabels.Elapsed(progress.Elapsed)}");
        }
        else if (model.Recycling && model.RecycleProgress is { } work)
        {
            ScopeSummary.Text = T($"正在移入回收站 · {work.Finished:N0} / {work.Total:N0} 项", $"Moving to Recycle Bin · {work.Finished:N0} / {work.Total:N0}");
            VolumeSummary.Text = work.Path;
        }
        else if (selectedVolume is { } selectedDisk && snapshot is not null &&
            !string.Equals(snapshot.Root, selectedDisk.Root, StringComparison.OrdinalIgnoreCase))
        {
            ScopeSummary.Text = Capacity(selectedDisk);
            VolumeSummary.Text = T($"下方显示 {snapshot.Root} 的目录统计。扫描可查看 {selectedDisk.Root} 的目录占用。", $"Showing stats for {snapshot.Root}. Scan to inspect {selectedDisk.Root}.");
        }
        else if (snapshot is not null)
        {
            var state = snapshot.Cancelled ? T("已取消 · 部分结果", "Cancelled · Partial") : snapshot.IsPartial ? T("部分结果", "Partial") : T("扫描完成", "Scan complete");
            var totalSize = SpaceLabels.Size(snapshot.Entries[0].TotalBytes(model.LogicalSize));
            ScopeSummary.Text = $"{(model.LogicalSize ? T("文件逻辑大小", "Logical size") : T("已统计空间", "Scanned space"))} {totalSize}   ·   {state}";
            if (!string.Equals(snapshot.Root, ReadScope(), StringComparison.OrdinalIgnoreCase)) ScopeSummary.Text += T("   ·   当前结果 ", "   ·   Showing ") + snapshot.Root;
            ToolTipService.SetToolTip(ScopeSummary, snapshot.Root);
            var stats = T($"{snapshot.ScanMethod} · {snapshot.Files:N0} 个文件 · {snapshot.Folders:N0} 个目录", $"{snapshot.ScanMethod} · {snapshot.Files:N0} files · {snapshot.Folders:N0} folders");
            if (snapshot.Entries is not IIndexedSpaceView) stats += " · " + SpaceLabels.Elapsed(snapshot.Elapsed);
            if (snapshot.IsWholeVolume && snapshot.Volume is { } savedDisk)
            {
                var disk = selectedVolume is { } selected && string.Equals(selected.Root, savedDisk.Root, StringComparison.OrdinalIgnoreCase) ? selected : savedDisk;
                ScopeSummary.Text = Capacity(disk);
                var attributed = snapshot.Entries[0].CountedBytes;
                var difference = disk.DifferenceFrom(attributed) - disk.ReservedBytes - savedDisk.NtfsAttributeBytes - savedDisk.IndexCacheBytes;
                var reserved = disk.ReservedBytes > 0 ? T($" · Windows 预留 {SpaceLabels.Size(disk.ReservedBytes)}", $" · Windows reserved {SpaceLabels.Size(disk.ReservedBytes)}") : "";
                var cache = savedDisk.IndexCacheBytes > 0 ? T($" · 本机索引缓存 {SpaceLabels.Size(savedDisk.IndexCacheBytes)}", $" · Index cache {SpaceLabels.Size(savedDisk.IndexCacheBytes)}") : "";
                var attributes = savedDisk.NtfsAttributeBytes > 0 ? T($" · NTFS 索引及附加流 {SpaceLabels.Size(savedDisk.NtfsAttributeBytes)}", $" · NTFS metadata {SpaceLabels.Size(savedDisk.NtfsAttributeBytes)}") : "";
                var remainder = difference == 0 ? T("已核对全部已用空间", "All used space accounted") : difference > 0 ? T($"尚未归属 {SpaceLabels.Size(difference)}", $"Unattributed {SpaceLabels.Size(difference)}") : T($"快照比当前磁盘已用多 {SpaceLabels.Size(-difference)}", $"Snapshot exceeds current usage by {SpaceLabels.Size(-difference)}");
                VolumeSummary.Text = T($"已归属文件 {SpaceLabels.Size(attributed)} · {remainder}{reserved}{attributes}{cache} · {state} · {stats}", $"Files {SpaceLabels.Size(attributed)} · {remainder}{reserved}{attributes}{cache} · {state} · {stats}");
                if (model.LogicalSize) VolumeSummary.Text = T($"文件逻辑大小 {totalSize} · ", $"Logical size {totalSize} · ") + VolumeSummary.Text;
            }
            else if (snapshot.Volume is { } containing) VolumeSummary.Text = stats + "   |   " + Capacity(containing);
            else VolumeSummary.Text = stats;
        }
        else
        {
            ScopeSummary.Text = selectedVolume is { } disk ? Capacity(disk) : T("选择要分析的磁盘或文件夹。", "Select a drive or folder to analyze.");
            ToolTipService.SetToolTip(ScopeSummary, null);
            VolumeSummary.Text = selectedVolume is null ? "" : T("开始扫描后可查看各目录的占用。", "Start a scan to inspect folder usage.");
        }
        ToolTipService.SetToolTip(VolumeSummary, VolumeSummary.Text);
    }

    private static string Capacity(SpaceVolume disk) =>
        T($"{disk.Root} 磁盘已用 {SpaceLabels.Size(disk.UsedBytes)} / {SpaceLabels.Size(disk.TotalBytes)} · 可用 {SpaceLabels.Size(disk.FreeBytes)}",
          $"{disk.Root} Used {SpaceLabels.Size(disk.UsedBytes)} / {SpaceLabels.Size(disk.TotalBytes)} · Free {SpaceLabels.Size(disk.FreeBytes)}");

    private void RenderDistributionBar(SpaceSnapshot? snapshot, IReadOnlyList<SpaceTypeTotal> groups)
    {
        segments.Clear();
        SegmentedStorageBar.Children.Clear();
        SegmentedStorageBar.ColumnDefinitions.Clear();
        SegmentLegend.Children.Clear();

        var counted = snapshot?.Entries[0].TotalBytes(model.LogicalSize) ?? 0;
        var nonEmpty = groups.Where(group => group.Bytes > 0).OrderByDescending(group => group.Bytes).ToArray();
        var remaining = !model.LogicalSize && snapshot is { IsWholeVolume: true, Volume: { } disk }
            ? Math.Max(0, (selectedVolume?.Root == disk.Root ? selectedVolume : disk).DifferenceFrom(counted)) : 0;
        long reserved = !model.LogicalSize && snapshot is { IsWholeVolume: true, Volume: { } saved } ? (selectedVolume?.Root == saved.Root ? selectedVolume : saved).ReservedBytes : 0;
        long attributes = !model.LogicalSize && snapshot is { IsWholeVolume: true, Volume: { } scanned } ? scanned.NtfsAttributeBytes : 0;
        long indexCache = !model.LogicalSize && snapshot is { IsWholeVolume: true, Volume: { } indexed } ? indexed.IndexCacheBytes : 0;
        long unresolved = Math.Max(0, remaining - reserved - attributes - indexCache);
        if (snapshot is null || nonEmpty.Length == 0 && remaining == 0)
        {
            StorageBarHost.Visibility = SegmentLegendViewport.Visibility = Visibility.Collapsed;
            return;
        }

        StorageBarHost.Visibility = SegmentLegendViewport.Visibility = Visibility.Visible;
        var style = (Style)Resources["SpaceTypeButtonStyle"];
        foreach (var group in nonEmpty)
        {
            var size = SpaceLabels.Size(group.Bytes);
            var summary = $"{WorkspaceLocalization.Translate(SpaceKinds.Label(group.Kind))} · {size} ({Percentage(group.Bytes, counted + remaining):0.#}%)";
            var segment = new SpaceUsageSegment(group.Kind, SpaceChartColors.SegmentBrush(group.Kind, ActualTheme), size, summary, style, SelectSegment, FocusHoveredSegment);
            Grid.SetColumn(segment.Bar, segments.Count);
            SegmentedStorageBar.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength((double)group.Bytes / (counted + remaining), GridUnitType.Star),
                MinWidth = 2
            });
            segments.Add(segment);
            SegmentedStorageBar.Children.Add(segment.Bar);
            SegmentLegend.Children.Add(segment.Legend);
        }
        AddVolumeSegment(T("Windows 预留", "Windows reserved"), reserved, T("由 Windows 报告的卷预留空间。", "Volume space reserved by Windows."));
        AddVolumeSegment(T("NTFS 索引及附加流", "NTFS metadata"), attributes, T("包含 NTFS 目录索引、命名数据流和其他非驻留属性。", "Includes NTFS directory indexes, alternate data streams, and non-resident attributes."));
        AddVolumeSegment(T("本机索引缓存", "Index cache"), indexCache, T("当前卷上自建索引数据库及日志的实际占用。", "Disk space used by the local FileKite search index on this drive."));
        AddVolumeSegment(T("尚未归属", "Unattributed"), unresolved, T("本次快照未核对到的已用空间，包含扫描期间的变化。", "Used space not matched in this snapshot, including concurrent changes."));

        void AddVolumeSegment(string title, long amount, string explanation)
        {
            if (amount <= 0) return;
            var gap = new Border { Height = 9, Background = FileAssistant.App.Resources.WorkspaceMaterials.ThemeBrush(ActualTheme, "WorkspaceBorderBrush"), CornerRadius = new CornerRadius(3) };
            Grid.SetColumn(gap, SegmentedStorageBar.ColumnDefinitions.Count);
            SegmentedStorageBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength((double)amount / Math.Max(1, counted + remaining), GridUnitType.Star), MinWidth = 2 });
            SegmentedStorageBar.Children.Add(gap);
            var label = new TextBlock { Text = $"{title} {SpaceLabels.Size(amount)}", FontSize = 11.5 };
            ToolTipService.SetToolTip(label, explanation);
            SegmentLegend.Children.Add(label);
        }

        if (!WorkspaceMotion.Enabled) return;
        // Smooth left-to-right capacity bar growth animation
        try
        {
            var barVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(SegmentedStorageBar);
            barVisual.CenterPoint = System.Numerics.Vector3.Zero;
            var comp = barVisual.Compositor;
            var ease = comp.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.22f, 1f), new System.Numerics.Vector2(0.36f, 1f));
            var grow = comp.CreateVector3KeyFrameAnimation();
            grow.InsertKeyFrame(0f, new System.Numerics.Vector3(0.05f, 1f, 1f));
            grow.InsertKeyFrame(1f, System.Numerics.Vector3.One, ease);
            grow.Duration = TimeSpan.FromMilliseconds(380);
            barVisual.StartAnimation("Scale", grow);
        }
        catch (Exception) { }
    }

    private bool presentationPaused;
    internal void PausePresentation(bool paused)
    {
        presentationPaused = paused;
        UpdateRadarAnimation(active && model.IsBusy);
    }

    private bool radarSpinning;
    private void UpdateRadarAnimation(bool active)
    {
        if (SpaceRadarBadge is null) return;
        active &= !presentationPaused;
        SpaceRadarBadge.Visibility = Show(active);
        if (radarSpinning == active) return;
        radarSpinning = active;
        if (Resources["SpaceRadarSpinStoryboard"] is Microsoft.UI.Xaml.Media.Animation.Storyboard board)
        {
            if (active && WorkspaceMotion.Enabled) board.Begin(); else board.Stop();
        }
    }

    private void FocusHoveredSegment(SpaceKind? hovered)
    {
        foreach (var seg in segments)
            seg.SetDimmed(hovered.HasValue && seg.Kind != hovered.Value);
    }

    private void SelectSegment(SpaceKind kind)
    {
        if (!model.IsBusy) model.ToggleSegment(kind);
    }

    private void RenderListState(SpaceSnapshot? snapshot, bool showTypes, bool showGrowth)
    {
        var result = model.Result;
        var count = result?.Indices.Length ?? 0;
        var totalPages = Math.Max(1, (count + PageSize - 1) / PageSize);
        PageButtons.Visibility = Show(!showTypes && !showGrowth && totalPages > 1);
        PrevPage.IsEnabled = page > 0;
        NextPage.IsEnabled = page + 1 < totalPages;
        PageNumber.Text = $"{page + 1:N0} / {totalPages:N0}";
        PageFooter.Visibility = Visibility.Visible;
        ResultsSummary.Text = snapshot is null
            ? (selectedVolume is { } disk ? $"{Capacity(disk)}   ·   " + T("点击「开始扫描」查看目录与大文件", "Click \"Start scan\" to inspect folders and large files") : T("0 项   ·   选择磁盘或文件夹后开始扫描", "0 items   ·   Choose a drive or folder to start scanning"))
            : showTypes ? T("扫描范围内的类型分布 · 选择类型查看文件", "Type breakdown in scope · Select a type to view files")
            : showGrowth ? GrowthFooterText()
            : result is null ? "" : ResultLabel(result);
        ToolTipService.SetToolTip(ResultsSummary, ResultsSummary.Text);
        NameHeader.Content = SortLabel(T("名称", "Name"), SpaceSort.Name);
        var primary = model.LogicalSize ? SpaceSort.Logical : SpaceSort.Allocated;
        var secondary = model.LogicalSize ? SpaceSort.Allocated : SpaceSort.Logical;
        SpaceHeader.Tag = primary.ToString();
        SizeHeader.Tag = secondary.ToString();
        SpaceHeader.Content = SortLabel(model.LogicalSize ? T("逻辑大小", "Logical size") : T("占用空间", "Allocated"), primary);
        SizeHeader.Content = SortLabel(model.LogicalSize ? T("占用空间", "Allocated") : T("逻辑大小", "Logical size"), secondary);
        DateHeader.Content = SortLabel(T("修改日期", "Modified"), SpaceSort.Modified);

        var busy = model.IsBusy;
        var growthLoading = showGrowth && model.IsComputingGrowth && model.GrowthReport is null;
        var growthEmpty = showGrowth && !model.IsComputingGrowth && (model.GrowthReport is null || model.GrowthReport.Items.Count == 0);
        Empty.Visibility = Show((showGrowth ? growthLoading || growthEmpty : model.IsLoadingView) || snapshot is null || (showTypes ? model.TypeTotals.Count == 0 : !showGrowth && count == 0));
        ClearEmptyFilter.Visibility = Show(snapshot is not null && !busy && !model.IsLoadingView && count == 0 && model.View == SpaceView.LargeFiles && model.Filter != new SpaceFilter());
        EmptyActions.Visibility = Show(snapshot is null && !busy);
        EmptyScanButton.IsEnabled = !busy && ReadScope().Length > 0;
        if (model.Scanning)
        {
            EmptyTitle.Text = T("正在统计目录占用", "Calculating folder usage");
            EmptyBody.Text = model.ScanProgress is { LargestFolders.Count: > 0 } progress
                ? string.Join("\n", progress.LargestFolders.Select(item => $"{item.Name}   {SpaceLabels.Size(item.Bytes)}"))
                : T("文件和目录数量会随扫描更新。", "File and folder counts update as the scan progresses.");
        }
        else if (snapshot is null)
        {
            EmptyTitle.Text = T("开始空间分析", "Start Space Analysis");
            EmptyBody.Text = selectedVolume is { } selectedDisk
                ? $"{Capacity(selectedDisk)}\n" + T("点击「开始扫描」查看目录占用排行、大文件与空间矩形图。", "Click \"Start scan\" to view largest folders, large files, and treemap.")
                : T("选择磁盘或文件夹后开始扫描，查看彩色容量分布条、目录占用排行、大文件与空间矩形图。", "Choose a drive or folder to inspect usage distribution, largest folders, large files, and treemap.");
        }
        else if (showGrowth && model.IsComputingGrowth)
        {
            EmptyTitle.Text = T("正在对比空间快照", "Comparing space snapshots");
            EmptyBody.Text = T("正在计算各目录净变化并定位变胖热点…", "Calculating net folder deltas and hotspots…");
        }
        else if (showGrowth)
        {
            EmptyTitle.Text = model.GrowthReport is null
                ? T("已记录本次空间基线", "Current space baseline saved")
                : T("相比所选基线暂无显著变化", "No significant changes vs. selected baseline");
            EmptyBody.Text = model.GrowthReport is null
                ? T("下次再次扫描此位置时，即可一键对比哪些文件夹变胖了。你也可以点击右上角「保存基线」固定当前状态。", "Scan this location again later to see which folders grew. You can also click \"Save baseline\" to pin this snapshot.")
                : T("所有目录变化均小于 1 MiB；可切换其他历史基线或稍后重新扫描。", "All folder deltas are under 1 MiB. Try another baseline or rescan later.");
        }
        else if (model.IsLoadingView)
        {
            EmptyTitle.Text = T("正在整理结果", "Organizing results");
            EmptyBody.Text = "";
        }
        else
        {
            EmptyTitle.Text = model.View == SpaceView.LargeFiles ? T("没有符合条件的文件", "No matching files") :
                model.View == SpaceView.Types ? T("没有可统计的文件", "No files to summarize") :
                snapshot.Entries[model.Folder].IsPartial ? T("未读取到目录内容", "Could not read folder contents") : T("此目录没有内容", "This folder is empty");
            EmptyBody.Text = model.View == SpaceView.LargeFiles ? T("可调整类型、占用或日期筛选。", "Try adjusting type, size, or date filters.") :
                snapshot.Entries[model.Folder].IsPartial ? T("可从扫描详情查看原因。", "Open Scan details to see why.") : "";
        }
    }

    private string ResultLabel(SpaceQueryResult result)
    {
        if (model.View == SpaceView.Directory && model.Snapshot is { } snapshot && snapshot.Entries[model.Folder].UnknownAllocation && result.Indices.Length == 0)
            return T("此目录的占用未知", "Allocated size unavailable for this folder");
        var scope = model.View == SpaceView.Directory ? T("本层已统计", "Current level") :
            model.Filter == new SpaceFilter() ? T("扫描范围内文件占用", "Total in scope") : T("筛选结果占用", "Filtered total");
        var unknown = result.Unknown > 0 ? T($" · {result.Unknown:N0} 项不完整", $" · {result.Unknown:N0} partial") : "";
        if (model.LogicalSize) scope = model.View == SpaceView.Directory ? T("本层逻辑大小", "Current level logical") : T("文件逻辑大小", "Logical size");
        return T($"{result.Indices.Length:N0} 项 · {scope} {SpaceLabels.Size(result.Bytes)}{unknown}", $"{result.Indices.Length:N0} items · {scope} {SpaceLabels.Size(result.Bytes)}{unknown}");
    }

    private string SortLabel(string title, SpaceSort sort) => title + (model.Sort != sort ? "" : model.Descending ? " ↓" : " ↑");

    private void FillPage(bool preservePosition = false, bool forceDisplay = false, BrowseState? restore = null)
    {
        SpaceRow[] next = shownSnapshot is { } snapshot && shownResult is { } result
            ? result.Indices.Skip(page * PageSize).Take(PageSize)
                .Select(id => new SpaceRow(snapshot, id, showFolder: model.View == SpaceView.LargeFiles, logicalSize: model.LogicalSize)).ToArray() : [];
        if (preservePosition && !forceDisplay && next.Length == pageRows.Length && next.Zip(pageRows).All(pair => pair.First.SameDisplay(pair.Second))) return;
        var selected = restore?.Selected ?? (preservePosition ? Rows.SelectedItems.OfType<SpaceRow>().Select(row => (row.Path, row.Identity)).ToHashSet() : null);
        var scroll = preservePosition ? MarqueeSelection.FindScroller(Rows) : null;
        var offset = restore?.Offset ?? scroll?.VerticalOffset ?? 0;
        pageRows = next;
        inspecting = null;
        Rows.ItemsSource = pageRows;
        if (preservePosition)
        {
            if (selected?.Count > 0)
                foreach (var row in pageRows)
                    if (selected.Contains((row.Path, row.Identity))) Rows.SelectedItems.Add(row);
            if (restore?.InspectedPath is { } path)
                inspecting = pageRows.FirstOrDefault(row => row.Path == path)?.Id;
            if (scroll is not null) { Rows.UpdateLayout(); scroll.ChangeView(null, offset, null, true); }
        }
        else if (pageRows.Length > 0) Rows.ScrollIntoView(pageRows[0]);
    }

    private void SeekPage(int id)
    {
        if (shownResult is null) return;
        var index = Array.IndexOf(shownResult.Indices, id);
        if (index >= 0) page = index / PageSize;
    }

    private void MovePage(int delta)
    {
        if (model.IsBusy) return;
        page += delta;
        FillPage();
        Render();
    }

    private void RenderMap(SpaceSnapshot? snapshot)
    {
        var map = model.Map;
        var shown = snapshot is not null && model.View != SpaceView.Growth && map?.Folder == model.Folder;
        MapRegion.Visibility = Show(shown);
        var folder = shown ? snapshot!.Entries[model.Folder].Name : "";
        if (shown && string.IsNullOrEmpty(folder)) folder = snapshot!.Root;
        MapSummary.Text = map is { Bytes: > 0 }
            ? $"{folder} · {SpaceLabels.Size(map.Bytes)}"
            : T($"{folder} · 没有可绘制的已统计占用", $"{folder} · No measured usage");
        ToolTipService.SetToolTip(MapSummary, MapSummary.Text + Environment.NewLine + T("面积表示占用空间，颜色表示类型。单击定位，双击文件夹进入。", "Area shows allocated space; color shows type. Click to locate, double-click folders to open."));
        UpdateMapHeight();
    }

    private void UpdateMapHeight()
    {
        if (Treemap is null) return;
        var available = MaximumMapHeight;
        var canResize = MapRegion.Visibility == Visibility.Visible && model.Map is { Bytes: > 0 } && available >= MinimumMapHeight;
        var expanded = canResize && mapHeight >= MinimumMapHeight;
        MapResize.Visibility = Show(canResize);
        MapToggle.IsEnabled = canResize;
        MapToggleLabel.Text = expanded ? T("收起空间矩形图", "Collapse treemap") : T("展开空间矩形图", "Expand treemap");
        Treemap.Visibility = Show(expanded);
        MapRow.Height = expanded ? new GridLength(Math.Min(mapHeight, available)) : GridLength.Auto;
        Treemap.SetData(expanded ? model.Snapshot : null, expanded ? model.Map : null);
    }

    private double MaximumMapHeight
    {
        get
        {
            // A WinUI grid can arrange at its children's minimum height even when its viewport clips it.
            var height = Math.Min(Center.ActualHeight, Math.Min(Center.MaxHeight, centerViewportHeight));
            return Math.Clamp(height - (model.View == SpaceView.LargeFiles ? 250 : 212), 0, 380);
        }
    }
    private double CollapsedMapHeight => MapToggle.ActualHeight + MapRegion.Margin.Bottom + 4;

    private void RenderFooter()
    {
        var selection = CurrentSelection();
        var waiting = model.Pending.Count;
        SelectionSummary.Text = T($"已选 {selection.Length:N0} 项   ·   待处理 {waiting:N0} 项", $"{selection.Length:N0} selected   ·   {waiting:N0} pending");
        ReviewButton.Content = T($"核对待处理 · {waiting:N0}", $"Review · {waiting:N0}");
        ReviewButton.IsEnabled = FooterReview.IsEnabled = !model.IsBusy && waiting > 0;
        FooterReview.Visibility = Show(!DetailsPane.IsPaneOpen && waiting > 0);
        ResultButton.Visibility = Show(model.RecycleReport is not null);
        CollapsedResultButton.Visibility = Show(!DetailsPane.IsPaneOpen && model.RecycleReport is not null);
        ResultButton.IsEnabled = CollapsedResultButton.IsEnabled = !model.Recycling;
        StageButton.IsEnabled = !model.IsBusy && selection.Any(model.CanQueue);
        Feedback.Text = model.Message.Length > 0 ? WorkspaceLocalization.Translate(model.Message) :
            model.RecycleReport is { } report ? ReportSummary(report) : "";
        Feedback.Visibility = Show(Feedback.Text.Length > 0);
        ToolTipService.SetToolTip(Feedback, Feedback.Text);
        FeedbackBar.Visibility = Show(Feedback.Visibility == Visibility.Visible || FooterReview.Visibility == Visibility.Visible || CollapsedResultButton.Visibility == Visibility.Visible);
    }

    private void RenderInspector()
    {
        var selection = CurrentSelection();
        var growth = model.View == SpaceView.Growth ? GrowthRows.SelectedItem as SpaceGrowthRow : null;
        InspectorScope.Visibility = Show(selection.Length > 1);
        if (selection.Length > 1) InspectorScope.Text = T($"已选 {selection.Length:N0} 项。详情与定位仅针对当前项，复制路径、使用到和加入待处理作用于全部所选可用项。打开仅限单选。",
            $"{selection.Length:N0} selected. Details and Reveal refer to the current item. Copy paths, Send to and Add to pending use eligible selected items. Open requires a single selection.");
        InspectorActions.Visibility = Show(selection.Length > 0);
        if (growth != null && selection.Length == 0)
        {
            inspecting = null;
            InspectorEmpty.Visibility = Visibility.Collapsed;
            InspectorItem.Visibility = Visibility.Visible;
            InspectorName.Text = growth.Name;
            InspectorPath.Text = growth.FullPath;
            ToolTipService.SetToolTip(InspectorPath, growth.FullPath);
            InspectorStats.Text = growth.BeforeAfter + " · " + growth.DeltaText;
            InspectorNote.Text = growth.IsRemoved ? T("已移除，仅显示历史信息", "Removed. Showing history only.") : T("当前快照中无法定位", "Unavailable in the current snapshot");
            InspectorNote.Visibility = Visibility.Visible;
            MigrateButton.Visibility = VerifyVolume.Visibility = FilePreview.Visibility = Visibility.Collapsed;
            FilePreview.File = null;
            Treemap.Select(null);
            return;
        }
        if (shownSnapshot is not { } snapshot || selection.Length == 0)
        {
            inspecting = null;
            InspectorEmpty.Visibility = Visibility.Visible;
            InspectorItem.Visibility = Visibility.Collapsed;
            FilePreview.File = null;
            Treemap.Select(null);
            return;
        }

        var id = inspecting is { } value && selection.Contains(value) ? value : selection[^1];
        inspecting = id;
        var row = new SpaceRow(snapshot, id, model.ProgramLabel(id));
        var entry = snapshot.Entries[id];
        InspectorEmpty.Visibility = Visibility.Collapsed;
        InspectorItem.Visibility = Visibility.Visible;
        InspectorItem.IsHitTestVisible = !model.IsBusy;
        InspectorName.Text = row.Name;
        InspectorPath.Text = row.Path;
        ToolTipService.SetToolTip(InspectorPath, row.Path);
        InspectorStats.Text = (growth == null ? "" : growth.BeforeAfter + " · " + growth.DeltaText + Environment.NewLine) + T($"{row.Kind} · {row.DateAndTime}\n占用空间 {row.Allocated}\n文件大小 {row.Logical}", $"{WorkspaceLocalization.Translate(row.Kind)} · {row.DateAndTime}\nAllocated {row.Allocated}\nLogical {row.Logical}");
        InspectorNote.Text = row.Note;
        InspectorNote.Visibility = Show(row.Note.Length > 0);
        VerifyVolume.Visibility = Show(!snapshot.ScanMethod.Contains("NTFS", StringComparison.OrdinalIgnoreCase) && entry.IsDirectory && entry.IsPartial && !entry.IsCloud && !entry.Stamp.IsReparsePoint &&
            snapshot.Volume is { } volume && CanVerifyVolume(volume));
        OpenItem.IsEnabled = selection.Length == 1 && !entry.IsSkipped && !entry.IsCloud;
        TransferButton.IsEnabled = selection.Any(item => !snapshot.Entries[item].IsSkipped);
        var canMigrate = selection.Length == 1 && entry.IsDirectory && id != 0 && !entry.IsSkipped && !entry.IsCloud && !entry.Stamp.IsReparsePoint;
        MigrateButton.Visibility = Show(canMigrate);
        MigrateButton.IsEnabled = canMigrate && !model.IsBusy;
        FilePreview.Visibility = Show(DetailsPane.IsPaneOpen && !entry.IsDirectory && !entry.IsSkipped && !entry.IsCloud && !entry.Stamp.IsReparsePoint && !model.IsBusy);
        FilePreview.Glyph = row.Glyph;
        var preview = FilePreview.Visibility == Visibility.Visible ? snapshot.FileOf(id) : null;
        if (FilePreview.File != preview) FilePreview.File = preview;
        Treemap.Select(id);
    }

    private int[] CurrentSelection()
    {
        if (model.View == SpaceView.Growth)
            return GrowthRows.SelectedItem is SpaceGrowthRow { IsRemoved: false } row && shownSnapshot?.Find(row.FullPath) is { } id ? [id] : [];
        if (model.View == SpaceView.Types) return [];
        return Rows.SelectedItems.OfType<SpaceRow>().Select(row => row.Id).ToArray();
    }
    private string ReadScope()
    {
        var path = ScopeBox.Text.Trim().Trim('"');
        return path.Length == 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' ? path + "\\" : path;
    }

    private void UpdateDriveSelection()
    {
        var scope = ReadScope().Replace('/', '\\');
        var index = drives.Select((drive, i) => (drive, i)).FirstOrDefault(pair =>
            scope.StartsWith(pair.drive.Root, StringComparison.OrdinalIgnoreCase));
        DriveMenu.SelectedValue = index.drive is null ? 0 : index.i + 1;
    }

    private void Scope_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ScanButton is null) return;
        ToolTipService.SetToolTip(ScopeBox, ScopeBox.Text);
        UpdateDriveSelection();
        Render();
    }
    private void Drive_SelectionCommitted(object? sender, EventArgs e)
    {
        if (DriveMenu.SelectedValue is var value && value > 0 && value <= drives.Count) ScopeBox.Text = drives[value - 1].Root;
    }
    private async void Scope_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        await ScanFromInputAsync();
    }
    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanFromInputAsync();
    private static bool CanVerifyVolume(SpaceVolume volume)
    {
        try { return volume.Root.Length == 3 && new DriveInfo(volume.Root).DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
    private async void VerifyVolume_Click(object sender, RoutedEventArgs e)
    {
        if (model.IsBusy || model.Snapshot?.Volume is not { } volume) return;
        ScopeBox.Text = volume.Root;
        await ScanFromInputAsync(true);
    }
    internal async Task ScanFromExplorerAsync(string folder)
    {
        await model.WaitForScanAsync(App.InputStopping);
        App.InputStopping.ThrowIfCancellationRequested();
        ScopeBox.Text = folder;
        await ScanFromInputAsync();
    }

    private async Task ScanFromInputAsync(bool precise = false)
    {
        var scope = ReadScope();
        if (model.IsBusy || showingDialog || scope.Length == 0) return;
        if (model.Pending.Count > 0)
        {
            showingDialog = true;
            bool confirmed;
            try
            {
                confirmed = await Controls.BentoDialog.ConfirmAsync(this, new Controls.BentoConfirmOptions
                {
                    Title = T("重新扫描？", "Rescan?"),
                    Subtitle = T("本次扫描会清空待处理清单。需要处理的项目可从新结果中重新选择。", "This scan will clear the pending review list. You can re-select items from the new results."),
                    Glyph = "\uE72C",
                    PrimaryText = T("重新扫描", "Rescan"),
                    AutomationId = "SpaceRescanConfirm"
                });
            }
            finally { showingDialog = false; }
            if (!confirmed) return;
        }
        var rescan = model.Snapshot is { } current && string.Equals(Path.TrimEndingDirectorySeparator(scope),current.Root,StringComparison.OrdinalIgnoreCase);
        await model.ScanAsync(scope, precise || rescan);
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var paths = await FileInputSources.PickFolderAsync();
            if (!model.IsBusy && paths.Count > 0) ScopeBox.Text = paths[0];
        }
        catch (Exception error) { model.ShowMessage(T("无法打开文件夹选择器。", "Could not open folder picker. ") + error.Message); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => model.Cancel();
    private void Tab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<SpaceView>(tag, out var view)) model.Show(view);
        Render();
    }
    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<SpaceSort>(tag, out var sort)) model.SortBy(sort);
    }
    private void Kind_SelectionCommitted(object? sender, EventArgs e) => model.SetFilter(model.Filter with { Kind = (SpaceKind)KindMenu.SelectedValue });
    private void Types_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SpaceTypeRow row) model.SetFilter(model.Filter with { Kind = row.Kind });
    }
    private void Filter_Opening(object sender, object e)
    {
        const long mib = 1024 * 1024;
        MinimumSize.Text = (model.Filter.Minimum / (decimal)mib)?.ToString("0.######", CultureInfo.CurrentCulture) ?? "";
        MaximumSize.Text = (model.Filter.Maximum / (decimal)mib)?.ToString("0.######", CultureInfo.CurrentCulture) ?? "";
        ModifiedFrom.Date = model.Filter.ModifiedFrom;
        ModifiedThrough.Date = model.Filter.ModifiedBefore?.AddDays(-1);
        FilterError.Text = "";
    }
    private void ApplyFilter_Click(object sender, RoutedEventArgs e)
    {
        if (!TryBytes(MinimumSize.Text, out var min) || !TryBytes(MaximumSize.Text, out var max) || min > max)
        {
            FilterError.Text = T("请输入有效的占用范围，最小值应小于或等于最大值。", "Enter a valid size range where Min is less than or equal to Max.");
            return;
        }
        if (ModifiedFrom.Date?.Date > ModifiedThrough.Date?.Date)
        {
            FilterError.Text = T("开始日期不能晚于结束日期。", "Start date cannot be later than end date.");
            return;
        }
        try
        {
            var from = ModifiedFrom.Date is { } a ? new DateTimeOffset(a.Date) : (DateTimeOffset?)null;
            var before = ModifiedThrough.Date is { } b ? new DateTimeOffset(b.Date.AddDays(1)) : (DateTimeOffset?)null;
            model.SetFilter(new((SpaceKind)KindMenu.SelectedValue, min, max, from, before));
            FilterFlyout.Hide();
        }
        catch (ArgumentException) { FilterError.Text = T("该日期无法用于筛选，请选择其他日期。", "This date cannot be used for filtering."); }
    }
    private static bool TryBytes(string input, out long? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(input)) return true;
        if (!decimal.TryParse(input, NumberStyles.Number, CultureInfo.CurrentCulture, out var mib) || mib < 0 || mib > long.MaxValue / 1048576m) return false;
        result = (long)(mib * 1048576m);
        return true;
    }
    private void ClearEmptyFilter_Click(object sender, RoutedEventArgs e) => model.SetFilter(new());
    private void ClearFilter_Click(object sender, RoutedEventArgs e) { model.SetFilter(new()); FilterFlyout.Hide(); }
    private void PrevPage_Click(object sender, RoutedEventArgs e) => MovePage(-1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => MovePage(1);
    private void Center_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateMapHeight();
    private void Map_Resize(object? sender, double delta)
    {
        if (MapResize.Visibility != Visibility.Visible) return;
        var maximum = MaximumMapHeight;
        var collapsed = Math.Min(CollapsedMapHeight, maximum);
        var next = Math.Clamp(Math.Min(mapHeight, maximum) - delta, collapsed, maximum);
        if (mapHeight >= MinimumMapHeight && next < MinimumMapHeight)
        {
            reopenMapHeight = Math.Max(mapHeight, DefaultMapHeight);
            next = collapsed;
        }
        mapHeight = next;
        UpdateMapHeight();
    }
    private void MapToggle_Click(object sender, RoutedEventArgs e)
    {
        if (mapHeight >= MinimumMapHeight)
        {
            reopenMapHeight = mapHeight;
            mapHeight = CollapsedMapHeight;
        }
        else mapHeight = reopenMapHeight;
        UpdateMapHeight();
    }
    private void ToggleDetails_Click(object sender, RoutedEventArgs e) { DetailsPane.IsPaneOpen = !DetailsPane.IsPaneOpen; Render(); }
    private (SpaceSnapshot Snapshot, int Folder, HashSet<int> Individual)? groupedTarget;
    private void Treemap_ContextRequested(Button button, ContextRequestedEventArgs args, int id)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        if (id >= 0) ShowActions(button, args, snapshot, id, [id]);
        else
        {
            var menu = new MenuFlyout();
            var locate = new MenuFlyoutItem { RequestedTheme = ActualTheme, Text = T("定位到其他项目首行", "Show first grouped item") };
            locate.Click += (_, _) => { if (ReferenceEquals(snapshot, shownSnapshot)) Treemap_TileInvoked(button, id); };
            menu.Items.Add(locate);
            menu.ShowAt(button);
            args.Handled = true;
        }
    }

    private void Treemap_TileInvoked(object? sender, int id)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        groupedTarget = id < 0 ? (snapshot, model.Folder, Treemap.IndividualTiles()) : null;
        model.Browse(model.Folder, id >= 0 ? id : null);
        if (id < 0) Rows.Focus(FocusState.Programmatic);
    }
    private void Treemap_FolderInvoked(object? sender, int id) => model.Browse(id);
}
