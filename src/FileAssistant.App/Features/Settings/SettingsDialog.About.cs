using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    private void BuildAbout()
    {
        AddSection("版本与运行环境", "Version & environment", "纸鸢 FileKite Markio 作者 关于 软件 版本 环境 检查更新 自动更新 静默 后台 自动下载 更新公告 更新日志 诊断 日志 排障 QQ群 交流群 1135467486 GitHub 仓库 反馈 Issues .NET Windows App SDK WinUI 3 SQLite author specifications release feedback logs diagnostics silent background",
            cards =>
        {
            var name = Label(InterfaceText.Brand, "SettingHeading");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(name, "Settings.About.Brand");
            name.FontSize = 18;
            var metadata = Label(string.Format(T("版本 {0} · Windows {1} · 作者 Markio", "Version {0} · Windows {1} · Author Markio"),
                SettingsOperations.AppVersion, RuntimeInformation.ProcessArchitecture), "SettingCaption");
            metadata.FontSize = 11.5;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(metadata, "Settings.About.Metadata");
            var versionPill = new Border
            {
                Style = LocalStyle("SettingInset"),
                BorderThickness = new(1),
                CornerRadius = new(9),
                Padding = new(9, 2, 9, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = metadata
            };
            var tagline = Label(T("轻巧高效的本机文件批处理、搜索与磁盘空间助手", "Lightweight local file batching, search, and disk space workbench"), "SettingCaption");
            var titles = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(name);
            titles.Children.Add(versionPill);
            titles.Children.Add(tagline);

            var idleCheckLabel = T("检查更新", "Check for updates");
            var checkingLabel = T("正在检查…", "Checking...");
            Button check = null!;
            check = ActionButton(idleCheckLabel, async () =>
            {
                check.IsEnabled = false;
                check.Content = checkingLabel;
                try
                {
                    var result = await SettingsOperations.QueryUpdateAsync();
                    if (!opened) return;
                    if (!result.Failed && result.UpdateAvailable && result.Release is { } release)
                    {
                        await ShowReleaseAsync(release);
                        return;
                    }
                    HyperlinkButton? action = null;
                    if (result.ReleaseUrl is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    {
                        action = new HyperlinkButton
                        {
                            Content = result.UpdateAvailable ? T("前往下载 ↗", "Download ↗") : T("打开发布页 ↗", "Open releases ↗"),
                            NavigateUri = uri
                        };
                    }
                    var severity = result.Failed
                        ? InfoBarSeverity.Warning
                        : result.UpdateAvailable ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
                    Notify(T("版本更新", "App updates"), result.Message, severity, action);
                }
                finally
                {
                    check.Content = idleCheckLabel;
                    check.IsEnabled = true;
                }
            });
            check.Style = LocalStyle("SettingPrimaryButton");

            var notes = Label("", "SettingCaption");
            notes.Visibility = Visibility.Collapsed;
            notes.TextWrapping = TextWrapping.Wrap;
            notes.IsTextSelectionEnabled = true;
            notes.Margin = new Thickness(12, 6, 12, 8);
            Button changelogBtn = null!;
            changelogBtn = ActionButton(T("更新公告", "Release notes"), () =>
            {
                var expanded = notes.Visibility != Visibility.Visible;
                if (expanded)
                {
                    var version = Version.Parse(SettingsOperations.AppVersion);
                    notes.Text = App.FormatReleaseNotes(new(version, new Uri(SettingsOperations.ReleasesUrl), ""))
                        .Replace("### ", "").Replace("- ", "• ");
                }
                notes.Visibility = Visible(expanded);
                changelogBtn.Content = expanded ? T("收起公告", "Hide notes") : T("更新公告", "Release notes");
                return Task.CompletedTask;
            });

            var headerActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            headerActions.Children.Add(changelogBtn);
            headerActions.Children.Add(check);

            var image = new Image { Width = 52, Height = 52 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(image, "Settings.About.Icon");
            Bind(s => AppIconAssets.SetImage(image, s.AppIcon));
            var iconFrame = new Border
            {
                Width = 56, Height = 56, CornerRadius = new(13),
                Style = LocalStyle("SettingWireContent"), BorderThickness = new(1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = image
            };
            var hero = new Border
            {
                Style = LocalStyle("SettingHeroAccentCard"),
                Padding = new(18, 16, 18, 16),
                MinHeight = 92,
                Child = Pair(Leading(iconFrame, titles), headerActions, 420)
            };
            cards.Children.Add(hero);
            cards.Children.Add(notes);

            cards.Children.Add(BentoGroup(g =>
            {
                g.SwitchRow(T("启动时自动检查更新提醒", "Check for updates at startup"), s => s.CheckUpdatesAtStartup, (s, v) => s with { CheckUpdatesAtStartup = v },
                    T("首次打开主窗口及驻留期间每 12 小时检查 GitHub 正式版", "Checks GitHub when the main window opens and every 12 hours while running."), "\uE895");
                g.SwitchRow(T("允许在应用内安装更新", "Allow in-app updates"), s => s.AllowInAppUpdates, (s, v) => s with { AllowInAppUpdates = v },
                    T("点击「立即更新」后下载并校验正式版，任务结束后重启纸鸢", "Choose Update now to download and verify a release. FileKite restarts when your tasks are finished."), "\uE896");
                var silentUpdateTitle = T("检测到新版本时后台静默下载", "Download updates silently in the background");
                var silentUpdateSwitch = Switch(silentUpdateTitle, s => s.AutoDownloadUpdates, (s, v) => s with { AutoDownloadUpdates = v });
                ShowRowWhen(g.Row(silentUpdateTitle, silentUpdateSwitch,
                    T("显示更新公告后，在后台下载并校验，完成后可安装并重启", "Downloads and verifies the release in the background when its announcement opens."),
                    "\uE753", 210), s => s.AllowInAppUpdates);
            }));

            cards.Children.Add(BentoGroup(g =>
            {
                Button copyQqBtn = null!;
                copyQqBtn = ActionButton(T("复制群号", "Copy group ID"), () =>
                {
                    var data = new DataPackage(); data.SetText(SettingsOperations.OfficialQqGroup);
                    Clipboard.SetContent(data);
                    Controls.WorkspaceMotion.FlashCopied(copyQqBtn);
                    return Task.CompletedTask;
                });
                g.Row(T("官方交流 QQ 群", "Official QQ Group"), copyQqBtn,
                    string.Format(T("群号：{0} · 欢迎交流使用技巧与反馈建议", "Group ID: {0} · Share feedback and tips"), SettingsOperations.OfficialQqGroup), "\uE8BD");
                Button copySpecsBtn = null!;
                copySpecsBtn = ActionButton(T("复制规格信息", "Copy specifications"), () =>
                {
                    var data = new DataPackage(); data.SetText(SettingsOperations.RuntimeDetails);
                    Clipboard.SetContent(data);
                    Controls.WorkspaceMotion.FlashCopied(copySpecsBtn);
                    return Task.CompletedTask;
                });
                g.Row(T("运行环境规格", "Runtime specifications"), copySpecsBtn, SettingsOperations.RuntimeSummary, "\uE9D9");

                var logDir = Path.Combine(App.ProfileDirectory, "Logs");
                var logFile = Path.Combine(logDir, "app-errors.log");
                var openLogsBtn = ActionButton(T("打开日志目录", "Open logs"), async () =>
                {
                    Directory.CreateDirectory(logDir);
                    var folder = await StorageFolder.GetFolderFromPathAsync(logDir);
                    if (!await Launcher.LaunchFolderAsync(folder))
                        throw new IOException(T("无法打开日志目录。", "Could not open the log folder."));
                });
                Button copyDiagBtn = null!;
                copyDiagBtn = ActionButton(T("复制诊断摘要", "Copy diagnostics"), () =>
                {
                    var summary = new System.Text.StringBuilder();
                    summary.AppendLine(SettingsOperations.RuntimeDetails);
                    summary.AppendLine($"Profile: {App.ProfileDirectory}");
                    summary.AppendLine($"WorkingSet: {Environment.WorkingSet / (1024d * 1024d):0.0} MiB");
                    summary.AppendLine($"Theme: {App.Preferences.Current.Mode} / {App.Preferences.Current.Palette}");
                    if (File.Exists(logFile))
                    {
                        var tail = File.ReadLines(logFile).TakeLast(20).ToArray();
                        if (tail.Length > 0)
                        {
                            summary.AppendLine("--- Recent Error Log ---");
                            foreach (var line in tail) summary.AppendLine(line);
                        }
                    }
                    else
                    {
                        summary.AppendLine("Recent Error Log: none");
                    }
                    var data = new DataPackage(); data.SetText(summary.ToString());
                    Clipboard.SetContent(data);
                    Controls.WorkspaceMotion.FlashCopied(copyDiagBtn);
                    return Task.CompletedTask;
                });
                var diagActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                diagActions.Children.Add(openLogsBtn);
                diagActions.Children.Add(copyDiagBtn);
                g.Row(T("诊断日志与排障", "Diagnostic logs & troubleshooting"), diagActions,
                    File.Exists(logFile)
                        ? T("已记录本机异常日志，反馈问题时可一键复制诊断摘要", "Error logs are saved locally. Copy a diagnostic summary when reporting issues.")
                        : T("当前无异常日志记录，点击可查看日志目录或复制运行摘要", "No error logs recorded. Open the log folder or copy a runtime summary."), "\uE9F5");
                var links = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                var repoBtn = ActionButton(T("GitHub 仓库 ↗", "GitHub ↗"), () => OpenExternalUriAsync(SettingsOperations.RepositoryUrl));
                var issuesBtn = ActionButton(T("反馈问题 ↗", "Report issue ↗"), () => OpenExternalUriAsync(SettingsOperations.IssuesUrl));
                links.Children.Add(repoBtn);
                links.Children.Add(issuesBtn);
                g.Row(T("项目主页与问题反馈", "Project homepage & feedback"), links,
                    T("查看开源代码、发布说明，或附带规格信息提交反馈", "View source code, release notes, or report issues with your runtime specs"), "\uE774");
            }));
        }, showHeading: false);
        AddSection("隐私承诺与开源许可声明", "Privacy & open-source licenses", "隐私 离线 零遥测 许可证 来源 声明 第三方 MIT Apache BSD LGPL MPL licenses privacy telemetry",
            cards =>
        {
            var sheet = new StackPanel { Spacing = 4 };
            AddLicense(sheet, "CommunityToolkit.Mvvm / Microsoft.Data.Sqlite / TaskScheduler", "MIT", "CommunityToolkit*");
            AddLicense(sheet, "Magick.NET / PdfPig / PDFiumCore / BCUninstaller", "Apache-2.0", "Apache-2*");
            AddLicense(sheet, "PDFium (Chromium)", "BSD-3-Clause", "PDFium-*_pdfium.txt");
            AddLicense(sheet, "FFmpeg (LGPL shared)", "LGPL-3.0", null);
            AddLicense(sheet, "LibreOffice Headless", "MPL-2.0", "LibreOffice-*-license.txt");
            var folder = ActionButton(T("打开全部随包声明 ↗", "Open all bundled notices ↗"), async () =>
            {
                var directory = await StorageFolder.GetFolderFromPathAsync(SettingsOperations.LicenseDirectory);
                if (!await Launcher.LaunchFolderAsync(directory)) throw new IOException(T("无法打开许可文件夹。", "Could not open the license folder."));
            });
            folder.Margin = new(0, 6, 0, 0);
            sheet.Children.Add(folder);
            string title = T("第三方开源组件与许可证清单", "Third-party components and licenses");
            cards.Children.Add(BentoGroup(g =>
            {
                g.Row(T("本机离线处理 · 零遥测", "Local processing · zero telemetry"),
                    desc: T("文件操作在本机执行。启用 AI 插件后，智能体可以获取所查询的路径和元数据。",
                        "File operations run on this device. Enabling the AI plugin lets your agent receive the paths and metadata it queries."), glyph: "\uE72E");
                g.AddInlineElement(Disclosure(title, Texts(title, "Licenses/", "\uE8A5"), sheet, expanded: false, inline: true), dividerLeft: 60);
            }));
        });
    }

    private async Task ShowReleaseAsync(Core.Settings.PublishedRelease release)
    {
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void AfterClose(ContentDialog _, ContentDialogClosedEventArgs __) => dismissed.TrySetResult();
        Closed += AfterClose;
        try
        {
            Hide();
            await dismissed.Task.WaitAsync(App.Stopping);
        }
        finally { Closed -= AfterClose; }
        var preStaged = ((App)Application.Current).TryGetStagedUpdate(release);
        var choice = await UpdateAnnouncementDialog.ShowAsync(themeRoot, SettingsOperations.AppVersion, release, App.FormatReleaseNotes(release), preStaged);
        if (App.Stopping.IsCancellationRequested) return;
        if (choice.SkipThisVersion)
            await App.SavePreferenceAsync(current => current with { SkippedUpdateVersion = release.Version.ToString() });
        if (choice.VisitReleasePage)
            await Launcher.LaunchUriAsync(release.Page);
    }

    private void AddLicense(StackPanel panel, string component, string license, string? pattern)
    {
        var open = ActionButton(license + " ↗", async () =>
        {
            var file = pattern is null ? Path.Combine(Core.BundledLayout.AppDirectory, "Engines", "ffmpeg", "LICENSE.txt") :
                Directory.EnumerateFiles(SettingsOperations.LicenseDirectory, pattern).FirstOrDefault();
            if (file is null || !File.Exists(file)) throw new FileNotFoundException(T("此构建中未找到相应的许可文件。", "The license file is missing from this build."));
            if (!await Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(file)))
                throw new IOException(T("无法打开许可文件。", "Could not open the license file."));
        });
        open.MinHeight = 26; open.FontSize = 11.5; open.Padding = new(9, 2, 9, 2);
        NameControl(open, component + " · " + license);
        panel.Children.Add(Pair(Label(component, "SettingCaption"), open, 235));
    }

    private async Task OpenExternalUriAsync(string url)
    {
        if (!await Launcher.LaunchUriAsync(new Uri(url)))
            throw new IOException(T("无法打开外部链接。", "Could not open the external link."));
    }
}
