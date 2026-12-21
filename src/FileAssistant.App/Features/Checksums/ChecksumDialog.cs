using FileAssistant.App.Controls;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Checksums;
using FileAssistant.Core.Features.Search;
using FileAssistant.Infrastructure.FileSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using static FileAssistant.App.Features.Settings.InterfaceText;

namespace FileAssistant.App.Features.Checksums;

internal static class ChecksumDialog
{
    public static string Title => Get("校验哈希", "Verify checksums");

    private sealed class Row(string path, string expected)
    {
        public string Path { get; } = path;
        public string Expected { get; set; } = expected;
        public string Digest { get; set; } = "";
        public string Error { get; set; } = "";
        public override string ToString() => Path;
    }

    public static async Task ShowAsync(FrameworkElement owner, IEnumerable<SearchFile> files, nint hwnd = 0)
    {
        if (owner.XamlRoot is null) return;
        try
        {
            var rows = files.Where(f => !f.IsFolder).Select(f => new Row(f.FullPath, "")).ToArray();
            if (rows.Length == 0) return;
            if (hwnd == 0) hwnd = App.WindowHandle;
            var list = new ListView { ItemsSource = rows, SelectedIndex = 0 };
            var view = new FileToolDialog(owner, Title, list);
            IChecksumService service = new ChecksumService();
            var algorithm = new SelectionDropDown { ItemsSource = new SelectionOption[] { new(0, "SHA-256"), new(1, "MD5"), new(2, "SHA-1") } };
            var run = new Button { Style = FileToolDialog.PrimaryStyle, Content = Get("计算", "Calculate") };
            var export = new Button { Content = Get("导出清单", "Export list"), IsEnabled = false };
            ToolTipService.SetToolTip(export, Get("选择所有文件的共同上级目录", "Choose a common parent folder of all files"));
            var cancel = new Button { Content = Get("取消", "Cancel") };
            var hint = Get("拖入 .sha256 清单核验，或选择一行粘贴预期值", "Drop a .sha256 file to verify, or select a row and paste its expected hash");
            view.Header.Children.Add(FileToolDialog.Row(algorithm, run, export, cancel));
            view.Header.Children.Add(new TextBlock { Text = hint, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var expected = new TextBox { PlaceholderText = Get("预期哈希值", "Expected hash") };
            var digest = new TextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontSize = 13 };
            var copy = new Button { Content = Get("复制哈希", "Copy hash") };
            var verdict = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
            view.Footer.Children.Add(digest);
            view.Footer.Children.Add(expected);
            view.Footer.Children.Add(FileToolDialog.Row(copy, verdict));
            CancellationTokenSource? active = null;
            var closed = false;
            bool manifest = false;
            void Refresh()
            {
                if (list.SelectedIndex < 0 || list.SelectedIndex >= rows.Length)
                {
                    digest.Text = verdict.Text = "";
                    copy.IsEnabled = expected.IsEnabled = false;
                    return;
                }
                expected.IsEnabled = true;
                var row = rows[list.SelectedIndex];
                digest.Text = row.Error.Length > 0 ? row.Error : row.Digest;
                copy.IsEnabled = row.Digest.Length > 0;
                expected.IsReadOnly = manifest;
                if (expected.Text != row.Expected) expected.Text = row.Expected;
                var compare = row.Digest.Length > 0 && !string.IsNullOrWhiteSpace(row.Expected);
                var match = Checksum.Matches(row.Digest, row.Expected);
                verdict.Text = !compare ? "" : match ? Get("一致", "Match") : Get("不匹配", "Mismatch");
                verdict.Foreground = WorkspaceMaterials.ThemeBrush(owner.ActualTheme, match ? "WorkspaceSuccessBrush" : "SystemFillColorCriticalBrush");
            }
            list.SelectionChanged += (_, _) => Refresh();
            expected.TextChanged += (_, _) =>
            {
                if (list.SelectedIndex >= 0 && list.SelectedIndex < rows.Length && !manifest)
                {
                    rows[list.SelectedIndex].Expected = expected.Text;
                    Refresh();
                }
            };
            copy.Click += (_, _) =>
            {
                try
                {
                    var data = new DataPackage();
                    data.SetText(rows[list.SelectedIndex].Digest);
                    Clipboard.SetContent(data);
                    view.Status.Text = Get("已复制", "Copied");
                }
                catch (Exception ex) { view.Status.Text = ex.Message; }
            };
            cancel.Click += (_, _) => active?.Cancel();
            view.Dialog.Closing += (_, _) => { closed = true; active?.Cancel(); };
            void Busy(bool value)
            {
                run.IsEnabled = algorithm.IsEnabled = !value;
                cancel.IsEnabled = value;
                export.IsEnabled = !value && algorithm.SelectedValue == 0 && rows.All(r => r.Digest.Length > 0);
            }
            async Task CalculateAsync(string? path = null)
            {
                if (active != null || closed) return;
                using var source = new CancellationTokenSource();
                active = source;
                var token = source.Token;
                var job = App.Jobs.Start(source.Cancel, Title, false, "workspace");
                Busy(true);
                job.ReportScan(view.Status.Text = Get("正在读取…", "Reading…"));
                try
                {
                    using var slot = await App.Jobs.Slots.EnterAsync(token);
                    if (path != null)
                    {
                        var entries = await Task.Run(() => service.ReadManifestAsync(path, token), token);
                        rows = entries.Select(x => new Row(x.Path, x.Digest)).ToArray();
                        algorithm.SelectedValue = 0;
                        manifest = true;
                    }
                    var mode = (ChecksumAlgorithm)algorithm.SelectedValue;
                    foreach (var r in rows) { r.Digest = r.Error = ""; }
                    list.ItemsSource = rows;
                    list.SelectedIndex = 0;
                    Refresh();
                    var failures = new List<string>();
                    int done = 0;
                    var progress = new Progress<ChecksumProgress>(p =>
                    {
                        if (active != source || p.Index != done || closed) return;
                        var percent = (int)(100d * p.Bytes / Math.Max(1, p.Length));
                        view.Status.Text = $"{done + 1} / {rows.Length}   ·   {percent}%   ·   {rows[done].Path}";
                        job.ReportScan(view.Status.Text, done * 100 + percent, rows.Length * 100);
                    });
                    var batch = rows.Select(r => new ChecksumEntry(r.Path, manifest ? r.Expected : "")).ToArray();
                    await foreach (var result in service.VerifyAsync(batch, mode, progress, token))
                    {
                        var row = rows[done++];
                        row.Digest = result.Actual;
                        row.Error = result.Error;
                        if (!result.Passed) failures.Add(row.Path);
                        if (!closed && list.SelectedItem == row) Refresh();
                    }
                    var message = manifest
                        ? Get($"共 {done} 项，异常或不匹配 {failures.Count} 项", $"{done} items, {failures.Count} errors or mismatches")
                        : Get($"已计算 {done - failures.Count} 项，读取失败 {failures.Count} 项", $"{done - failures.Count} calculated, {failures.Count} read errors");
                    if (!closed)
                    {
                        view.Status.Text = message;
                        var selected = list.SelectedIndex;
                        list.ItemsSource = rows.Select(r => (r.Error != "" ? "⚠ " : !manifest ? "" :
                            Checksum.Matches(r.Digest, r.Expected) ? "✓ " : "✗ ") + r.Path).ToArray();
                        var firstIssue = Array.FindIndex(rows, r => r.Error != "" || manifest && !Checksum.Matches(r.Digest, r.Expected));
                        list.SelectedIndex = firstIssue >= 0 ? firstIssue : Math.Max(0, selected);
                        Refresh();
                    }
                    job.Complete(message, failures, failures.Count > 0, hasSuccess: done > failures.Count);
                }
                catch (OperationCanceledException) { job.Cancelled(view.Status.Text = Get("已取消", "Cancelled")); }
                catch (Exception ex) { job.Fail(view.Status.Text = ex is InvalidDataException ? Get("无效清单或不安全的路径", "Invalid manifest or unsafe path") : ex.Message); }
                finally { active = null; if (!closed) Busy(false); }
            }
            run.Click += async (_, _) => await CalculateAsync();
            algorithm.SelectionCommitted += async (_, _) =>
            {
                manifest = false;
                foreach (var row in rows) row.Expected = "";
                await CalculateAsync();
            };
            export.Click += async (_, _) =>
            {
                try
                {
                    var picker = new FolderPicker();
                    picker.FileTypeFilter.Add("*");
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                    if (await picker.PickSingleFolderAsync() is not { } folder || closed) return;
                    var entries = rows.Select(r => new ChecksumEntry(r.Path, r.Digest)).ToArray();
                    view.Status.Text = await Task.Run(() => service.ExportAsync(folder.Path, entries, default));
                }
                catch (InvalidDataException) { view.Status.Text = Get("请选择所有文件的共同上级目录", "Select a common parent folder for all files"); }
                catch (Exception ex) { view.Status.Text = ex.Message; }
            };
            view.Layout.AllowDrop = true;
            view.Layout.DragOver += (_, e) =>
            {
                if (active == null && e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
                e.Handled = true;
            };
            view.Layout.Drop += async (_, e) =>
            {
                e.Handled = true;
                try
                {
                    if (await e.DataView.GetStorageItemsAsync() is [var file] && file.Path.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                        await CalculateAsync(file.Path);
                    else view.Status.Text = hint;
                }
                catch (Exception ex) { view.Status.Text = ex.Message; }
            };
            Refresh();
            view.Dialog.Opened += async (_, _) => await CalculateAsync();
            await view.Dialog.ShowAsync();
        }
        catch (Exception ex) { App.ReportFailure(ex); }
    }
}
