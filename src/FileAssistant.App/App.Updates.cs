using System.Net.NetworkInformation;
using FileAssistant.App.Features.Settings;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App;

public partial class App
{
    private async void CheckUpdateOnFirstActivation(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        Window.Activated -= CheckUpdateOnFirstActivation;
        if (Window.Content is not FrameworkElement owner) return;
        try
        {
            await RunStartupUpdateAsync(owner, SettingsOperations.AppVersion, NetworkInterface.GetIsNetworkAvailable,
                async () => (await SettingsOperations.QueryUpdateAsync(silent: true)).Release,
                async page => { await Windows.System.Launcher.LaunchUriAsync(page); });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportFailure(error); }
    }

    private async Task RunStartupUpdateAsync(FrameworkElement owner, string installed, Func<bool> online,
        Func<Task<PublishedRelease?>> query, Func<Uri, Task> visit)
    {
        if (closing || !Preferences.Current.CheckUpdatesAtStartup || !online()) return;
        // Let the first window draw before requesting release information.
        await Task.Delay(450, lifetime.Token);
        var release = await query();
        var settings = Preferences.Current;
        if (release is null || closing || lifetime.IsCancellationRequested || !settings.CheckUpdatesAtStartup ||
            !release.ShouldRemind(installed, settings.SkippedUpdateVersion) || !Window.AppWindow.IsVisible ||
            owner.XamlRoot is not { } root || VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is ContentDialog))
            return;

        var choice = await UpdateAnnouncementDialog.ShowAsync(owner, installed, release, FormatReleaseNotes(release));
        if (closing) return;
        if (choice.SkipThisVersion)
            await SavePreferenceAsync(current => current with { SkippedUpdateVersion = release.Version.ToString() });
        if (choice.VisitReleasePage)
            await visit(release.Page);
    }

    internal static string FormatReleaseNotes(PublishedRelease release)
    {
        if (release.Notes.Length > 0)
            return release.Notes;
        if (release.Version == new Version(1, 2, 0))
            return InterfaceText.Get(
                """
                ### 新增
                - Alt+Space 唤起悬浮搜索，支持常用应用收藏、最近启动、文件类型筛选和快捷操作。
                - 独立文件查重工作台支持精确重复与相似图片，可逐组核对原件、比较预览和确认回收。整盘扫描跳过系统目录及已识别的软件运行位置。
                - 资源管理器右键菜单可把文件直接传给暂存、转换、改名等操作。
                - 启动更新提示显示 GitHub 正式版发布说明，可跳过当前版本或打开 GitHub。断网时静默退出检查。

                ### 修复与优化
                - 修复「从暂存区导入」选择器打开失败，保留跨目录勾选和目标分组选择。
                - 空间分析按批加载子目录，查询在后台运行。搜索索引的深页查询减少读取与排序的范围。
                - 相似图片查重逐项跳过无法解码的文件，复扫可复用已核验的图片指纹。
                - 软件卸载完成后核对登记状态，再提供残留检查。悬浮搜索范围菜单从按钮下方打开，窗框边线与圆角统一。
                """,
                """
                ### Added
                - Alt+Space quick search with app favorites, recent launches, file type filtering, and quick actions.
                - Dedicated duplicate finder workspace for exact duplicates and similar images, with per-group review, comparison preview, and safe Recycle Bin cleanup.
                - Explorer context menu integration to send files directly to Staging, Convert, Rename, and other workflows.
                - Startup update prompt showing official GitHub release notes with version skip and silent offline handling.

                ### Fixes & Improvements
                - Fixed the "Import from Staging" picker initialization while preserving cross-folder selection and target group choice.
                - Space Analysis now loads subdirectories in batches with background queries, and deep index search pages read and sort fewer rows.
                - Similar image detection skips undecodable files individually and reuses verified fingerprints on rescans.
                - Software uninstallation verifies registry status before offering residue checks; floating search scope menu opens below its button with unified border and corners.
                """);
        return InterfaceText.Get("更新内容可在 GitHub 发布页查看。", "See the GitHub release page for the release notes.");
    }
}
