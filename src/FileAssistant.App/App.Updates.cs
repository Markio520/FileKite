using System.Net.NetworkInformation;
using FileAssistant.App.Features.Settings;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Updates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App;

public partial class App
{
    private readonly object updateStageSync = new();
    private (Version Version, Task<DownloadedRelease?> Task)? activeUpdateStage;
    private (Version Version, DownloadedRelease Package)? stagedUpdate;
    private (PublishedRelease Release, DownloadedRelease Package, Func<Uri, Task> Visit)? pendingSilentUpdate;
    private bool pendingSilentHooked;

    internal DownloadedRelease? TryGetStagedUpdate(PublishedRelease release)
    {
        lock (updateStageSync)
        {
            if (stagedUpdate is { } ready && ready.Version == release.Version && File.Exists(ready.Package.Path))
                return ready.Package;
            return null;
        }
    }

    internal Task<DownloadedRelease?> StageReleaseInBackgroundAsync(PublishedRelease release,
        Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? stage = null)
    {
        if (TryGetStagedUpdate(release) is { } existing)
            return Task.FromResult<DownloadedRelease?>(existing);
        lock (updateStageSync)
        {
            if (activeUpdateStage is { } running && running.Version == release.Version && !running.Task.IsCompleted)
                return running.Task;
            var task = RunBackgroundStageAsync(release, stage);
            activeUpdateStage = (release.Version, task);
            return task;
        }
    }

    private async Task<DownloadedRelease?> RunBackgroundStageAsync(PublishedRelease release,
        Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? stage)
    {
        try
        {
            var downloaded = stage is not null
                ? await stage(release, lifetime.Token).ConfigureAwait(false)
                : await ReleaseDownload.StageAsync(release, ProfileDirectory, null, lifetime.Token).ConfigureAwait(false);
            lock (updateStageSync) stagedUpdate = (release.Version, downloaded);
            return downloaded;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error)
        {
            LogWarning("SilentUpdate", error);
            return null;
        }
        finally
        {
            lock (updateStageSync)
            {
                if (activeUpdateStage is { } current && current.Version == release.Version)
                    activeUpdateStage = null;
            }
        }
    }

    internal async Task<bool> InstallUpdateWhenIdleAsync(DownloadedRelease package)
    {
        if (closing || decidingClose || HasActiveWork || indexRuntime?.IsUpdating == true) return false;
        var language = InterfaceText.ResolvedLanguage(Preferences.Current.Language) switch
        {
            InterfaceLanguage.SimplifiedChinese => "zh-CN",
            InterfaceLanguage.TraditionalChinese => "zh-TW",
            _ => "en"
        };
        // Explorer file arguments are one-shot activations and have already been handled.
        await ExitGracefullyAsync(forceQuit: true, launchUpdater: () => UpdaterLauncher.Start(Core.BundledLayout.AppDirectory,
            package.Path, package.Sha256, ProfileDirectory, language, BackgroundLaunch ? ["--background"] : []));
        if (!closed) throw new IOException(InterfaceText.Get("未能保存当前状态或启动更新器。", "Could not save the session or start the updater."));
        return true;
    }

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

    private async void ShowPendingSilentUpdateOnActivation(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        var pending = pendingSilentUpdate;
        if (pending is null || Window.Content is not FrameworkElement owner || !CanShowUpdateDialog(owner)) return;
        pendingSilentUpdate = null;
        if (pendingSilentHooked)
        {
            Window.Activated -= ShowPendingSilentUpdateOnActivation;
            pendingSilentHooked = false;
        }
        try
        {
            var settings = Preferences.Current;
            if (closing || lifetime.IsCancellationRequested || !settings.CheckUpdatesAtStartup ||
                !pending.Value.Release.ShouldRemind(SettingsOperations.AppVersion, settings.SkippedUpdateVersion))
                return;
            await PresentUpdateDialogAsync(owner, SettingsOperations.AppVersion, pending.Value.Release, pending.Value.Visit, pending.Value.Package);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportFailure(error); }
    }

    private Task RunStartupUpdateAsync(FrameworkElement owner, string installed, Func<bool> online,
        Func<Task<PublishedRelease?>> query, Func<Uri, Task> visit) =>
        RunStartupUpdateCoreAsync(owner, installed, online, query, visit, stage: null);

    private async Task RunStartupUpdateCoreAsync(FrameworkElement owner, string installed, Func<bool> online,
        Func<Task<PublishedRelease?>> query, Func<Uri, Task> visit,
        Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? stage)
    {
        if (closing || !Preferences.Current.CheckUpdatesAtStartup || !online()) return;
        // Let the first window draw before requesting release information.
        await Task.Delay(450, lifetime.Token);
        var release = await query();
        var settings = Preferences.Current;
        if (release is null || closing || lifetime.IsCancellationRequested || !settings.CheckUpdatesAtStartup ||
            !release.ShouldRemind(installed, settings.SkippedUpdateVersion))
            return;

        DownloadedRelease? preStaged = TryGetStagedUpdate(release);
        bool canAutoDownload = release.Package is not null && settings.AllowInAppUpdates && settings.AutoDownloadUpdates &&
            UpdaterLauncher.IsSupported(Core.BundledLayout.AppDirectory);
        if (canAutoDownload && preStaged is null)
        {
            preStaged = await StageReleaseInBackgroundAsync(release, stage);
            settings = Preferences.Current;
            if (closing || lifetime.IsCancellationRequested || !settings.CheckUpdatesAtStartup ||
                !release.ShouldRemind(installed, settings.SkippedUpdateVersion))
                return;
        }

        if (!CanShowUpdateDialog(owner))
        {
            if (preStaged is not null && !closing)
            {
                pendingSilentUpdate = (release, preStaged, visit);
                if (!pendingSilentHooked)
                {
                    Window.Activated += ShowPendingSilentUpdateOnActivation;
                    pendingSilentHooked = true;
                }
            }
            return;
        }

        await PresentUpdateDialogAsync(owner, installed, release, visit, preStaged);
    }

    private bool CanShowUpdateDialog(FrameworkElement owner) =>
        Window.AppWindow.IsVisible && owner.XamlRoot is { } root &&
        !VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is ContentDialog);

    private async Task PresentUpdateDialogAsync(FrameworkElement owner, string installed, PublishedRelease release,
        Func<Uri, Task> visit, DownloadedRelease? preStaged)
    {
        var choice = await UpdateAnnouncementDialog.ShowAsync(owner, installed, release, FormatReleaseNotes(release), preStaged);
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
        if (release.Version == new Version(1, 3, 0))
            return InterfaceText.Get(
                """
                ### 新增
                - 全新「快捷轮盘」：4 套原生样式（浮玉分瓣 / 流光圆盘 / 卡片星环 / 极简细环）、4/6/8 格与最多 5 页切换，在「设置 → 快捷键」统一自定义鼠标侧键 X1/X2、中键或任意键盘组合键呼出，内置纸鸢动作、桌面文件/软件直拖绑定及自定义快捷键与 PNG/ICO 图标。
                - 游戏与全屏免打扰模式：进入全屏应用、演示状态或命中自定义排除进程名单时，自动释放全局热键与快捷轮盘触发，离开后自动恢复。
                - 纸鸢 AI 工作台（MCP）：随包集成 FileKite.McpServer，一键生成 Antigravity、Codex CLI、Claude Code、Cursor、VS Code、DeepSeek Harness 接入配置；原生 WebView2 小窗与侧边栏自动同步主程序 8 套浅/深配色，提供空间分析分段容量条、搜索、暂存、行内 Diff 预检批处理与安全清理。
                - 应用内静默更新与自动安装：发现新版本支持后台静默下载、SHA-256 与 ZIP 完整性校验，确认后由独立更新器等待任务完成并原子替换重启，失败自动回滚且保护用户资料与外置引擎。

                ### 修复与优化
                - 首次冷启动索引搜索大幅提速：优先遍历常用目录并分批发布，冷启动首次命中耗时由 12.3 秒缩短至约 0.87 秒，支持按需启用 NTFS 极速建库。
                - 修复八套配色下拉框未选项文字发灰与多磁盘卷标签高 DPI 换行裁切问题；优化快捷轮盘悬停视觉反馈与翻页动效。
                """,
                """
                ### Added
                - New Quick Wheel: 4 native styles (Petals / Disc / Cards / Minimal), 4/6/8 slots across up to 5 pages, customizable trigger in Settings → Shortcuts (Mouse X1/X2, Middle button, or any custom keyboard shortcut), FileKite actions, drag-and-drop file/app binding, and custom hotkey actions with PNG/ICO icons.
                - Game & Fullscreen Do Not Disturb: automatically releases global hotkeys and radial wheel triggers during fullscreen apps, presentations, or excluded processes, restoring them once you leave.
                - FileKite AI Workbench (MCP): bundled FileKite.McpServer with one-click setup for Antigravity, Codex CLI, Claude Code, Cursor, VS Code, and DeepSeek Harness; standalone WebView2 window and sidebar sync all 8 light/dark palettes with Space, Search, Staging, inline-diff Batch Preview/Execute/Undo, and Safe Cleanup.
                - Silent in-app updates: background download with SHA-256 and ZIP integrity checks, followed by atomic replacement and restart via a standalone updater that preserves user data and external engines.

                ### Fixes & Improvements
                - Much faster cold-start search indexing: prioritizes common directories and publishes in batches (first hit reduced from 12.3s to ~0.87s), with optional on-demand NTFS fast indexing.
                - Fixed unselected dropdown text contrast across all 8 palettes and multi-volume chip wrapping at high DPI; refined radial wheel hover feedback and page-turn motion.
                """);
        if (release.Version == new Version(1, 2, 2))
            return InterfaceText.Get(
                """
                ### 新增
                - 系统托盘右键菜单升级为浅深双主题旗舰状态版；资源管理器右键新增独立「解除文件占用」窗口与 1:1 原生矢量动效。
                - 软件卸载支持通用双击自主卸载，提供精简确认弹窗、Steam 软件适配与可确认归属的注册表残留清理。
                - Alt+Space 悬浮搜索支持收藏软件拖拽排序（同步 Alt+1~9）、0ms 本地计算器与盘符/UNC 路径直达，右键菜单跟随指针并带底栏提示。
                - 文件查重全屏对比升级为自适应多列画廊，可一次对比组内全部重复副本并直接切换保留原件。
                - 主窗口标题栏右侧新增全局「结束分析并释放内存」按钮，实测回显私有工作集变化，同时保留暂存区、待处理清单与磁盘索引。
                - 补齐右键菜单、二次弹窗、托盘、占用解锁、查重及卸载页的三语适配；设置中心整合右键菜单卡片并新增诊断日志与一键复制摘要。

                ### 修复与优化
                - 延后启动索引预热与后台压缩，关闭到托盘、取消 Alt+Space 悬浮搜索（1.8 秒自动销毁）及空闲同步后自动释放缓存并修剪工作集，前台稳态低于 100 MB、托盘待机约 10–15 MB。
                - 空间分析矩形图升级单细线居中抓手并新增扫盘雷达与图例聚焦；补齐全局拖放流动虚线、批处理进度环、改名高亮与预览骨架屏。
                - 修复文件查重右侧面板入场动画导致的卡片重叠与留白问题；修复多处深浅色画刷查找与弹窗亚像素发虚。
                """,
                """
                ### Added
                - Flagship dual-theme tray status menu and standalone Explorer "Unlock File" window with 1:1 native vector animations.
                - Universal double-click software uninstall modal with streamlined confirmation, Steam support, and verified registry residue cleanup.
                - Alt+Space floating search upgrades: drag-to-reorder pinned apps (syncs Alt+1~9), 0ms local calculator, direct drive/UNC path jump, and footer toast feedback.
                - Duplicate finder fullscreen compare now displays all copies in a responsive multi-column gallery with direct keep-original toggling.
                - Global "End analysis & release memory" button in the TitleBar with accurate settled Private Working Set feedback, preserving staging, pending lists, and disk indexes.
                - Complete trilingual (ZH-Hans / ZH-Hant / EN) coverage across context menus and dialogs, grouped Explorer menu settings, and one-click diagnostic summaries.

                ### Fixes & Improvements
                - Deferred startup warmup and background compaction eliminate login disk spikes; hiding to tray, dismissing Alt+Space (auto-released after 1.8s), and idle sync trim SQLite & working-set memory to stay under 100 MB foreground (~10–15 MB tray idle).
                - Space Analysis Treemap single-line centered splitter with radar indicator and legend focus, plus global drop-zone, batch progress ring, rename diff, and skeleton preview polish.
                - Fixed Duplicate Finder right-pane entrance animation overlap, static theme brush lookups, and subpixel dialog blur.
                """);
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
