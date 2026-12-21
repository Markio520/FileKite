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
    private (PublishedRelease Release, DownloadedRelease Package)? stagedUpdate;
    private Task<DownloadedRelease>? activeUpdateStage;
    private PublishedRelease? transferRelease;
    private CancellationTokenSource? transferCancellation;
    private event Action<ReleaseTransferProgress>? TransferProgress;
    private ReleaseTransferProgress? lastProgress;
    private (PublishedRelease Release, string Installed, Func<Uri, Task> Visit,
        Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? Stage)? pendingUpdate;
    private bool checkingUpdates;
    private DateTimeOffset? lastUpdateCheck;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? updateTimer;
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(12);

    internal DownloadedRelease? TryGetStagedUpdate(PublishedRelease release) =>
        stagedUpdate is { } ready && SameDownload(ready.Release, release) && File.Exists(ready.Package.Path) ? ready.Package : null;

    private static bool SameDownload(PublishedRelease? first, PublishedRelease second)
    {
        if (first == null || first.Version != second.Version || first.Package != second.Package ||
            first.Manifest != second.Manifest || first.Checksum != second.Checksum) return false;
        var installed = Version.Parse(SettingsOperations.AppVersion);
        return first.Deltas.GetValueOrDefault(installed) == second.Deltas.GetValueOrDefault(installed);
    }

    // Dialogs and activation callbacks enter on the window dispatcher. Closing an automatic
    // announcement detaches its observer while the transfer continues under the app lifetime.
    internal async Task<DownloadedRelease> StageUpdateAsync(PublishedRelease release, IProgress<ReleaseTransferProgress> progress,
        CancellationToken observer, bool fullOnly, Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? stage = null)
    {
        if (fullOnly) stagedUpdate = null;
        if (TryGetStagedUpdate(release) is { } ready) return ready;
        while (activeUpdateStage is { IsCompleted: false } other && !SameDownload(transferRelease, release))
        {
            try { await other.WaitAsync(observer); } catch (Exception) when (!observer.IsCancellationRequested) { }
        }
        if (activeUpdateStage is not { IsCompleted: false })
        {
            transferRelease = release;
            transferCancellation?.Dispose();
            transferCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            lastProgress = null;
            var token = transferCancellation.Token;
            var report = new Progress<ReleaseTransferProgress>(p =>
            {
                if (transferCancellation?.Token != token) return;
                lastProgress = p;
                TransferProgress?.Invoke(p);
            });
            activeUpdateStage = TransferAsync();
            async Task<DownloadedRelease> TransferAsync()
            {
                var result = stage != null ? await stage(release, token) :
                    await ReleaseDownload.StageAsync(release, ProfileDirectory, report, token,
                        fullOnly ? null : Version.Parse(SettingsOperations.AppVersion));
                stagedUpdate = (release, result);
                return result;
            }
        }
        if (lastProgress != null) progress.Report(lastProgress);
        TransferProgress += progress.Report;
        try { return await activeUpdateStage.WaitAsync(observer); }
        finally { TransferProgress -= progress.Report; }
    }

    internal void CancelTransfer(PublishedRelease release)
    {
        if (SameDownload(transferRelease, release)) transferCancellation?.Cancel();
    }

    internal string UpdateBlocker()
    {
        string T(string zh, string en) => InterfaceText.Get(zh, en);
        if (Jobs.Items.FirstOrDefault(job => job.IsRunning) is { } task)
            return Controls.WorkspaceLocalization.Translate(task.Name);
        if (indexRuntime?.IsUpdating == true) return T("索引同步", "index synchronization");
        if (LoadedEngineSettings?.IsBusy == true) return T("引擎下载或校验", "engine download or verification");
        if (LoadedCopy?.IsBusy == true) return T("复制与整理", "copy and organize");
        if (LoadedConversion?.IsBusy == true) return T("文件转换", "conversion");
        if (LoadedNaming?.IsBusy == true) return T("创建与改名", "create or rename");
        if (LoadedCleanup?.IsBusy == true) return T("卸载与清理", "uninstall or cleanup");
        if (LoadedSpace?.IsBusy == true) return T("空间分析", "space analysis");
        if (((MainWindow)Window).WorkspacePage?.IsProcessingDuplicates == true) return T("文件查重", "duplicate scan");
        if (Search.IsBusy) return T("搜索", "search");
        if (closing || decidingClose) return T("窗口关闭确认", "window close confirmation");
        return T("文件导入", "file import");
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

    private void StartUpdateChecks()
    {
        Window.Activated += (_, args) =>
        {
            if (args.WindowActivationState != WindowActivationState.Deactivated) CheckUpdatesWhenDue();
        };
        updateTimer = Window.DispatcherQueue.CreateTimer();
        updateTimer.IsRepeating = true;
        updateTimer.Interval = CheckInterval;
        updateTimer.Tick += (_, _) => CheckUpdatesWhenDue();
        updateTimer.Start();
    }

    private void UpdateCheckTimer()
    {
        if (updateTimer == null) return;
        // While a visible window is covered by another dialog, retry presentation without querying GitHub.
        var interval = pendingUpdate != null && Window.AppWindow.IsVisible ? TimeSpan.FromSeconds(2) : CheckInterval;
        if (updateTimer.Interval != interval) updateTimer.Interval = interval;
    }

    internal void AnnouncementOpened(PublishedRelease release)
    {
        if (pendingUpdate?.Release.Version == release.Version) pendingUpdate = null;
        UpdateCheckTimer();
    }

    private bool TryBeginScheduledCheck(DateTimeOffset now)
    {
        if (lastUpdateCheck is { } last && now >= last && now - last < CheckInterval) return false;
        lastUpdateCheck = now;
        return true;
    }

    private async void CheckUpdatesWhenDue()
    {
        if (closing || lifetime.IsCancellationRequested || checkingUpdates || Window.Content is not FrameworkElement owner) return;
        checkingUpdates = true;
        try
        {
            if (pendingUpdate is { } pending && CanShowUpdateDialog(owner))
            {
                pendingUpdate = null;
                if (Preferences.Current.CheckUpdatesAtStartup &&
                    pending.Release.ShouldRemind(pending.Installed, Preferences.Current.SkippedUpdateVersion))
                    await PresentUpdateDialogAsync(owner, pending.Installed, pending.Release, pending.Visit, pending.Stage);
                return;
            }
            if (!Preferences.Current.CheckUpdatesAtStartup || !NetworkInterface.GetIsNetworkAvailable() ||
                !TryBeginScheduledCheck(DateTimeOffset.UtcNow)) return;
            updateTimer?.Stop();
            updateTimer?.Start();
            await RunStartupUpdateAsync(owner, SettingsOperations.AppVersion, NetworkInterface.GetIsNetworkAvailable,
                async () => (await SettingsOperations.QueryUpdateAsync(silent: true)).Release,
                async page => { await Windows.System.Launcher.LaunchUriAsync(page); });
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { LogWarning("UpdateCheck", error); }
        finally { checkingUpdates = false; UpdateCheckTimer(); }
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

        if (!CanShowUpdateDialog(owner))
        {
            pendingUpdate = (release, installed, visit, stage);
            return;
        }
        pendingUpdate = null;
        await PresentUpdateDialogAsync(owner, installed, release, visit, stage);
    }

    private bool CanShowUpdateDialog(FrameworkElement owner) =>
        Window.AppWindow.IsVisible && owner.XamlRoot is { } root &&
        !VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is ContentDialog);

    private async Task PresentUpdateDialogAsync(FrameworkElement owner, string installed, PublishedRelease release,
        Func<Uri, Task> visit, Func<PublishedRelease, CancellationToken, Task<DownloadedRelease>>? stage)
    {
        var choice = await UpdateAnnouncementDialog.ShowAsync(owner, installed, release, FormatReleaseNotes(release), TryGetStagedUpdate(release), stage);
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
        if (release.Version == new Version(1, 5, 1))
            return InterfaceText.Get(
                """
                ### 新增
                - 本地离线模型（Ollama）工作台接入：支持 Ollama 与 OpenAI 兼容接口（LM Studio / llama.cpp），自动绕过系统代理检测模型，独立启动本地 AI 工作台并保留硬安全锁强制预检确认。
                - 文件校验和计算与比对：暂存区、搜索右键与快速预览新增流式 SHA-256 / MD5 / SHA-1 计算、预期值自动比对及 .sha256 清单导出/批量校验。
                - 空文件夹 / 0 字节 / 失效快捷方式清理：集成于「卸载与清理」，自动跳过占位文件、网络路径、未挂载盘符与保护目录，默认安全移入回收站。
                - 可复用批处理预设：支持 1~2 步组合的 JSON 预设保存与管理，支持从暂存区、悬浮文件筐与快捷轮盘调用，应用前必须预览目标。

                ### 优化与修复
                - 本地模型总开关关闭时自动收起下方配置行；连接失败显示友好的三语提示（不再直接显示底层 Socket 异常原文）。
                - 设置页错误/警告提示统一使用公共浮动胶囊提示条，挂载于弹窗覆盖层不阻塞周边点击，修复无法点 × 与反复连弹问题（新增去重、3 秒节流与队列上限），优化长文案纵向排布及进度条圆角贴合。
                - 关于页「更新公告」恢复为独立公共弹窗；新增低完整性启动自动检测与友好权限提示，加固 AI 客户端 `.filekite.bak` 备份覆写与单客户端异常隔离。
                """,
                """
                ### Added
                - Local offline model (Ollama) workbench: supports Ollama and OpenAI-compatible endpoints (LM Studio / llama.cpp), bypasses system proxy for loopback, launches the standalone local AI workbench with hard safety locks enforcing preview confirmation.
                - File Checksum calculator & verifier: streaming SHA-256 / MD5 / SHA-1 calculation from Staging, Search context menu, and Quick Look, with paste-to-compare and .sha256 manifest export/batch verification.
                - Empty Folder / 0-Byte / Broken Shortcut cleanup: integrated into Uninstall & Cleanup with safe exclusions for placeholder files, network/unmounted paths, and protected directories, recycling by default.
                - Reusable Batch Presets: save and manage 1-2 step JSON presets, invoke them from Staging, Floating File Shelf, or Quick Wheel, always previewing targets before execution.

                ### Fixes & Improvements
                - Local model configuration rows now collapse when the master toggle is off, and connection errors show friendly localized messages instead of raw socket text.
                - Unified Settings error/warning notifications onto the shared floating toast mounted inside the dialog overlay so clicks are never blocked, fixed dismissing with × and duplicate error bursts (dedup, 3s throttle, queue cap), improved multi-line layout, and fixed countdown-bar corner clipping.
                - Restored the About page Release Notes button to open the shared Update Announcement dialog; added low-integrity process detection with localized permission hints, hardened `.filekite.bak` backup overwrites, and isolated per-client AI sync failures.
                """);
        if (release.Version == new Version(1, 5, 0))
            return InterfaceText.Get(
                """
                ### 新增
                - 全新「悬浮文件筐」：支持按需唤起（拖起配合 Alt 等修饰键）与固定在屏幕边缘（一体半胶囊拉手、跨屏接缝防误触、平滑滑入动效），新增 Alt+B 一键收编资源管理器选中项与托盘临时显隐，支持去重、跨应用拖出、多选精准交接至批处理及可选主暂存区同步。
                - 新版便携更新器与增量更新基线：随 v1.5.0 完整包交付新版更新器与文件清单，后续版本起自动优先匹配增量更新包，支持后台可续传下载、SHA-256 校验、运行任务防打断与失败自动回滚。
                - 标题栏安全内存释放与统一任务队列：单击标题栏内存按钮安全释放闲置缓存（保留搜索、分析、查重与任务），右键支持深度释放、结束分析、清空查重与资源查看；手动空间分析、查重、回收及文件夹搬家全面接入任务队列。

                ### 优化与修复
                - 批处理与工作台：暂存区新增失效引用排查、最近移出撤销与同组拖放排序；改名/创建支持按冲突、异常和变化筛选核对；大文件复制支持暂停/继续/取消，转换与复制重试仅处理未完成项。
                - 搜索、预览与空间：主搜索支持 200 项双向滚动续页与快捷键；悬浮搜索优化后台重查稳定不闪跳、F2 带恢复日志改名并同步引用；查重取消重扫保留原件记录；空间增长与矩形图联动。
                - AI 工作台（MCP）：引入 Zig 原生 stdio 代理共享主机与小窗，最小化空闲自动释放 WebView2 渲染进程并在恢复时重建同视图快照，补齐 20 项工具说明与三语适配。
                - 性能与稳定性：优化搜索索引查询与大目录增量追赶，降低内存与磁盘读写；修复托盘菜单系统关闭后重开崩溃、悬浮文件筐高对比度订阅与拖拽松键残留等问题。
                """,
                """
                ### Added
                - New Floating File Shelf: supports on-demand activation (drag with modifier key, default Alt) and pinned screen-edge docking (semi-capsule handle, multi-monitor seam protection, smooth slide-in motion), Alt+B global shortcut to collect selected Explorer files, tray show/hide toggle, deduplication, drag-out to other apps, selective handoff to batch workflows, and optional Staging sync.
                - New Portable Delta Updater baseline: v1.5.0 ships the new updater and release manifest so future updates (v1.6.0+) can use verified delta packages with automatic full-package fallback, resumable background downloads, SHA-256 verification, active-task protection, and rollback.
                - Safe TitleBar Memory Release & Unified Task Queue: click to safely reclaim idle caches while keeping search, analysis, duplicates, selections, and active jobs; right-click for deep release, ending analysis, clearing duplicates, or resource inspection; manual space scans, duplicate scans, recycling, and folder migrations now run in the unified task queue.

                ### Fixes & Improvements
                - Staging & Batch Workflows: broken-reference checks, undo for recently removed items, and drag-to-reorder in Staging; conflict/issue/change filters in Rename/Create previews; pause/resume/cancel for large copies and retry only unfinished items in Convert/Copy.
                - Search, Preview & Space: 200-item bidirectional paging in main search; stable background re-queries and journaled F2 rename in Floating Search; preserved keep-original records after cancelled duplicate rescans; linked space-growth list and Treemap.
                - AI Workbench (MCP): native Zig stdio proxy sharing one host/window across connections, idle WebView2 renderer release on minimize with safe view restoration, 20 documented tools, and trilingual polish.
                - Performance & Stability: faster index queries and adaptive large-folder journal catch-up; fixed tray menu reopen crash after system close, Floating Shelf high-contrast subscription/stuck-drag issues, and shutdown timer cleanup.
                """);
        if (release.Version == new Version(1, 4, 0))
            return InterfaceText.Get(
                "### 新增\n- 空间分析支持跨盘迁移文件夹并建立 NTFS 联接，可通过迁移记录还原。\n- 支持搜索 Office 和 PDF 正文，预览时定位首个命中。\n- 在资源管理器选中文件后可按空格快速预览。",
                "### Added\n- Move folders across volumes with NTFS junctions and restore them from migration history.\n- Search inside Office documents and PDFs and jump to the first match in the preview.\n- Press Space on a selected file in Explorer for a quick preview.");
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
                - 独立文件查重工作台支持精确查重，可逐组核对原件、比较预览和确认回收。整盘扫描跳过系统目录及已识别的软件运行位置。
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
