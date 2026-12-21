using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Cleanup;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.Cleanup;

public sealed partial class CleanupView
{
    private sealed record ReviewRow(EmptyItem Item, string Group)
    {
        public override string ToString() => Group + "   ·   " + Path.GetFileName(Item.Path) + "\n" + Item.Path + (Item.Target == null ? "" : "   →   " + Item.Target);
    }

    private async void EmptyItems_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Model.IsBusy || (await FileInputSources.PickFolderAsync()).FirstOrDefault() is not { } root) return;
            await ReviewEmptyItemsAsync(root);
        }
        catch (Exception error) { WorkspaceToast.Show(XamlRoot, ActualTheme, T("扫描失败", "Scan failed"), error.Message, InfoBarSeverity.Error); }
    }

    private async Task ReviewEmptyItemsAsync(string root)
    {
        IEmptyItemService service = new EmptyItemService();
        var list = new ListView { SelectionMode = ListViewSelectionMode.Multiple };
        var view = new FileToolDialog(this, T("空项清理", "Empty items & broken shortcuts"), list);
        var scope = new TextBlock { Text = root, TextWrapping = TextWrapping.Wrap, MaxLines = 2, IsTextSelectionEnabled = true };
        view.Header.Children.Add(scope);
        var groups = new[] { T("空文件夹", "Empty folders"), T("0 字节文件", "Zero-byte files"), T("失效快捷方式", "Broken shortcuts") };
        var filter = new SelectionDropDown();
        var all = new Button { Content = T("全选本组", "Select visible") };
        var none = new Button { Content = T("取消本组", "Clear visible") };
        var options = FileToolDialog.Row(filter, all, none);
        options.Visibility = Visibility.Collapsed;
        view.Header.Children.Add(options);
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var action = new Button { Style = FileToolDialog.PrimaryStyle, Content = T("核对所选", "Review selected"), IsEnabled = false };
        var back = new Button { Content = T("返回", "Back"), Visibility = Visibility.Collapsed };
        var cancel = new Button { Content = T("取消", "Cancel") };
        view.Footer.Children.Add(summary);
        view.Footer.Children.Add(FileToolDialog.Row(action, back, cancel));
        var selected = new HashSet<EmptyItem>();
        bool changing = false, confirming = false, recycling = false;
        EmptyScan? scan = null;
        CancellationTokenSource? running = null;
        view.Dialog.Closing += (_, args) =>
        {
            if (recycling) args.Cancel = true;
            else running?.Cancel();
        };
        cancel.Click += (_, _) => running?.Cancel();
        void Update()
        {
            var count = selected.Count;
            var hidden = count - list.SelectedItems.Count;
            action.IsEnabled = count > 0;
            summary.Text = confirming
                ? T($"以下 {count} 项将移入回收站，非空或已变化的项目将跳过。", $"Move these {count} items to the Recycle Bin. Changed or non-empty items will be skipped.")
                : T($"已选 {count} 项，筛选隐藏 {hidden} 项。仅回收已勾选的项目。", $"{count} selected, {hidden} hidden by filter. Only checked items will be recycled.");
        }
        void RenderRows()
        {
            if (scan == null) return;
            changing = true;
            options.Visibility = confirming ? Visibility.Collapsed : Visibility.Visible;
            back.Visibility = confirming ? Visibility.Visible : Visibility.Collapsed;
            action.Style = confirming ? (Style)Application.Current.Resources["WorkspaceDangerActionStyle"] : FileToolDialog.PrimaryStyle;
            action.Content = confirming ? T("确认移入回收站", "Confirm recycle") : T("核对所选", "Review selected");
            list.SelectionMode = confirming ? ListViewSelectionMode.None : ListViewSelectionMode.Multiple;
            var visible = scan.Items.Where(x => confirming ? selected.Contains(x) : filter.SelectedValue == 0 || (int)x.Kind + 1 == filter.SelectedValue)
                .OrderBy(x => x.Kind).Select(x => new ReviewRow(x, groups[(int)x.Kind])).ToArray();
            list.ItemsSource = visible;
            if (!confirming)
                foreach (var row in visible.Where(r => selected.Contains(r.Item))) list.SelectedItems.Add(row);
            changing = false;
            Update();
        }
        list.SelectionChanged += (_, change) =>
        {
            if (changing || confirming) return;
            foreach (ReviewRow row in change.AddedItems) selected.Add(row.Item);
            foreach (ReviewRow row in change.RemovedItems) selected.Remove(row.Item);
            Update();
        };
        filter.SelectionCommitted += (_, _) => RenderRows();
        all.Click += (_, _) => list.SelectAll();
        none.Click += (_, _) => list.SelectedItems.Clear();
        back.Click += (_, _) => { confirming = false; RenderRows(); };
        action.Click += async (_, _) =>
        {
            if (scan == null || running != null || selected.Count == 0) return;
            if (!confirming) { confirming = true; RenderRows(); return; }
            recycling = true;
            back.Visibility = action.Visibility = Visibility.Collapsed;
            cancel.Visibility = Visibility.Visible;
            using var source = new CancellationTokenSource();
            running = source;
            var job = App.Jobs.Start(source.Cancel, T("空项回收", "Recycle empty items"), false, "cleanup");
            job.RequiresShutdownWait = true;
            job.ReportScan(summary.Text = T("正在复核并移入回收站", "Rechecking and recycling"));
            try
            {
                using var slot = await App.Jobs.Slots.EnterAsync(source.Token);
                var receipt = await service.RecycleAsync(scan, selected, App.WindowHandle, source.Token);
                var ok = receipt.Recycled.Count;
                var other = selected.Count - ok;
                var message = T($"回收回执 · 成功 {ok} 项，未回收 {other} 项", $"Receipt · {ok} recycled, {other} not recycled");
                if (receipt.Cancelled) message += T(" · 已取消", " · Cancelled");
                var removed = receipt.Recycled.ToHashSet(StringComparer.Ordinal);
                var skipped = receipt.Skipped.ToDictionary(item => item.Path, item => item.Reason == item.Path
                    ? T("已变化或仍有内容", "Changed or still contains items")
                    : WorkspaceLocalization.Translate(item.Reason), StringComparer.Ordinal);
                var lines = selected.Select(x => removed.Contains(x.Path) ? "✓ " + x.Path :
                    "— " + x.Path + "\n" + skipped.GetValueOrDefault(x.Path, T("未处理", "Not processed"))).ToArray();
                list.ItemsSource = lines;
                summary.Text = message;
                view.Status.Text = ok > 0 ? T("可在 Windows 回收站核对和还原文件。", "Review and restore items in the Windows Recycle Bin.") : "";
                job.Complete(message, lines, other > 0, cancelled: receipt.Cancelled, hasSuccess: ok > 0);
                try { Model.EmptyItemsRecycled(receipt.Recycled); }
                catch (Exception error) { App.ReportFailure(error); }
            }
            catch (OperationCanceledException) { job.Cancelled(summary.Text = T("已取消", "Cancelled")); }
            catch (Exception error) { job.Fail(summary.Text = error.Message); }
            finally { recycling = false; running = null; cancel.Visibility = Visibility.Collapsed; }
        };
        view.Dialog.Opened += async (_, _) =>
        {
            using var source = new CancellationTokenSource();
            running = source;
            var job = App.Jobs.Start(source.Cancel, T("扫描空项", "Scan empty items"), false, "cleanup");
            job.ReportScan(view.Status.Text = T("正在扫描", "Scanning"));
            try
            {
                using var slot = await App.Jobs.Slots.EnterAsync(source.Token);
                var progress = new Progress<int>(n =>
                {
                    if (running == source) job.ReportScan(view.Status.Text = T($"已检查 {n} 项", $"{n} checked"));
                });
                scan = await service.ScanAsync(root, progress, source.Token);
                source.Token.ThrowIfCancellationRequested();
                var counts = groups.Select((name, i) => $"{name} {scan.Items.Count(x => (int)x.Kind == i)}").ToArray();
                filter.ItemsSource = new SelectionOption[] { new(0, T("全部", "All") + $" {scan.Items.Count}"),
                    new(1, counts[0]), new(2, counts[1]), new(3, counts[2]) };
                view.Status.Text = string.Join("  ·  ", counts) + T($"  ·  跳过 {scan.Skipped} 项", $"  ·  {scan.Skipped} skipped");
                RenderRows();
                job.Complete(view.Status.Text, [root], false);
            }
            catch (OperationCanceledException) { job.Cancelled(view.Status.Text = T("已取消", "Cancelled")); }
            catch (Exception error) { job.Fail(view.Status.Text = T("无法扫描此位置", "Cannot scan this location") + " · " + error.Message); }
            finally { running = null; cancel.Visibility = Visibility.Collapsed; }
        };
        await view.Dialog.ShowAsync();
    }
}
