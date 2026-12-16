using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FileAssistant.App.Features.SpaceAnalysis;

public sealed partial class SpaceAnalysisView
{
    private void Rows_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!active || rendering) return;
        if (e.AddedItems.OfType<SpaceRow>().LastOrDefault() is { } row) inspecting = row.Id;
        RenderInspector();
        RenderFooter();
    }

    private void Rows_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        var container = FindContainer<ListViewItem>(ContextTarget(Rows, e), Rows);
        var target = container?.Content as SpaceRow ?? (e.TryGetPosition(Rows, out _) ? null : Rows.SelectedItem as SpaceRow);
        if (target is null) return;
        if (!Rows.SelectedItems.Contains(target))
        {
            Rows.SelectedItems.Clear();
            Rows.SelectedItems.Add(target);
        }
        ShowActions(Rows, e, snapshot, target.Id, CurrentSelection());
    }

    private void ShowActions(FrameworkElement anchor, ContextRequestedEventArgs e, SpaceSnapshot snapshot, int id, int[] selected)
    {
        var entry = snapshot.Entries[id];
        var menu = new MenuFlyout();
        void Add(string title, string glyph, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = title, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            item.Click += (_, _) =>
            {
                if (!model.IsBusy && ReferenceEquals(snapshot, model.Snapshot)) action();
            };
            menu.Items.Add(item);
        }
        if (model.View == SpaceView.Growth)
            Add(T("进入该目录查看", "Show folder contents"), "\uE8B7", () => model.Browse(id), entry.IsDirectory && !entry.IsSkipped);
        Add(entry.IsDirectory ? T("打开文件夹", "Open folder") : T("打开文件", "Open file"), "\uE8E5", () => model.Open(id),
            selected.Length == 1 && !entry.IsSkipped && !entry.IsCloud);
        Add(T("在资源管理器中定位", "Reveal in Explorer"), "\uED25", () => model.Reveal(id), selected.Length == 1);
        Add(T("复制完整路径", "Copy full path"), "\uE8C8", () => model.CopyPaths(selected));
        Add(entry.IsDirectory ? T("在此目录查重", "Find duplicates here") : T("查找相同副本", "Find duplicate copies"), "\uE721",
            () => App.ShowDuplicates(entry.IsDirectory ? snapshot.PathOf(id) : null, entry.IsDirectory ? null : snapshot.PathOf(id)),
            selected.Length == 1 && !entry.IsCloud && !entry.IsSkipped);
        if (selected.Length == 1 && entry.IsDirectory && id != 0 && !entry.IsCloud && !entry.IsSkipped && !entry.Stamp.IsReparsePoint)
            Add(T("无损搬家到其他盘…", "Migrate folder losslessly…"), "\uE8DE", () => _ = OpenMigrationWizardAsync(snapshot.PathOf(id)));
        if (model.View == SpaceView.LargeFiles && !entry.IsDirectory)
            Add(T("在目录内容中显示", "Show in folder contents"), "\uE8B7", () => model.Browse(entry.Parent, id), selected.Length == 1);
        menu.Items.Add(new MenuFlyoutSeparator());
        var transfer = new MenuFlyoutSubItem { Text = T("使用到…", "Send to…"), IsEnabled = selected.Any(item => !snapshot.Entries[item].IsSkipped) };
        foreach (var item in TransferItems(snapshot, selected)) transfer.Items.Add(item);
        menu.Items.Add(transfer);
        Add(T("加入待处理清单", "Add to pending list"), "\uE710", () => model.AddToPending(selected),
            selected.Any(model.CanQueue));
        if (e.TryGetPosition(anchor, out var position)) menu.ShowAt(anchor, new FlyoutShowOptions { Position = position });
        else menu.ShowAt(anchor);
        e.Handled = true;
    }

    private async void Rows_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (FindContainer<ListViewItem>(e.OriginalSource, Rows)?.Content is not SpaceRow row) return;
        e.Handled = true;
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        if (row.IsDirectory) model.Browse(row.Id);
        else if (!snapshot.Entries[row.Id].IsCloud && !snapshot.Entries[row.Id].IsSkipped)
            await FileActivation.OpenAsync(this, snapshot.FileOf(row.Id));
    }

    private void Rows_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || Rows.SelectedItems.Count != 1 || Rows.SelectedItem is not SpaceRow row) return;
        OpenRow(row);
        e.Handled = true;
    }

    private void OpenRow(SpaceRow row)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        if (row.IsDirectory) model.Browse(row.Id);
        else if (!snapshot.Entries[row.Id].IsCloud && !snapshot.Entries[row.Id].IsSkipped) model.Open(row.Id);
    }

    public async Task RunShortcutAsync(ShortcutAction action)
    {
        if (model.IsBusy) return;
        switch (action)
        {
            case ShortcutAction.QuickLook or ShortcutAction.Compare when shownSnapshot is { } snapshot:
                var files = CurrentSelection().Where(id => !snapshot.Entries[id].IsDirectory && !snapshot.Entries[id].IsSkipped && !snapshot.Entries[id].IsCloud)
                    .Select(snapshot.FileOf).ToArray();
                if (files.Length > 0) await Preview.QuickLookDialog.ShowAsync(this, files, 0, compare: action == ShortcutAction.Compare);
                break;
            case ShortcutAction.Filter:
                if (model.View == SpaceView.LargeFiles && model.Snapshot is not null) FilterFlyout.ShowAt(FilterButton);
                else FocusScope();
                break;
            case ShortcutAction.Refresh:
                await ScanFromInputAsync();
                break;
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentSelection() is [var id]) model.Open(id);
    }
    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (inspecting is { } id) model.Reveal(id);
        else if (CurrentSelection().LastOrDefault(-1) is var current && current >= 0) model.Reveal(current);
    }
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var selection = CurrentSelection();
        if (selection.Length == 0) return;
        model.CopyPaths(selection);
        Controls.WorkspaceMotion.FlashCopied(sender as Button);
    }
    private void Stage_Click(object sender, RoutedEventArgs e) => model.AddToPending(CurrentSelection());
    private void RecycleBin_Click(object sender, RoutedEventArgs e) => model.OpenRecycleBin();

    private void Transfer_Click(object sender, RoutedEventArgs e)
    {
        if (shownSnapshot is not { } snapshot || model.IsBusy) return;
        var menu = new MenuFlyout();
        foreach (var item in TransferItems(snapshot, CurrentSelection())) menu.Items.Add(item);
        menu.ShowAt(TransferButton);
    }

    private MenuFlyoutItem[] TransferItems(SpaceSnapshot snapshot, int[] selected)
    {
        var cleanup = new MenuFlyoutItem { Text = T("加入清理清单", "Add to Cleanup"), IsEnabled = !App.Cleanup.IsBusy };
        cleanup.Click += (_, _) =>
        {
            if (model.IsBusy || !ReferenceEquals(snapshot, model.Snapshot)) return;
            App.Cleanup.AddPaths(selected.Where(id => !snapshot.Entries[id].IsSkipped).Select(snapshot.PathOf), navigate: true);
        };
        return [Destination(T("文件暂存区", "Staging"), "workspace", App.Workspace),
            Destination(T("复制与整理", "Copy & organize"), "organize", App.CopyInput),
            Destination(T("格式转换", "Convert"), "convert", App.Conversion.Input),
            Destination(T("批量改名", "Batch rename"), "naming", App.Naming.Input), cleanup];

        MenuFlyoutItem Destination(string label, string page, WorkspaceViewModel target)
        {
            var item = new MenuFlyoutItem { Text = label, IsEnabled = target.CanReceiveFiles };
            item.Click += async (_, _) =>
            {
                if (showingDialog || model.IsBusy || !ReferenceEquals(snapshot, model.Snapshot)) return;
                var files = selected.Where(id => !snapshot.Entries[id].IsSkipped).Select(snapshot.FileOf).ToArray();
                showingDialog = true;
                try
                {
                    var report = await FileCollectionDialogs.ImportAsync(target, FileCollectionBundle.FromFiles(files), this);
                    if (report is not null)
                    {
                        model.ShowMessage(target.InputFeedback);
                        NavigateRequested?.Invoke(this, page);
                    }
                }
                catch (Exception error) { model.ShowMessage(T("无法转交项目。", "Unable to send items. ") + error.Message); }
                finally { showingDialog = false; }
            };
            return item;
        }
    }

    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot || model.Pending.Count == 0 || showingDialog || XamlRoot is null) return;
        var list = ReviewList(selectable: true);
        var listCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceCardBrush"),
            BorderBrush = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = list
        };
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush") };
        var remove = new Button
        {
            Content = T("移出选中项", "Remove selected"),
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"],
            IsEnabled = false
        };
        var clear = new Button { Content = T("清空清单", "Clear list"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
        var countBadge = new TextBlock();
        var sizeBadge = new TextBlock();
        Border Badge(TextBlock label) => new()
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 8, 3),
            Background = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceAccentSoftBrush"), Child = label
        };
        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Badge(countBadge), Badge(sizeBadge) } });
        body.Children.Add(summary);
        body.Children.Add(listCard);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { remove, clear } });

        Button? primaryButton = null;
        void Refresh()
        {
            var items = model.Pending;
            var bytes = items.Sum(id => snapshot.Entries[id].CountedBytes);
            countBadge.Text = T($"待处理 {items.Count:N0} 项", $"{items.Count:N0} pending");
            sizeBadge.Text = T($"预计释放 {SpaceLabels.Size(bytes)}", $"Est. free {SpaceLabels.Size(bytes)}");
            clear.IsEnabled = items.Count > 0;
            remove.IsEnabled = false;
            summary.Text = items.Count == 0 ? T("清单已清空，磁盘文件保留。", "List cleared. Files remain on disk.") :
                T("移出和清空仅修改清单，原文件保留。", "Remove and Clear only change this list. Files stay on disk.");
            list.ItemsSource = items.Select(id => new SpaceReviewRow(id, snapshot.PathOf(id),
                Controls.WorkspaceLocalization.Translate(SpaceKinds.Label(SpaceKinds.Of(snapshot.Entries[id])))
                + T(" · 移入回收站", " · Move to Recycle Bin")
                + (snapshot.Entries[id].IsShared ? T(" · 含共享数据", " · Shared data") : ""),
                SpaceLabels.Allocated(snapshot.Entries[id]))).ToArray();
            if (primaryButton is not null) primaryButton.IsEnabled = items.Count > 0;
        }

        list.SelectionChanged += (_, _) => remove.IsEnabled = list.SelectedItems.Count > 0;
        remove.Click += (_, _) =>
        {
            model.RemoveFromPending(list.SelectedItems.OfType<SpaceReviewRow>().Select(row => row.Id).ToArray());
            Refresh();
        };
        clear.Click += (_, _) =>
        {
            model.RemoveFromPending(model.Pending);
            Refresh();
        };
        Refresh();

        showingDialog = true;
        bool confirmed;
        try
        {
            confirmed = await Controls.BentoDialog.ConfirmCustomAsync(
                this,
                title: T("核对待处理清单", "Review pending list"),
                subtitle: T("确认无误后将所列项目移入系统回收站。", "Review items below before moving them to the Recycle Bin."),
                customBody: body,
                primaryText: T("移入回收站", "Move to Recycle Bin"),
                glyph: "\uE74D",
                danger: false,
                footnote: T("移入回收站后可通过 Windows 还原。系统可用空间通常要等清空回收站后才会增加。",
                    "Items moved to the Recycle Bin can be restored in Windows. Free disk space usually increases after emptying the Recycle Bin."),
                cancelText: T("返回分析", "Back to analysis"),
                configurePrimary: btn => { primaryButton = btn; btn.IsEnabled = model.Pending.Count > 0; },
                automationId: "SpaceReviewDialog");
        }
        finally { showingDialog = false; }
        if (!confirmed || !ReferenceEquals(snapshot, model.Snapshot)) return;
        await model.RecycleAsync();
    }

    private async void Result_Click(object sender, RoutedEventArgs e)
    {
        if (model.RecycleReport is not { } report || showingDialog || XamlRoot is null) return;
        var moved = report.Items.Count(item => item.Status == SpaceRecycleStatus.Recycled);
        var failed = report.Items.Count(item => item.Status == SpaceRecycleStatus.Failed);
        var badges = new List<Controls.BentoDialogBadge>
        {
            new(T($"已移出 {moved:N0} 项", $"Moved {moved:N0}"), Controls.BentoBadgeTone.Success)
        };
        if (failed > 0)
            badges.Add(new(T($"失败 {failed:N0} 项", $"Failed {failed:N0}"), Controls.BentoBadgeTone.Danger));
        var list = ReviewList();
        list.ItemsSource = report.Items.Select((item, i) => new SpaceReviewRow(i, item.Path,
            item.Status switch
            {
                SpaceRecycleStatus.Recycled => T("已移入回收站", "Moved to Recycle Bin"),
                SpaceRecycleStatus.Cancelled => T("已取消", "Cancelled"),
                _ => T("未移入回收站 · ", "Not moved · ") + item.Message
            }, "")).ToArray();
        var listCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceCardBrush"),
            BorderBrush = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = list
        };
        var body = new StackPanel { Spacing = 8, Children = { listCard } };
        if (failed > 0)
        {
            var check = new Button
            {
                Content = T("检查失败项的文件占用", "Check locks on failed items"),
                Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"]
            };
            check.Click += (_, _) =>
            {
                var paths = report.Items.Where(item => item.Status == SpaceRecycleStatus.Failed).Select(item => item.Path).ToArray();
                var window = new Locksmith.LocksmithWindow(paths, App.FileLockService);
                check.IsEnabled = false;
                window.Closed += (_, _) => check.IsEnabled = true;
                window.Activate();
            };
            body.Children.Add(check);
        }
        string? footnote = report.FreeBefore is { } before && report.FreeAfter is { } after
            ? T($"操作前可用 {SpaceLabels.Size(before)} · 操作后可用 {SpaceLabels.Size(after)}",
                $"Free before: {SpaceLabels.Size(before)} · Free after: {SpaceLabels.Size(after)}")
            : null;
        showingDialog = true;
        try
        {
            await Controls.BentoDialog.ShowDetailsAsync(
                this,
                title: T("处理结果", "Cleanup result"),
                subtitle: ReportSummary(report),
                entries: null,
                glyph: failed > 0 ? "\uE7BA" : "\uE73E",
                customBody: body,
                badges: badges,
                footnote: footnote);
        }
        finally { showingDialog = false; }
    }

    private async void Issues_Click(object sender, RoutedEventArgs e)
    {
        if (shownSnapshot is not { } snapshot || showingDialog || XamlRoot is null) return;
        var summaryText = string.Join(" · ", snapshot.IssueCounts.Select(pair =>
            pair.Key == SpaceIssueKind.Cancelled ? SpaceLabels.IssueKind(pair.Key) : $"{SpaceLabels.IssueKind(pair.Key)} {pair.Value:N0}"));
        var list = ReviewList();
        list.ItemsSource = snapshot.Issues.Select((issue, i) => new SpaceReviewRow(i, issue.Path, issue.Message, "")).ToArray();
        var listCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceCardBrush"),
            BorderBrush = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4),
            Child = list
        };
        var notes = new List<string>();
        if (snapshot.IssueCounts.Values.Sum() > snapshot.Issues.Count)
            notes.Add(T($"显示前 {snapshot.Issues.Count:N0} 条记录。", $"Showing first {snapshot.Issues.Count:N0} entries."));
        if (snapshot.IsWholeVolume)
            notes.Add(T("未归类空间可能包含系统元数据、无法访问的位置和扫描期间的变化。",
                "Unattributed space may include system metadata, inaccessible paths, and changes during the scan."));
        showingDialog = true;
        try
        {
            await Controls.BentoDialog.ShowDetailsAsync(
                this,
                title: T("扫描详情", "Scan details"),
                subtitle: summaryText,
                entries: null,
                glyph: "\uE946",
                customBody: listCard,
                footnote: notes.Count > 0 ? string.Join(" ", notes) : null);
        }
        finally { showingDialog = false; }
    }

    private static string ReportSummary(SpaceRecycleReport report)
    {
        var moved = report.Items.Count(item => item.Status == SpaceRecycleStatus.Recycled);
        var failed = report.Items.Count(item => item.Status == SpaceRecycleStatus.Failed);
        var cancelled = report.Items.Count - moved - failed;
        var change = report.FreeAfter - report.FreeBefore;
        var delta = change switch
        {
            > 0 => "+" + SpaceLabels.Size(change.Value),
            < 0 => "−" + SpaceLabels.Size(-change.Value),
            0 => "0 B",
            _ => T("未知", "Unknown")
        };
        return T(
            $"已移出原位置 {moved:N0} 项 · 失败 {failed:N0} 项 · 取消 {cancelled:N0} 项\n系统可用空间变化 {delta}",
            $"Moved {moved:N0} · Failed {failed:N0} · Cancelled {cancelled:N0}\nFree space change: {delta}");
    }

    private ListView ReviewList(bool selectable = false) => new()
    {
        MaxHeight = 322,
        SelectionMode = selectable ? ListViewSelectionMode.Extended : ListViewSelectionMode.None,
        ItemContainerStyle = (Style)Application.Current.Resources["WorkspaceListItemStyle"],
        ItemTemplate = (DataTemplate)Resources["SpaceReviewItemTemplate"]
    };
}
