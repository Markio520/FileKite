using FileAssistant.App.Controls;
using FileAssistant.App.Features.Preview;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Duplicates;

public sealed partial class DuplicateView
{
    private bool confirmingRecycle;

    private ListViewBase? SelectionListFor(object source)
    {
        for (var node = source as DependencyObject; node is not null && node != this; node = VisualTreeHelper.GetParent(node))
            if (node == CopiesList || node == GroupList) return (ListViewBase)node;
        return null;
    }

    private void GroupContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (operation is not null || !HasResults || ContextRow<DuplicateGroupRow>(GroupList, e) is not { } target) return;
        InspectGroup(target);
        var rows = GroupList.SelectedItems.OfType<DuplicateGroupRow>().ToArray();
        var files = rows.Select(row => row.Review.Original).ToArray();
        var scope = rows.Select(row => row.Review).ToArray();
        var menu = MakeFileMenu(files);
        AddMenuItem(menu, T("对比副本", "Compare copies"), () => ToggleCompare(), rows.Length == 1);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(menu, rows.Length == 1
                ? T("清理本组副本…", "Clean copies in this group…")
                : T($"清理所选 {rows.Length} 组副本…", $"Clean copies in {rows.Length} selected groups…"),
            async () => await ConfirmRecycleAsync(scope));
        AddMenuItem(menu, rows.Length == 1
                ? T("回收整组（含保留项）…", "Recycle whole group (incl. keeper)…")
                : T($"回收所选 {rows.Length} 组全部文件…", $"Recycle all files in {rows.Length} selected groups…"),
            async () => await ConfirmRecycleAsync(scope, wholeGroups: true));
        ShowContextMenu(GroupList, e, menu);
    }

    private void CopyContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (operation is not null || selectedGroup is null || ContextRow<DuplicateCopyRow>(CopiesList, e) is null) return;
        var copies = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToArray();
        var menu = MakeFileMenu(copies.Select(row => row.File).ToArray());
        menu.Items.Add(new MenuFlyoutSeparator());
        bool oneCopy = copies.Length == 1 && !copies[0].IsKeeper;
        AddMenuItem(menu, T("与原件对比", "Compare with original"), () => ToggleCompare(), oneCopy);
        AddMenuItem(menu, copies.Length == 1 && copies[0].IsKeeper
            ? T("取消保留原件", "Unmark original") : T("设为保留原件", "Mark as original"),
            () => ChooseKeeper(copies[0]), copies.Length == 1);
        AddMenuItem(menu, T("将所选副本移入回收站…", "Move selected copies to Recycle Bin…"), async () => await CleanCopiesAsync(copies),
            copies.Length > 0 && copies.All(row => !row.IsKeeper));
        var group = selectedGroup.Review;
        AddMenuItem(menu, T("回收整组（含保留项）…", "Recycle whole group (incl. keeper)…"), async () => await ConfirmRecycleAsync([group], wholeGroups: true));
        ShowContextMenu(CopiesList, e, menu);
    }

    private T? ContextRow<T>(ListViewBase list, ContextRequestedEventArgs e) where T : class
    {
        bool pointer = e.TryGetPosition(list, out _);
        var source = pointer ? e.OriginalSource : FocusManager.GetFocusedElement(XamlRoot);
        for (var node = source as DependencyObject; node is not null && node != list; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not SelectorItem { Content: T row } || !list.Items.Contains(row)) continue;
            if (!list.SelectedItems.Contains(row))
            {
                list.SelectedItems.Clear();
                list.SelectedItems.Add(row);
            }
            return row;
        }
        return null;
    }

    private static void ShowContextMenu(ListViewBase anchor, ContextRequestedEventArgs e, MenuFlyout menu)
    {
        if (e.TryGetPosition(anchor, out var point))
            menu.ShowAt(anchor, new FlyoutShowOptions { Position = point });
        else if (anchor.ContainerFromItem(anchor.SelectedItem) is FrameworkElement element) menu.ShowAt(element);
        else menu.ShowAt(anchor);
        e.Handled = true;
    }

    private MenuFlyout MakeFileMenu(DuplicateFile[] files)
    {
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["ActionDropDownPresenterStyle"]
        };
        var shell = new WindowsFileInteraction();
        bool single = files.Length == 1;
        SearchFile ToFile(DuplicateFile file) => new(file.Path, false, file.Size, DateTimeOffset.FromFileTime(file.Stamp.Modified));
        AddMenuItem(menu, T("打开文件", "Open file"), () => shell.Open(ToFile(files[0])), single);
        AddMenuItem(menu, T("打开所在位置", "Open containing folder"), () => shell.Reveal(ToFile(files[0])), single);
        AddMenuItem(menu, T("快速预览", "Quick Look"), async () => await QuickLookDialog.ShowAsync(this, files.Select(ToFile).ToArray()));
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(menu, T("复制完整路径", "Copy full path"), () =>
        {
            shell.CopyText(string.Join(Environment.NewLine, files.Select(f => f.Path)));
            StatusText.Text = T("已复制路径 ✓", "Path copied ✓");
            WorkspaceMotion.PlayPopBounce(StatusText, 1.04f);
        });
        AddMenuItem(menu, T("复制文件名", "Copy file name"), () =>
        {
            shell.CopyText(string.Join(Environment.NewLine, files.Select(f => Path.GetFileName(f.Path))));
            StatusText.Text = T("已复制文件名 ✓", "File name copied ✓");
            WorkspaceMotion.PlayPopBounce(StatusText, 1.04f);
        });
        AddMenuItem(menu, T("加入暂存区", "Add to Staging"), async () =>
        {
            var result = await App.Workspace.QueueImportPathsAsync(files.Select(f => f.Path).ToArray(), App.InputStopping);
            StatusText.Text = result.Summary;
        });
        return menu;
    }

    private void AddMenuItem(MenuFlyout menu, string title, Action action, bool enabled = true) =>
        AddMenuItem(menu, title, () => { action(); return Task.CompletedTask; }, enabled);

    private void AddMenuItem(MenuFlyout menu, string title, Func<Task> action, bool enabled = true)
    {
        var item = new MenuFlyoutItem
        {
            Text = title, IsEnabled = enabled,
            RequestedTheme = ActualTheme,
            Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"]
        };
        item.Click += async (_, _) =>
        {
            if (operation is not null || confirmingRecycle) return;
            try { await action(); }
            catch (OperationCanceledException) when (App.Stopping.IsCancellationRequested) { }
            catch (Exception error) { StatusText.Text = error.Message; }
        };
        menu.Items.Add(item);
    }

    private async Task CleanCurrentSelectionAsync()
    {
        if (filterTimer.IsRunning)
        {
            filterTimer.Stop();
            ApplyFiltersAndShowPage(0);
            StatusText.Text = T("筛选结果已更新，请核对后再清理。", "Filter updated. Review the results before cleaning.");
            return;
        }
        var copies = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToArray();
        if (copies.Length > 0)
        {
            await CleanCopiesAsync(copies);
            return;
        }
        var chosen = GroupList.SelectedItems.OfType<DuplicateGroupRow>().Select(row => row.Review).ToArray();
        await ConfirmRecycleAsync(chosen.Length > 0 ? chosen : filtered, showReceipt: chosen.Length == 0);
    }

    private Task CleanCopiesAsync(DuplicateCopyRow[] copies)
    {
        if (selectedGroup is not { } group || copies.Length == 0 || copies.Any(copy => copy.Owner != group))
            return Task.CompletedTask;
        if (copies.Length == group.CopyCount) return ConfirmRecycleAsync([group.Review], wholeGroups: true);
        if (DuplicateScope.BlocksSelection(copies.Length, group.CopyCount, copies.Any(copy => copy.IsKeeper))) return Task.CompletedTask;
        return ConfirmRecycleAsync([group.Review], copies.Select(copy => copy.File).ToArray());
    }

    private async Task ConfirmRecycleAsync(CleanupGroup[] scope, DuplicateFile[]? targets = null,
        bool showReceipt = false, bool wholeGroups = false)
    {
        if (confirmingRecycle || confirmingScope || editingRule || operation is not null || scope.Length == 0 || XamlRoot is null) return;
        var allFiles = scope.Where(group => wholeGroups || targets is null && !group.KeepsOriginal)
            .Select(group => group.Group).ToHashSet();
        var plan = targets ?? scope.SelectMany(group => group.Group.Files.Where(file => allFiles.Contains(group.Group) || file != group.Original)).ToArray();
        if (plan.Length == 0) return;
        if (targets is not null && scope.Any(g => g.KeepsOriginal && targets.Contains(g.Original))) return;

        string size = FileDisplay.Size(plan.Sum(file => Math.Max(0, file.Allocated)));
        int keptGroups = scope.Count(group => group.KeepsOriginal && !allFiles.Contains(group.Group));
        int remaining = scope.Sum(group => group.Group.Files.Count) - plan.Length;
        string explanation = allFiles.Count > 0
            ? T($"其中 {allFiles.Count:N0} 组将回收全部文件（剩余 0 份）{(wholeGroups && scope.Any(g => g.KeepsOriginal) ? "，含标为保留原件的文件" : "")}；移入 Windows 回收站后可还原。",
                $"{allFiles.Count:N0} group(s) will have all files recycled (0 remaining). Items can be restored from the Windows Recycle Bin.")
            : T($"仅将下列副本移入系统回收站，保留 {remaining:N0} 份。回收前会重新核对文件身份。",
                $"Only the listed copies will move to the Recycle Bin. {remaining:N0} will remain. File identities will be checked again.");

        var badges = new List<BentoDialogBadge>
        {
            new(T($"预计释放 {size}", $"Est. free {size}"), BentoBadgeTone.Success)
        };
        if (keptGroups > 0)
            badges.Add(new(T($"保留原件 {keptGroups:N0} 份", $"Keep {keptGroups:N0} original(s)")));
        if (allFiles.Count > 0)
            badges.Add(new(T($"整组回收 {allFiles.Count:N0} 组", $"{allFiles.Count:N0} full group(s)"), BentoBadgeTone.Caution));

        var previewPaths = plan.Take(40).Select(f => f.Path).ToList();
        if (plan.Length > 40)
            previewPaths.Add(T($"… 另有 {plan.Length - 40:N0} 份文件", $"… and {plan.Length - 40:N0} more files"));

        var snapshot = review;
        int revision = navigation;
        confirmingRecycle = true;
        bool confirmed;
        try
        {
            confirmed = await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
            {
                Title = allFiles.Count > 0
                    ? T("回收整组", "Recycle whole group") + T($" · {plan.Length:N0} 份文件", $" · {plan.Length:N0} file(s)")
                    : T("移入回收站", "Move to Recycle Bin") + T($" · {plan.Length:N0} 个重复副本", $" · {plan.Length:N0} duplicate(s)"),
                Subtitle = explanation,
                Glyph = "\uE74D",
                Danger = allFiles.Count > 0,
                Badges = badges,
                Items = previewPaths,
                PrimaryText = allFiles.Count == scope.Length
                    ? T("回收全部文件", "Recycle all files")
                    : T("确认移入回收站", "Move to Recycle Bin"),
                AutomationId = "DuplicateRecycleConfirm"
            });
        }
        finally { confirmingRecycle = false; }
        if (confirmed && active && !App.Stopping.IsCancellationRequested &&
            operation is null && revision == navigation && ReferenceEquals(snapshot, review))
            Recycle(scope, plan, showReceipt, allFiles);
    }
}
