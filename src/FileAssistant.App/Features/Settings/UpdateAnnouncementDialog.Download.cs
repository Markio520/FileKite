using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Updates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Settings;

internal static partial class UpdateAnnouncementDialog
{
    private static void AddDownloadActions(StackPanel footer, ContentDialog dialog, PublishedRelease release,
        Button update, Button later, CheckBox skip, Brush foreground, DownloadedRelease? preStaged,
        Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? stage)
    {
        string T(string simplified, string english) => InterfaceText.Get(simplified, english);
        var ready = preStaged is not null && File.Exists(preStaged.Path) ? preStaged : null;
        var status = new TextBlock
        {
            Text = ready is not null
                ? T("新版本已在后台静默下载并校验完成，点击即可安装并重启。", "Update downloaded and verified in the background. Choose Install and restart when ready.")
                : T("下载并校验后将重启纸鸢。", "FileKite will restart after downloading and verifying the update."),
            TextWrapping = TextWrapping.Wrap, Foreground = foreground
        };
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(progress, T("下载进度", "Download progress"));
        var manualFallback = new HyperlinkButton
        {
            Content = T("手动前往发布页 ↗", "Download manually ↗"), NavigateUri = release.Page,
            Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed
        };
        var cancelDownload = new Button
        {
            Content = T("取消下载", "Cancel download"),
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"],
            Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center
        };
        var transferLine = new Grid { ColumnSpacing = 8 };
        transferLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        transferLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(cancelDownload, 1);
        transferLine.Children.Add(status);
        transferLine.Children.Add(cancelDownload);
        footer.Children.Add(transferLine);
        footer.Children.Add(manualFallback);
        footer.Children.Add(progress);
        var downloadLabel = T("立即更新", "Update now");
        var installLabel = T("安装并重启", "Install and restart");
        var laterLabel = later.Content;
        update.Content = ready is not null ? installLabel : downloadLabel;
        DownloadedRelease? staged = ready;
        CancellationTokenSource? active = null;
        bool restarting = false, background = false;
        var app = (App)Application.Current;
        cancelDownload.Click += (_, _) =>
        {
            if (active is null || restarting) return;
            app.CancelTransfer(release);
            active.Cancel();
        };
        later.Click += (_, _) =>
        {
            if (active is not null && !background) { app.CancelTransfer(release); active.Cancel(); }
            else dialog.Hide();
        };
        dialog.Closing += (_, args) =>
        {
            if (restarting && !App.Stopping.IsCancellationRequested) args.Cancel = true;
            else if (active != null)
            {
                if (!background) app.CancelTransfer(release);
                active.Cancel();
            }
        };
        dialog.Opened += async (_, _) =>
        {
            if (staged == null && App.Preferences.Current.AutoDownloadUpdates) await RunAsync(automatic: true);
        };
        update.Click += async (_, _) => await RunAsync(automatic: false);

        async Task RunAsync(bool automatic)
        {
            if (active is not null) return;
            using var source = CancellationTokenSource.CreateLinkedTokenSource(App.Stopping);
            active = source;
            background = automatic;
            update.IsEnabled = false;
            skip.IsEnabled = automatic;
            try
            {
                manualFallback.Visibility = Visibility.Collapsed;
                later.Content = automatic ? T("后台继续", "Continue in background") : T("取消下载", "Cancel download");
                cancelDownload.Visibility = automatic ? Visibility.Visible : Visibility.Collapsed;
                update.Content = staged is null ? T("正在连接…", "Connecting…") : T("正在检查…", "Checking…");
                var report = new Progress<ReleaseTransferProgress>(p =>
                {
                    if (active != source || source.IsCancellationRequested || restarting) return;
                    progress.Visibility = Visibility.Visible;
                    progress.IsIndeterminate = p.Verifying || p.Total <= 0;
                    if (p.Total > 0) progress.Value = Math.Clamp(100d * p.Bytes / p.Total, 0, 100);
                    var amount = p.Total > 0 ? $"{progress.Value:0}%" : $"{p.Bytes / 1048576d:N1} MiB";
                    update.Content = p.Verifying ? T("正在校验…", "Verifying…") : T($"下载中 {amount}", $"Downloading {amount}");
                    status.Text = p.Verifying ? T("正在校验更新包…", "Verifying the update package…") :
                        p.Total > 0 ? $"{p.Bytes / 1048576d:N1} / {p.Total / 1048576d:N1} MiB" : amount;
                });
                progress.IsIndeterminate = true;
                progress.Visibility = Visibility.Visible;
                if (staged == null || !File.Exists(staged.Path))
                {
                    status.Text = T("正在连接 GitHub…", "Connecting to GitHub…");
                    staged = await app.StageUpdateAsync(release, report, source.Token, fullOnly: false, stage);
                }
                if (!automatic && !await staged.CanApplyAsync(Core.BundledLayout.AppDirectory, source.Token))
                {
                    staged = null;
                    status.Text = T("本地文件已变化，正在下载完整包…", "Local files changed. Downloading the full package…");
                    staged = await app.StageUpdateAsync(release, report, source.Token, fullOnly: true);
                }
                source.Token.ThrowIfCancellationRequested();
                if (automatic)
                {
                    status.Text = T("新版本已下载并校验，点击即可安装并重启。", "Update verified. Choose Install and restart when ready.");
                    return;
                }
                restarting = true;
                later.IsEnabled = false;
                status.Text = T("正在保存并重启…", "Saving and restarting…");
                update.Content = T("正在重启…", "Restarting…");
                if (!await app.InstallUpdateWhenIdleAsync(staged))
                {
                    var blocker = app.UpdateBlocker();
                    status.Text = T($"更新包已就绪。请等待「{blocker}」完成，再点安装并重启。",
                        $"Update ready. Wait for {blocker} to finish, then choose Install and restart.");
                }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                status.Text = T("已取消下载。", "Download canceled.");
            }
            catch (Exception error)
            {
                App.ReportFailure(error);
                manualFallback.Visibility = Visibility.Visible;
                status.Text = error switch
                {
                    InvalidDataException => T("更新包未通过校验，请重新下载。", "Verification failed. Download the package again."),
                    UnauthorizedAccessException => T("没有权限写入更新目录。", "Cannot write to the update folder."),
                    OperationCanceledException => T("连接超时，请稍后重试。", "Connection timed out. Try again later."),
                    System.Net.Http.HttpRequestException http => T("无法连接发布服务", "Release service unavailable") +
                        (http.StatusCode is { } code ? $" (HTTP {(int)code})" : ""),
                    IOException => T("无法读写更新文件，请检查磁盘空间和文件占用。", "Check free space and whether update files are in use."),
                    _ => T("更新失败，请重试或前往发布页。", "Update failed. Retry or open the release page.")
                };
            }
            finally
            {
                restarting = false;
                active = null;
                background = false;
                if (!App.Stopping.IsCancellationRequested)
                {
                    progress.Visibility = Visibility.Collapsed;
                    update.IsEnabled = later.IsEnabled = skip.IsEnabled = true;
                    cancelDownload.Visibility = Visibility.Collapsed;
                    later.Content = laterLabel;
                    update.Content = staged is null ? downloadLabel : installLabel;
                }
            }
        }
    }
}
