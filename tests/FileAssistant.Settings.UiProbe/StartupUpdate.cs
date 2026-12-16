using FileAssistant.Core.Settings;
using FileAssistant.App.Features.Settings;
using FileAssistant.Infrastructure.Updates;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckStartupUpdate(FrameworkElement root)
    {
        var run = typeof(MainApp).GetMethod("RunStartupUpdateAsync", InstancePrivate)!;
        var url = new Uri("https://github.com/Markio520/FileKite/releases/tag/v1.2.0");
        var release = new PublishedRelease(new Version(1, 2, 0), url, "");
        int queries = 0;
        Uri? visited = null;
        await Preferences.UpdateAsync(s => s with { CheckUpdatesAtStartup = true, Mode = AppearanceMode.Light, Palette = "sand" });

        Task Check(bool online, PublishedRelease? response) => (Task)run.Invoke(this,
            [root, "1.1.0", (Func<bool>)(() => online),
            (Func<Task<PublishedRelease?>>)(() => { queries++; return Task.FromResult(response); }),
            (Func<Uri, Task>)(page => { visited = page; return Task.CompletedTask; })])!;
        ContentDialog? Popup() => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault(d => AutomationProperties.GetAutomationId(d) == "StartupUpdateDialog");

        await Check(false, release);
        Require(queries == 0 && Popup() is null, "Offline startup should not check or display a release.");
        await Check(true, null);
        Require(queries == 1 && Popup() is null, "Failed requests should be silent.");

        var later = Check(true, release);
        await Until(() => Popup() is not null, "The stable 1.2 update prompt did not open.");
        var light = Popup()!;
        var highlights = Elements(light).OfType<TextBlock>().Select(label => label.Text).ToArray();
        Require(highlights.Any(text => text.Contains("悬浮搜索")) && highlights.Any(text => text.Contains("文件查重")),
            "The fallback should list actual version 1.2 highlights.");
        await VerifyAndCaptureAnnouncement(light, "update-light");
        InvokeButton(Elements(light).OfType<Button>().Single(b => Equals(b.Content, "稍后")));
        await later;
        Require(Preferences.Current.SkippedUpdateVersion.Length == 0 && visited is null, "Later should leave reminders enabled.");

        await Preferences.UpdateAsync(s => s with { Mode = AppearanceMode.Dark, Palette = "charcoal" });
        var upgrade = Check(true, release with { Notes = "## 已发布的更新\n- 暂存区导入修复\n- 大目录加载提速" });
        await Until(() => Popup() is not null, "The prompt did not show again after Later.");
        var dark = Popup()!;
        await Until(() => Elements(dark).OfType<TextBlock>().Any(label => label.Text.Contains("已发布的更新")),
            "Published release notes did not appear.");
        Elements(dark).OfType<CheckBox>().Single(c => Equals(c.Content, "下次不再提示此版本")).IsChecked = true;
        await VerifyAndCaptureAnnouncement(dark, "update-dark");
        InvokeButton(Elements(dark).OfType<Button>().Single(b => Equals(b.Content, "前往更新 ↗")));
        await upgrade;
        Require(Preferences.Current.SkippedUpdateVersion == "1.2.0" && visited == url, "Update and skip version actions did not complete.");
        await Check(true, release);
        Require(Popup() is null, "The same version should stay dismissed.");
        var newer = Check(true, release with { Version = new(1, 2, 1), Notes = "下一版说明" });
        await Until(() => Popup() is not null, "Dismissal of 1.2.0 should not hide 1.2.1.");
        Popup()!.Hide();
        await newer;
        const string name = "FileKite-v8.0.0-win-x64.zip";
        var asset = new { name, size = 1024, browser_download_url = $"https://github.com/Markio520/FileKite/releases/download/v8.0.0/{name}" };
        var future = PublishedRelease.Parse(JsonSerializer.SerializeToElement(new { tag_name = "v8.0.0", assets = new[] { asset } }),
            new Uri("https://github.com/Markio520/FileKite/releases"))!;
        foreach (var language in new[] { InterfaceLanguage.SimplifiedChinese, InterfaceLanguage.TraditionalChinese, InterfaceLanguage.English })
        {
            await Preferences.UpdateAsync(s => s with { Language = language, AllowInAppUpdates = true, AutoDownloadUpdates = false });
            var prompt = Check(true, future);
            await Until(() => Popup() is not null, "The in-app update prompt did not appear.");
            var installable = Popup()!;
            await Until(() => Elements(installable).OfType<Button>().Any(b => Equals(b.Content, InterfaceText.Get("立即更新", "Update now"))),
                "Missing localized install button for a compatible release.");
            Require(Elements(installable).OfType<StackPanel>().SelectMany(panel => panel.Children)
                .OfType<HyperlinkButton>().Any(b => b.NavigateUri == future.Page),
                "A compatible release must retain its manual link.");
            installable.Hide();
            await prompt;
        }
        var runCore = typeof(MainApp).GetMethod("RunStartupUpdateCoreAsync", InstancePrivate)!;
        var stagedFile = Path.Combine(Path.GetTempPath(), "FileKite-silent-probe-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllText(stagedFile, "staged");
        try
        {
            await Preferences.UpdateAsync(s => s with { Language = InterfaceLanguage.SimplifiedChinese, AllowInAppUpdates = true, AutoDownloadUpdates = true });
            int downloads = 0;
            var staged = new TaskCompletionSource<DownloadedRelease>(TaskCreationOptions.RunContinuationsAsynchronously);
            var silentPrompt = (Task)runCore.Invoke(this,
                [root, "1.1.0", (Func<bool>)(() => true),
                (Func<Task<PublishedRelease?>>)(() => Task.FromResult<PublishedRelease?>(future)),
                (Func<Uri, Task>)(page => { visited = page; return Task.CompletedTask; }),
                (Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>)((_, _) =>
                {
                    downloads++;
                    return staged.Task;
                })])!;
            await Until(() => Popup() is not null, "Silent pre-download did not open the ready-to-install prompt.");
            var readyDialog = Popup()!;
            await Until(() => downloads == 1 && Elements(readyDialog).OfType<ProgressBar>().Any(p => p.Visibility == Visibility.Visible),
                "The announcement and progress must be visible before the download completes.");
            Require(Elements(readyDialog).OfType<Button>().Any(b => Equals(b.Content, "取消下载") && b.Visibility == Visibility.Visible),
                "Automatic downloads must have an explicit cancel button.");
            InvokeButton(Elements(readyDialog).OfType<Button>().Single(b => Equals(b.Content, "后台继续")));
            await silentPrompt;
            var reopened = Check(true, future);
            await Until(() => Popup() is not null, "Failed to reopen announcement during pre-download.");
            readyDialog = Popup()!;
            staged.SetResult(new DownloadedRelease(stagedFile, new string('a', 64)));
            await Until(() => Elements(readyDialog).OfType<Button>().Any(b => Equals(b.Content, "安装并重启")),
                "Pre-staged silent update dialog did not display the one-click install button.");
            Require(downloads == 1, "Reopening the announcement started a second transfer.");
            readyDialog.Hide();
            await reopened;
        }
        finally { File.Delete(stagedFile); }
        await Preferences.UpdateAsync(s => s with { Language = InterfaceLanguage.English, AllowInAppUpdates = false });
        var manual = Check(true, future);
        await Until(() => Popup() is not null, "Missing manual fallback.");
        var manualDialog = Popup()!;
        await Until(() => Elements(manualDialog).OfType<Button>().Any(b => Equals(b.Content, "Update Now ↗")),
            "Disabling in-app updates should retain the release-page action.");
        manualDialog.Hide();
        await manual;
        // A confirmed update must wait for a file writer even when the regular busy-exit prompt is disabled.
        await Preferences.UpdateAsync(s => s with { ConfirmBusyExit = false });
        Copy.IsRunning = true;
        try
        {
            var install = typeof(MainApp).GetMethod("InstallUpdateWhenIdleAsync", InstancePrivate)!;
            var blocked = (Task<bool>)install.Invoke(this, [new DownloadedRelease("", "")])!;
            Require(!await blocked && Copy.IsRunning, "An update interrupted a running copy task.");
        }
        finally { Copy.IsRunning = false; }
        var due = typeof(MainApp).GetMethod("TryBeginScheduledCheck", InstancePrivate)!;
        var now = DateTimeOffset.UtcNow;
        bool Due(TimeSpan delay) => (bool)due.Invoke(this, [now + delay])!;
        Require(Due(TimeSpan.Zero) && !Due(TimeSpan.FromMinutes(1)) && Due(TimeSpan.FromHours(12)),
            "Activation and timer callbacks must share a twelve-hour throttle.");
        typeof(MainApp).GetMethod("StartUpdateChecks", InstancePrivate)!.Invoke(this, null);
        Window.AppWindow.Hide();
        await Check(true, future);
        Require(Popup() is null, "A hidden tray window opened a release announcement.");
        typeof(MainApp).GetMethod("RestoreMain", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(null, null);
        await Until(() => Popup() != null, "A release detected in the tray did not appear on activation.");
        Popup()!.Hide();
        evidence.Add(new { queries, offlineSilent = true, networkFailureSilent = true, laterRetainsPrompt = true,
            skippedVersion = Preferences.Current.SkippedUpdateVersion, visited = visited!.AbsoluteUri, futureReleaseShown = true,
            localizedInstallActions = 3, manualFallback = true, busyUpdateBlocked = true,
            sharedDownload = true, announcementBeforeCompletion = true, trayActivation = true, checkIntervalHours = 12 });
    }

    private static async Task VerifyAndCaptureAnnouncement(ContentDialog dialog, string name)
    {
        var layout = (Grid)dialog.Content;
        var footer = layout.Children.OfType<Border>().Single(item => Grid.GetRow(item) == layout.RowDefinitions.Count - 1);
        Require(footer.Background is SolidColorBrush brush && brush.Color.A == 0 &&
            footer.BorderThickness == new Thickness(0, 1, 0, 0), "The update footer does not blend into the dialog.");
        await SavePng(Elements(dialog).OfType<Border>().Single(item => item.Name == "BackgroundElement"), name);
    }
}
