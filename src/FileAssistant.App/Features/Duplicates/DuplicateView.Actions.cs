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
        AddMenuItem(menu, "对比副本", () => ToggleCompare(), rows.Length == 1);
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(menu, rows.Length == 1 ? "清理本组副本…" : $"清理所选 {rows.Length} 组副本…",
            async () => await ConfirmRecycleAsync(scope));
        AddMenuItem(menu, rows.Length == 1 ? "回收整组（含保留项）…" : $"回收所选 {rows.Length} 组全部文件…",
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
        AddMenuItem(menu, "与原件对比", () => ToggleCompare(), oneCopy);
        AddMenuItem(menu, "设为保留原件", () => ChooseKeeper(copies[0]), oneCopy);
        AddMenuItem(menu, "将所选副本移入回收站…", async () => await CleanCopiesAsync(copies),
            copies.Length > 0 && copies.All(row => !row.IsKeeper));
        var group = selectedGroup.Review;
        AddMenuItem(menu, "回收整组（含保留项）…", async () => await ConfirmRecycleAsync([group], wholeGroups: true));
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
        AddMenuItem(menu, "打开文件", () => shell.Open(ToFile(files[0])), single);
        AddMenuItem(menu, "打开所在位置", () => shell.Reveal(ToFile(files[0])), single);
        AddMenuItem(menu, "快速预览", async () => await QuickLookDialog.ShowAsync(this, files.Select(ToFile).ToArray()));
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(menu, "复制完整路径", () => shell.CopyText(string.Join(Environment.NewLine, files.Select(f => f.Path))));
        AddMenuItem(menu, "复制文件名", () => shell.CopyText(string.Join(Environment.NewLine, files.Select(f => Path.GetFileName(f.Path)))));
        AddMenuItem(menu, "加入暂存区", async () =>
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
        if (copies.Any(copy => copy.IsKeeper)) return Task.CompletedTask;
        return ConfirmRecycleAsync([group.Review], copies.Select(copy => copy.File).ToArray());
    }

    private async Task ConfirmRecycleAsync(CleanupGroup[] scope, DuplicateFile[]? targets = null,
        bool showReceipt = false, bool wholeGroups = false)
    {
        if (confirmingRecycle || editingRule || operation is not null || scope.Length == 0 || XamlRoot is null) return;
        var allFiles = scope.Where(group => wholeGroups || targets is null && !group.KeepsOriginal)
            .Select(group => group.Group).ToHashSet();
        var plan = targets ?? scope.SelectMany(group => group.Group.Files.Where(file => allFiles.Contains(group.Group) || file != group.Original)).ToArray();
        if (plan.Length == 0) return;

        string size = FileDisplay.Size(plan.Sum(file => Math.Max(0, file.Allocated)));
        string explanation = $"将 {plan.Length:N0} 份文件（{size}）移入回收站。";
        if (allFiles.Count > 0)
            explanation += $"其中 {allFiles.Count:N0} 组将回收全部文件，剩余 0 份。";
        if (wholeGroups && scope.Any(group => group.KeepsOriginal))
            explanation += "这包括标为保留原件的文件。";
        if (allFiles.Count < scope.Length) explanation += "其余各组至少留一份。";
        explanation += "可从 Windows 回收站还原。";
        var snapshot = review;
        int revision = navigation;
        confirmingRecycle = true;
        var confirm = DialogDismiss.Attach(new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = allFiles.Count > 0 ? "回收整组" : "移入回收站",
            Content = new TextBlock
            {
                Text = explanation,
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = allFiles.Count == scope.Length ? "回收全部文件" : "移入回收站",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        });
        confirm.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceDialogBrush");
        confirm.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        ContentDialogResult answer;
        try { answer = await confirm.ShowAsync(); }
        finally { confirmingRecycle = false; }
        if (answer == ContentDialogResult.Primary && active && !App.Stopping.IsCancellationRequested &&
            operation is null && revision == navigation && ReferenceEquals(snapshot, review))
            Recycle(scope, plan, showReceipt, allFiles);
    }
}
