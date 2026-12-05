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
        Button update, Button later, CheckBox skip, Brush foreground, DownloadedRelease? preStaged = null)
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
        footer.Children.Add(status);
        footer.Children.Add(manualFallback);
        footer.Children.Add(progress);
        var downloadLabel = T("立即更新", "Update now");
        var installLabel = T("安装并重启", "Install and restart");
        var laterLabel = later.Content;
        update.Content = ready is not null ? installLabel : downloadLabel;
        DownloadedRelease? staged = ready;
        CancellationTokenSource? active = null;
        bool restarting = false;
        later.Click += (_, _) =>
        {
            if (active is not null) active.Cancel();
            else dialog.Hide();
        };
        dialog.Closing += (_, args) =>
        {
            if (restarting && !App.Stopping.IsCancellationRequested) args.Cancel = true;
            else active?.Cancel();
        };
        update.Click += async (_, _) =>
        {
            if (active is not null) return;
            using var source = CancellationTokenSource.CreateLinkedTokenSource(App.Stopping);
            active = source;
            update.IsEnabled = skip.IsEnabled = false;
            try
            {
                if (staged is null || !File.Exists(staged.Path))
                {
                    staged = null;
                    later.Content = T("取消下载", "Cancel download");
                    status.Text = T("正在连接 GitHub…", "Connecting to GitHub…");
                    progress.IsIndeterminate = true;
                    progress.Visibility = Visibility.Visible;
                    var report = new Progress<ReleaseTransferProgress>(p =>
                    {
                        if (active != source || source.IsCancellationRequested || restarting) return;
                        progress.IsIndeterminate = p.Verifying;
                        progress.Value = 100d * p.Bytes / p.Total;
                        status.Text = p.Verifying ? T("正在校验更新包…", "Verifying the update package…") :
                            $"{p.Bytes / 1048576d:N1} / {p.Total / 1048576d:N1} MiB ({progress.Value:0}%)";
                    });
                    staged = await ReleaseDownload.StageAsync(release, App.ProfileDirectory, report, source.Token);
                }
                source.Token.ThrowIfCancellationRequested();
                restarting = true;
                later.IsEnabled = false;
                status.Text = T("正在保存并重启…", "Saving and restarting…");
                if (!await ((App)Application.Current).InstallUpdateWhenIdleAsync(staged))
                    status.Text = T("更新包已就绪。请等待当前任务完成后点击「安装并重启」。",
                        "The update is ready. Wait for the current tasks to finish, then choose Install and restart.");
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                status.Text = T("已取消下载。", "Download canceled.");
            }
            catch (Exception error)
            {
                App.ReportFailure(error);
                manualFallback.Visibility = Visibility.Visible;
                status.Text = error is InvalidDataException
                    ? T("更新包未通过校验。请重新下载或手动前往发布页。", "Package verification failed. Download it again or open the release page.")
                    : T("更新未完成。请重试，或手动前往发布页更新。", "The update could not be completed. Retry or open the release page.");
            }
            finally
            {
                restarting = false;
                active = null;
                if (!App.Stopping.IsCancellationRequested)
                {
                    progress.Visibility = Visibility.Collapsed;
                    update.IsEnabled = later.IsEnabled = skip.IsEnabled = true;
                    later.Content = laterLabel;
                    update.Content = staged is null ? downloadLabel : installLabel;
                }
            }
        };
    }
}
