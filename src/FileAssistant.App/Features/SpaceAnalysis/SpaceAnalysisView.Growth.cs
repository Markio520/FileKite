using FileAssistant.App.Controls;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.SpaceAnalysis;

public sealed partial class SpaceAnalysisView
{
    private SpaceGrowthReport? shownGrowthReport;
    private IReadOnlyList<SpaceBaselineSummary>? shownBaselines;

    private void RenderGrowth(SpaceSnapshot? snapshot, bool showGrowth, bool busy)
    {
        GrowthControls.Visibility = Show(showGrowth);
        var quickDelta = model.QuickGrowthDeltaBytes;
        var showQuickPill = snapshot is not null && !busy && !showGrowth && quickDelta is { } d && Math.Abs(d) >= 10 * 1024 * 1024;
        GrowthQuickPill.Visibility = Show(showQuickPill);
        if (showQuickPill && quickDelta is { } q)
        {
            var sign = q >= 0 ? "+" : "-";
            GrowthQuickPill.Content = T($"较上次 {sign}{SpaceLabels.Size(Math.Abs(q))}", $"vs. last {sign}{SpaceLabels.Size(Math.Abs(q))}");
            ToolTipService.SetToolTip(GrowthQuickPill, T("点击查看哪些文件夹变胖了", "Click to see which folders grew"));
        }

        if (!showGrowth) return;

        var list = model.Baselines;
        if (!ReferenceEquals(shownBaselines, list))
        {
            shownBaselines = list;
            BaselineMenu.ItemsSource = list.Count == 0
                ? new[] { new SelectionOption(0, T("暂无历史快照", "No baselines yet")) }
                : list.Select((b, idx) =>
                {
                    var pin = b.Pinned ? "★ " : "";
                    var shortLabel = $"{pin}{b.CapturedAt.ToLocalTime():MM/dd HH:mm}";
                    var label = $"{shortLabel} · {SpaceLabels.Size(b.TotalBytes)}";
                    return new SelectionOption(idx + 1, label, shortLabel);
                }).ToArray();
        }
        var selectedIdx = list.Count == 0 ? 0 : Array.FindIndex(list.ToArray(), b => b.Id == model.SelectedBaselineId) + 1;
        if (selectedIdx < 0) selectedIdx = 0;
        if (BaselineMenu.SelectedValue != selectedIdx) BaselineMenu.SelectedValue = selectedIdx;

        BaselineMenu.IsEnabled = !busy && list.Count > 0;
        HotspotsToggle.IsChecked = model.GrowthHotspotsOnly;
        HotspotsToggle.IsEnabled = !busy && !model.IsComputingGrowth;
        SaveBaselineButton.IsEnabled = !busy && snapshot is { Cancelled: false };
        DeleteBaselineButton.IsEnabled = !busy && !string.IsNullOrEmpty(model.SelectedBaselineId);

        var report = model.GrowthReport;
        if (ReferenceEquals(shownGrowthReport, report)) return;
        shownGrowthReport = report;

        if (report is null)
        {
            GrowthSummaryStrip.Visibility = Visibility.Collapsed;
            GrowthHeader.Visibility = Visibility.Collapsed;
            GrowthRows.ItemsSource = null;
            return;
        }

        GrowthSummaryStrip.Visibility = Visibility.Visible;
        GrowthHeader.Visibility = Show(report.Items.Count > 0);
        GrowthSummaryText.Text = T(
            $"基线 {report.Baseline.CapturedAt.ToLocalTime():MM/dd HH:mm}（{SpaceLabels.Size(report.Baseline.TotalBytes)}） → 当前 {SpaceLabels.Size(report.CurrentTotalBytes)}",
            $"Baseline {report.Baseline.CapturedAt.ToLocalTime():MM/dd HH:mm} ({SpaceLabels.Size(report.Baseline.TotalBytes)}) → Now {SpaceLabels.Size(report.CurrentTotalBytes)}");
        GrowthWarningText.Text = report.ScopeWarning;
        GrowthWarningText.Visibility = Show(report.ScopeWarning.Length > 0);

        var growBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "SystemFillColorCriticalBrush");
        var growBg = ResizableDialogShell.ResolveBrush(ActualTheme, "SystemFillColorCriticalBackgroundBrush");
        var shrinkBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSuccessBrush");
        var shrinkBg = ResizableDialogShell.ResolveBrush(ActualTheme, "OpSuccessSoftBrush");
        bool netPos = report.NetDeltaBytes >= 0;

        GrowthNetBadge.Background = netPos ? growBg : shrinkBg;
        GrowthNetBadge.BorderBrush = netPos ? growBrush : shrinkBrush;
        GrowthNetValue.Foreground = netPos ? growBrush : shrinkBrush;
        GrowthNetValue.Text = (netPos ? "+" : "-") + SpaceLabels.Size(Math.Abs(report.NetDeltaBytes));

        GrowthGrownBadge.Background = growBg;
        GrowthGrownValue.Foreground = growBrush;
        GrowthGrownValue.Text = "+" + SpaceLabels.Size(report.TotalGrownBytes);

        GrowthShrunkBadge.Background = shrinkBg;
        GrowthShrunkValue.Foreground = shrinkBrush;
        GrowthShrunkValue.Text = "-" + SpaceLabels.Size(report.TotalShrunkBytes);

        GrowthRows.ItemsSource = report.Items.Select(item =>
        {
            var pos = item.DeltaBytes >= 0;
            var deltaText = (pos ? "+" : "-") + SpaceLabels.Size(Math.Abs(item.DeltaBytes));
            var beforeAfter = $"{SpaceLabels.Size(item.PreviousBytes)} → {SpaceLabels.Size(item.CurrentBytes)}";
            var tag = item.IsNew ? T("新增", "New") : item.IsRemoved ? T("已移除", "Removed") : "";
            var displayName = item.RelativePath == "." ? T("（根目录直接文件）", "(Direct files in root)") : item.Name;
            return new SpaceGrowthRow(
                displayName,
                item.ParentRelativePath,
                item.FullPath,
                beforeAfter,
                deltaText,
                tag,
                item.SharePercent,
                pos,
                item.IsRemoved,
                pos ? growBrush : shrinkBrush,
                pos ? growBg : shrinkBg);
        }).ToArray();
    }

    private string GrowthFooterText()
    {
        if (model.IsComputingGrowth) return T("正在计算增量变化…", "Calculating growth deltas…");
        if (model.GrowthReport is not { } r) return T("双击目录可进入查看；支持保存固定快照基线", "Double-click a folder to inspect · Save pinned baselines anytime");
        var mode = r.HotspotsOnly ? T("变胖热点目录", "Growth hotspots") : T("全部变化目录", "All changed folders");
        return T($"{r.Items.Count:N0} 个{mode} · 双击目录直接进入定位大文件", $"{r.Items.Count:N0} {mode} · Double-click to open folder");
    }

    private void GrowthQuickPill_Click(object sender, RoutedEventArgs e) => model.Show(SpaceView.Growth);

    private void Baseline_SelectionCommitted(object? sender, EventArgs e)
    {
        if (rendering) return;
        var idx = BaselineMenu.SelectedValue - 1;
        if (idx >= 0 && idx < model.Baselines.Count)
            model.SelectBaseline(model.Baselines[idx].Id);
    }

    private void HotspotsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!rendering) model.SetGrowthHotspotsOnly(HotspotsToggle.IsChecked == true);
    }

    private async void SaveBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (showingDialog || model.IsBusy || model.Snapshot is not { Cancelled: false } snapshot) return;
        showingDialog = true;
        try
        {
            if (await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
            {
                Title = T("保存为固定基线？", "Save a pinned baseline?"),
                Subtitle = T("保存当前空间统计，供以后对比目录变化。", "Save current usage to compare folder changes later."),
                Items = [snapshot.Root], PrimaryText = T("保存基线", "Save baseline")
            }) && ReferenceEquals(snapshot, model.Snapshot)) await model.SavePinnedBaselineAsync();
        }
        finally { showingDialog = false; }
    }

    private async void DeleteBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (showingDialog || model.IsBusy || model.Baselines.FirstOrDefault(b => b.Id == model.SelectedBaselineId) is not { } baseline) return;
        showingDialog = true;
        try
        {
            if (await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
            {
                Title = T("删除历史基线？", "Delete this baseline?"),
                Subtitle = T("此操作不可撤销。磁盘上的原文件会保留。", "This cannot be undone. Your original files will be kept."),
                Items = [baseline.Label, baseline.Root], Danger = true, PrimaryText = T("删除基线", "Delete baseline")
            }) && baseline.Id == model.SelectedBaselineId && model.Baselines.Contains(baseline)) model.DeleteBaseline(baseline.Id);
        }
        finally { showingDialog = false; }
    }

    private void GrowthRows_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!active || rendering || model.View != SpaceView.Growth) return;
        RenderInspector();
        RenderFooter();
    }

    private void GrowthRows_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (GrowthRows.SelectedItem is SpaceGrowthRow row)
            model.BrowsePath(row.FullPath);
    }

    private void GrowthRows_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        var row = FindContainer<ListViewItem>(ContextTarget(GrowthRows, args), GrowthRows)?.Content as SpaceGrowthRow
            ?? (args.TryGetPosition(GrowthRows, out _) ? null : GrowthRows.SelectedItem as SpaceGrowthRow);
        if (row is null) return;
        GrowthRows.SelectedItem = row;
        if (!row.IsRemoved && snapshot.Find(row.FullPath) is { } id)
        {
            ShowActions(GrowthRows, args, snapshot, id, [id]);
            return;
        }
        args.Handled = true;
        var menu = new MenuFlyout();
        var parent = new MenuFlyoutItem { RequestedTheme = ActualTheme, Text = T("进入上级目录查看", "Show parent folder") };
        parent.Click += (_, _) => model.BrowsePath(Path.GetDirectoryName(row.FullPath) ?? snapshot.Root);
        menu.Items.Add(parent);
        if (args.TryGetPosition(sender, out var pt)) menu.ShowAt(sender, pt);
        else if (sender is FrameworkElement fe) menu.ShowAt(fe);
    }
}
