using FileAssistant.Core.Settings;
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
        evidence.Add(new { queries, offlineSilent = true, networkFailureSilent = true, laterRetainsPrompt = true,
            skippedVersion = Preferences.Current.SkippedUpdateVersion, visited = visited!.AbsoluteUri, futureReleaseShown = true });
    }

    private static async Task VerifyAndCaptureAnnouncement(ContentDialog dialog, string name)
    {
        var layout = (Grid)dialog.Content;
        var footer = layout.Children.OfType<Border>().Single(item => Grid.GetRow(item) == 2);
        Require(footer.Background is SolidColorBrush brush && brush.Color.A == 0 &&
            footer.BorderThickness == new Thickness(0, 1, 0, 0), "The update footer does not blend into the dialog.");
        await SavePng(Elements(dialog).OfType<Border>().Single(item => item.Name == "BackgroundElement"), name);
    }
}
