using System.Text.Json;
using FileAssistant.App.Controls;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Mcp;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    public static Func<string, string, McpClientIntegrator>? McpIntegratorFactory { get; set; }

    private Func<Task>? initialClientRefresh;
    private int clientScanRevision;

    private void BuildAiPlugin()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "FileKite.McpServer.exe");
        var available = File.Exists(executable);
        var integrator = McpIntegratorFactory?.Invoke(executable, App.ProfileDirectory)
            ?? new McpClientIntegrator(executable, App.ProfileDirectory);
        var testPrompt = T("用纸鸢打开工作台", "Open the FileKite workbench");
        var instructions = T(
            "用 open_filekite_sidebar 打开工作台。按回传的指令和证据回答。预览批处理或解锁后，须取得用户对该方案或进程的明确确认。判断能否删除前，若无取证数据，先用 filekite_inspect_path 检查路径。逐项说明用途与软件归属、风险与删后影响、更稳妥的清理建议。先用 filekite_recycle_paths 预览清单，只有用户明确确认这些路径后才传 confirmed=true。只移入回收站，遵守保护策略。",
            "Open the workbench with open_filekite_sidebar and answer the returned command using its evidence. Preview batch and unlock operations and obtain explicit approval for the plan or processes. Before advising on deletion, use filekite_inspect_path if evidence is missing. For each path explain its purpose and owner, risk and impact, and safer cleanup options. Preview with filekite_recycle_paths. Set confirmed=true only after the user explicitly approves those exact paths. Use the Recycle Bin and honor protected paths.");

        var detectedGroupHost = new Border { Style = LocalStyle("SettingGroupCard") };
        var undetectedList = new StackPanel();
        Expander? otherClientsExpander = null;
        Button? installAllButton = null;
        TextBlock? clientSummaryMetric = null;

        // Top Service Hub Hero Card (Scheme A: elevated hero + 3-column bottom metric strip)
        AddSection("MCP 服务状态", "MCP service status",
            "纸鸢 AI 智能体 MCP 服务 自检 测试小窗 测试口令 侧边栏 工作台 sidebar agent server probe window",
            cards =>
        {
            var statusDot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new(3),
                Style = LocalStyle(available ? "SettingStatusDotOk" : "SettingStatusDotMuted"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var statusText = Label(available ? T("服务已就绪", "Server ready") : T("未找到服务程序", "Server missing"),
                available ? "SettingSuccess" : "SettingCaption");
            statusText.FontSize = 11.5;
            statusText.FontWeight = FontWeights.SemiBold;
            statusText.TextWrapping = TextWrapping.NoWrap;
            var statusPill = new Border
            {
                Style = LocalStyle(available ? "SettingStatusPillOk" : "SettingInset"),
                BorderThickness = new(1), CornerRadius = new(12),
                Height = 24, Padding = new(9, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Horizontal(5, statusDot, statusText)
            };
            AutomationProperties.SetAutomationId(statusPill, "Settings.Ai.ServiceStatus");

            var subtitleText = available
                ? T("本机 stdio 工作台引擎，主程序关闭也可由 AI 按需唤起",
                    "Local stdio workbench engine; agents can launch it on demand")
                : T("当前目录缺少 FileKite.McpServer.exe，请重新安装或构建完整包",
                    "FileKite.McpServer.exe is missing; reinstall or rebuild FileKite");
            var subtitle = Label(subtitleText, "SettingCaption");
            subtitle.MaxLines = 1;
            subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(subtitle, subtitleText);

            var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(Horizontal(8, Label("FileKite MCP Server", "SettingHeading"), statusPill));
            titleStack.Children.Add(subtitle);

            var selfTestBtn = ActionButton(T("服务自检", "Self-test"), async () =>
            {
                statusDot.Style = LocalStyle("SettingStatusDotMuted");
                statusText.Style = LocalStyle("SettingCaption");
                statusText.FontSize = 11.5;
                statusText.FontWeight = FontWeights.SemiBold;
                statusText.Text = T("握手中…", "Testing…");
                statusPill.Style = LocalStyle("SettingInset");

                var probe = await integrator.ProbeServerAsync();
                if (probe.Success)
                {
                    statusDot.Style = LocalStyle("SettingStatusDotOk");
                    statusText.Style = LocalStyle("SettingSuccess");
                    statusText.FontSize = 11.5;
                    statusText.FontWeight = FontWeights.SemiBold;
                    statusText.Text = T($"{probe.ToolCount} 个工具 · {probe.ElapsedMs}ms", $"{probe.ToolCount} tools · {probe.ElapsedMs}ms");
                    statusPill.Style = LocalStyle("SettingStatusPillOk");
                    Notify(T("MCP 服务自检通过", "MCP self-test passed"),
                        T($"已完成标准 stdio 握手，共发现 {probe.ToolCount} 个可用工具（耗时 {probe.ElapsedMs} ms）。",
                          $"Stdio handshake succeeded with {probe.ToolCount} tools in {probe.ElapsedMs} ms."),
                        InfoBarSeverity.Success);
                }
                else
                {
                    statusDot.Style = LocalStyle("SettingStatusDotWarn");
                    statusText.Style = LocalStyle("SettingWarning");
                    statusText.FontSize = 11.5;
                    statusText.FontWeight = FontWeights.SemiBold;
                    statusText.Text = T("握手失败", "Test failed");
                    statusPill.Style = LocalStyle("SettingStatusPillWarn");
                    Notify(T("MCP 服务自检未通过", "MCP self-test failed"),
                        probe.Error ?? T("服务未能正常响应握手请求。", "The server did not respond to the handshake."),
                        InfoBarSeverity.Error);
                }
            }, canExecute: () => available);
            AutomationProperties.SetAutomationId(selfTestBtn, "Settings.Ai.SelfTest");

            var testWindowBtn = ActionButton(T("测试小窗", "Test window"), async () =>
            {
                var launch = await integrator.LaunchTestWindowAsync();
                if (launch.Success)
                {
                    Notify(T("已唤起独立工作台小窗", "Companion window opened"),
                        T($"已通过 FileKite.McpServer.exe 拉起并置顶独立小窗（耗时 {launch.ElapsedMs} ms）。",
                          $"Launched and brought the companion window to front in {launch.ElapsedMs} ms."),
                        InfoBarSeverity.Success);
                }
                else
                {
                    Notify(T("独立小窗测试失败", "Companion window test failed"),
                        launch.Error ?? T("未能唤起独立工作台小窗，请检查 WebView2 运行环境。", "Could not open the companion window. Check WebView2 runtime."),
                        InfoBarSeverity.Error);
                }
            }, canExecute: () => available);
            testWindowBtn.Style = LocalStyle("SettingPrimaryButton");
            AutomationProperties.SetAutomationId(testWindowBtn, "Settings.Ai.TestWindow");
            ToolTipService.SetToolTip(testWindowBtn, T("一键通过 MCP 服务拉起独立小窗，现场验证 WebView2 与前台置顶",
                "Launch the companion window through FileKite.McpServer.exe to verify WebView2 and foreground wake-up"));

            var openDirBtn = AiIconButton("\uE838", T("打开服务所在目录", "Open server folder"), async () =>
            {
                var dir = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory;
                var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                if (!await Launcher.LaunchFolderAsync(folder))
                    throw new IOException(T("无法打开程序目录。", "Could not open the application folder."));
            });
            AutomationProperties.SetAutomationId(openDirBtn, "Settings.Ai.OpenServerDir");

            var heroTopGrid = new Grid { ColumnSpacing = 12, Padding = new(16, 14, 16, 13) };
            heroTopGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            heroTopGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            heroTopGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Place(heroTopGrid, TintedIconBadge("\uE99A", "WorkspaceAccentBrush", 36, 16), 0);
            Place(heroTopGrid, titleStack, 1);
            Place(heroTopGrid, Horizontal(6, selfTestBtn, testWindowBtn, openDirBtn), 2);

            // Bottom 3-column metric strip inside the hero card
            clientSummaryMetric = Label(T("正在扫描…", "Scanning…"), "SettingHeading");
            clientSummaryMetric.FontSize = 12;
            clientSummaryMetric.MaxLines = 1;
            clientSummaryMetric.TextWrapping = TextWrapping.NoWrap;
            clientSummaryMetric.TextTrimming = TextTrimming.CharacterEllipsis;
            var col0 = BuildMetricCell(T("本机客户端", "Local clients"), clientSummaryMetric);

            var engineValue = Label(available ? T("WebView2 就绪", "WebView2 ready") : T("未就绪", "Unavailable"), "SettingHeading");
            engineValue.FontSize = 12;
            engineValue.MaxLines = 1;
            engineValue.TextWrapping = TextWrapping.NoWrap;
            engineValue.TextTrimming = TextTrimming.CharacterEllipsis;
            var col1 = BuildMetricCell(T("独立小窗引擎", "Companion UI"), engineValue);

            var copyPromptBtn = McpCopyButton(T("复制", "Copy"), () => testPrompt);
            copyPromptBtn.MinHeight = 24;
            copyPromptBtn.Padding = new(8, 1, 8, 1);
            copyPromptBtn.FontSize = 11;
            AutomationProperties.SetAutomationId(copyPromptBtn, "Settings.Ai.CopyPrompt");
            ToolTipService.SetToolTip(copyPromptBtn, T($"复制唤醒口令：「{testPrompt}」", $"Copy wake prompt: \"{testPrompt}\""));

            var promptVal = Label(testPrompt, "SettingHeading");
            promptVal.FontSize = 12;
            promptVal.MaxLines = 1;
            promptVal.TextTrimming = TextTrimming.CharacterEllipsis;
            var promptLeft = Horizontal(4, Label(T("口令：", "Prompt:"), "SettingCaption"), promptVal);
            var col2 = new Grid { ColumnSpacing = 6 };
            col2.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            col2.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Place(col2, promptLeft, 0);
            Place(col2, copyPromptBtn, 1);

            var stripGrid = new Grid { ColumnSpacing = 12 };
            stripGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            stripGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            stripGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            stripGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            stripGrid.ColumnDefinitions.Add(new() { Width = new(1.3, GridUnitType.Star) });
            Place(stripGrid, col0, 0);
            Place(stripGrid, new Border { Width = 1, Height = 16, Opacity = 0.6, Style = LocalStyle("SettingRule"), VerticalAlignment = VerticalAlignment.Center }, 1);
            Place(stripGrid, col1, 2);
            Place(stripGrid, new Border { Width = 1, Height = 16, Opacity = 0.6, Style = LocalStyle("SettingRule"), VerticalAlignment = VerticalAlignment.Center }, 3);
            Place(stripGrid, col2, 4);

            var stripHost = new Border
            {
                Style = LocalStyle("SettingSubheaderBar"),
                BorderThickness = new(0, 1, 0, 0),
                Padding = new(16, 8, 16, 8),
                CornerRadius = new(0, 0, 11, 11),
                Child = stripGrid
            };

            var heroBody = new StackPanel();
            heroBody.Children.Add(heroTopGrid);
            heroBody.Children.Add(stripHost);
            cards.Children.Add(new Border
            {
                Style = LocalStyle("SettingHeroAccentCard"),
                Padding = new(0),
                Child = heroBody
            });
        }, showHeading: false);

        BuildLocalLlmSection(integrator, available);

        async Task RefreshClientsAsync()
        {
            int revision = ++clientScanRevision;
            try
            {
                var snapshot = await Task.Run(integrator.InspectAll);
                if (opened && revision == clientScanRevision) RenderClientLists(snapshot);
            }
            catch (Exception error)
            {
                if (!opened || revision != clientScanRevision) return;
                App.LogWarning("Settings.AiClients", error);
                if (clientSummaryMetric is not null) clientSummaryMetric.Text = T("检测失败", "Scan failed");
                if (SectionVisible("ai"))
                    Notify(T("未能检测客户端，请重新检测", "Could not scan clients. Try Rescan."), error.Message, InfoBarSeverity.Error);
            }
        }

        async Task OpenClientConfigFolderAsync(string configPath)
        {
            var dir = Directory.Exists(configPath)
                ? configPath
                : Path.GetDirectoryName(configPath) ?? AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                var parent = Path.GetDirectoryName(dir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase))
                    break;
                dir = parent;
            }
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                dir = AppContext.BaseDirectory;
            var folder = await StorageFolder.GetFolderFromPathAsync(dir);
            if (!await Launcher.LaunchFolderAsync(folder))
                throw new IOException(T("无法打开配置目录。", "Could not open the configuration folder."));
        }

        MenuFlyoutItem BuildClientMenuItem(string text, string glyph, Func<Task> action, string? automationId = null, bool danger = false)
        {
            var icon = Icon(glyph, 13.5);
            var item = new MenuFlyoutItem
            {
                Text = text,
                Icon = icon
            };
            if (danger)
            {
                var dangerBrush = new SolidColorBrush(ThemeBrushColor("SystemFillColorCriticalBrush", Color.FromArgb(255, 0xC4, 0x2B, 0x1C)));
                item.Foreground = dangerBrush;
                icon.Foreground = dangerBrush;
            }
            if (automationId is not null)
                AutomationProperties.SetAutomationId(item, automationId);
            item.Click += async (_, _) =>
            {
                try { await action(); }
                catch (OperationCanceledException) { }
                catch (Exception error) { Notify(T("操作未完成", "Could not complete the action"), FormatActionError(error), InfoBarSeverity.Error); }
            };
            return item;
        }

        void RenderClientLists(IReadOnlyList<McpClientInfo> snapshot)
        {
            undetectedList.Children.Clear();

            var detected = snapshot.Where(c => c.IsDetected)
                .OrderBy(c => c.Status switch
                {
                    McpClientStatus.NeedsRepair => 0,
                    McpClientStatus.ConfigInvalid => 1,
                    McpClientStatus.UpdateAvailable => 2,
                    McpClientStatus.Connected => 3,
                    _ => 4
                })
                .ToArray();
            var undetected = snapshot.Where(c => !c.IsDetected).ToArray();
            var connectedCount = detected.Count(c => c.Status == McpClientStatus.Connected);
            var actionableCount = detected.Count(c => c.Status is McpClientStatus.NotConfigured or McpClientStatus.UpdateAvailable or McpClientStatus.NeedsRepair);

            if (clientSummaryMetric is not null)
            {
                clientSummaryMetric.Text = detected.Length == 0
                    ? T("未检测到", "None found")
                    : T($"{connectedCount} / {detected.Length} 已接入", $"{connectedCount} / {detected.Length} connected");
            }

            if (installAllButton is not null)
            {
                installAllButton.Visibility = actionableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
                installAllButton.IsEnabled = available && actionableCount > 0;
                installAllButton.Content = detected.Any(c => c.Status == McpClientStatus.NeedsRepair)
                    ? T($"一键处理待办 ({actionableCount})", $"Fix & connect ({actionableCount})")
                    : detected.Any(c => c.Status == McpClientStatus.NotConfigured)
                        ? T($"一键接入全部 ({actionableCount})", $"Connect all ({actionableCount})")
                        : T($"一键更新全部 ({actionableCount})", $"Update all ({actionableCount})");
            }

            var detectedStack = new StackPanel();
            if (detected.Length == 0)
            {
                detectedStack.Children.Add(new Border
                {
                    Padding = new(16, 14, 16, 14),
                    Child = Texts(
                        T("暂未检测到已安装的 AI 客户端", "No supported AI clients detected"),
                        T("可展开下方「其他支持的 AI 客户端」提前写入配置，或使用「手动配置」接入自定义客户端。",
                          "Expand Other supported AI clients below to pre-configure, or use Manual setup for custom clients."),
                        "\uE946")
                });
            }
            else
            {
                for (int i = 0; i < detected.Length; i++)
                {
                    if (i > 0)
                        detectedStack.Children.Add(Hairline(new(60, 0, 16, 0)));
                    detectedStack.Children.Add(BuildClientRow(detected[i], isFirst: i == 0, isLast: i == detected.Length - 1));
                }
            }
            detectedGroupHost.Child = detectedStack;

            for (int i = 0; i < undetected.Length; i++)
            {
                if (i > 0)
                    undetectedList.Children.Add(Hairline(new(60, 0, 16, 0)));
                undetectedList.Children.Add(BuildClientRow(undetected[i], isFirst: false, isLast: i == undetected.Length - 1));
            }

            if (otherClientsExpander is not null)
                otherClientsExpander.Visibility = undetected.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement BuildClientRow(McpClientInfo item, bool isFirst, bool isLast)
        {
            var (pillStyle, dotStyle, textStyle, pillLabel) = item.Status switch
            {
                McpClientStatus.Connected => (
                    "SettingStatusPillOk", "SettingStatusDotOk", "SettingSuccess",
                    T("已接入", "Connected")),
                McpClientStatus.NeedsRepair => (
                    "SettingStatusPillWarn", "SettingStatusDotWarn", "SettingWarning",
                    T("待修复", "Fix needed")),
                McpClientStatus.UpdateAvailable => (
                    "SettingStatusPillWarn", "SettingStatusDotWarn", "SettingWarning",
                    T("待更新", "Update")),
                McpClientStatus.ConfigInvalid => (
                    "SettingStatusPillWarn", "SettingStatusDotWarn", "SettingWarning",
                    T("配置异常", "Invalid")),
                McpClientStatus.NotConfigured => (
                    "SettingInset", "SettingStatusDotMuted", "SettingCaption",
                    T("未接入", "Ready")),
                _ => (
                    "SettingInset", "SettingStatusDotMuted", "SettingCaption",
                    T("未检测到", "Not found"))
            };

            // Axis 2 Line 1: Clean client name (no floating badge that shifts horizontally)
            var cleanTitle = item.Id switch
            {
                McpClientId.Dsh => "DSH",
                McpClientId.Codex => "Codex CLI",
                _ => item.DisplayName
            };
            var nameLabel = Label(cleanTitle);
            nameLabel.FontWeight = FontWeights.SemiBold;
            nameLabel.MaxLines = 1;
            nameLabel.TextWrapping = TextWrapping.NoWrap;
            nameLabel.TextTrimming = TextTrimming.CharacterEllipsis;

            // Axis 2 Line 2: Unified capability prefix + uniform Windows path with middle/end ellipsis
            var capPrefix = item.SupportsSidebar
                ? item.ConfiguredVersion is { Length: > 0 } ver
                    ? T($"侧边栏 + 技能 · v{ver}", $"Sidebar + skill · v{ver}")
                    : T("侧边栏 + 技能", "Sidebar + skill")
                : item.Id == McpClientId.Dsh
                    ? T("DeepSeek Harness · 独立小窗", "DeepSeek Harness · Window")
                    : T("独立小窗", "Window");
            var prefixLabel = Label(capPrefix + " · ", "SettingCaption");
            prefixLabel.FontSize = 11.5;
            prefixLabel.MaxLines = 1;
            prefixLabel.TextWrapping = TextWrapping.NoWrap;

            var compactPath = CompactUserPath(item.ConfigPath);
            var pathLabel = Label(compactPath, "SettingCaption");
            pathLabel.FontFamily = new FontFamily("Consolas");
            pathLabel.FontSize = 11;
            pathLabel.Opacity = 0.88;
            pathLabel.MaxLines = 1;
            pathLabel.TextWrapping = TextWrapping.NoWrap;
            pathLabel.TextTrimming = TextTrimming.CharacterEllipsis;

            var subGrid = new Grid();
            subGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            subGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            Place(subGrid, prefixLabel, 0);
            Place(subGrid, pathLabel, 1);

            var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(nameLabel);
            titleStack.Children.Add(subGrid);
            ToolTipService.SetToolTip(titleStack, $"{item.DisplayName}\n{item.ConfigPath}");

            // Axis 3: Fixed 84x23 status pill column
            var dot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new(3),
                Style = LocalStyle(dotStyle), VerticalAlignment = VerticalAlignment.Center
            };
            var badgeText = Label(pillLabel, textStyle);
            badgeText.FontSize = 11;
            badgeText.FontWeight = FontWeights.SemiBold;
            badgeText.TextWrapping = TextWrapping.NoWrap;
            var statusInner = Horizontal(5, dot, badgeText);
            statusInner.HorizontalAlignment = HorizontalAlignment.Center;
            var statusPill = new Border
            {
                Width = 84, Height = 23, CornerRadius = new(11.5),
                BorderThickness = new(1), Padding = new(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Style = LocalStyle(pillStyle),
                Child = statusInner
            };
            AutomationProperties.SetAutomationId(statusPill, $"Settings.Ai.Status.{item.Id}");

            // Axis 4: Strict 2-slot action column [Fixed-width Primary Button + 31x31 More Menu]
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            double primaryWidth = T("中", "en") == "en" ? 86 : 84;
            Button primaryBtn;
            if (item.Status == McpClientStatus.ConfigInvalid)
            {
                primaryBtn = ActionButton(T("查看目录", "Open dir"), () => OpenClientConfigFolderAsync(item.ConfigPath));
            }
            else
            {
                var installLabel = item.Status switch
                {
                    McpClientStatus.NeedsRepair => T("一键修复", "Fix now"),
                    McpClientStatus.Connected => T("重新同步", "Resync"),
                    McpClientStatus.UpdateAvailable => T("立即更新", "Update"),
                    _ => T("一键接入", "Connect")
                };
                primaryBtn = ActionButton(installLabel, async () =>
                {
                    var result = await Task.Run(() => integrator.InstallOrUpdate(item.Id));
                    await RefreshClientsAsync();
                    var tip = item.Id == McpClientId.Dsh
                        ? T("已按 - insert: 补丁语法写入 cordis.patch.yml 并备份原文件。重启 DSH 后说「用纸鸢打开工作台」即可拉起小窗。",
                            "Wrote '- insert:' patch entry to cordis.patch.yml with backup. Restart DSH and ask FileKite to open the workbench.")
                        : item.SupportsSidebar
                            ? T("已同步最新侧边栏插件与顾问技能。重载插件或新开对话说「用纸鸢打开工作台」即可使用。",
                                "Installed the latest sidebar plugin and advisor skill. Reload or open a new chat to use it.")
                            : T("已写入用户级配置并备份原文件。新开对话说「用纸鸢打开工作台」即可唤起小窗。",
                                "Merged user config with a backup. Open a new chat and ask FileKite to open the workbench.");
                    Notify(item.Status == McpClientStatus.NeedsRepair
                        ? T($"已修复 {result.Client.DisplayName}", $"Repaired {result.Client.DisplayName}")
                        : T($"已接入 {result.Client.DisplayName}", $"Connected {result.Client.DisplayName}"),
                        tip, InfoBarSeverity.Success);
                }, canExecute: () => available);
                if (item.Status == McpClientStatus.NeedsRepair)
                    primaryBtn.Style = LocalStyle("SettingWarnPrimaryButton");
                else if (item.Status is McpClientStatus.NotConfigured or McpClientStatus.NotInstalled or McpClientStatus.UpdateAvailable)
                    primaryBtn.Style = LocalStyle("SettingPrimaryButton");
            }
            primaryBtn.Width = primaryWidth;
            primaryBtn.Height = 31;
            primaryBtn.MinWidth = primaryWidth;
            primaryBtn.Padding = new(8, 0, 8, 0);
            primaryBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetAutomationId(primaryBtn, $"Settings.Ai.Install.{item.Id}");
            actions.Children.Add(primaryBtn);

            var moreMenu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
            moreMenu.Items.Add(BuildClientMenuItem(
                T("打开配置所在目录", "Open config folder"),
                "\uE838",
                () => OpenClientConfigFolderAsync(item.ConfigPath),
                $"Settings.Ai.Open.{item.Id}"));

            if (item.Id == McpClientId.Dsh)
            {
                moreMenu.Items.Add(BuildClientMenuItem(
                    T("选择自定义配置文件…", "Pick custom cordis.yml…"),
                    "\uE8E5",
                    async () =>
                    {
                        var picker = new FileOpenPicker();
                        picker.FileTypeFilter.Add(".yml");
                        picker.FileTypeFilter.Add(".yaml");
                        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
                        if (await picker.PickSingleFileAsync() is not { } selected) return;
                        var result = await Task.Run(() => integrator.InstallDshYaml(selected.Path));
                        await RefreshClientsAsync();
                        Notify(T("已写入 DSH 配置", "Updated DSH configuration"),
                            T($"已按 - insert: 补丁语法{(result.ReplacedExisting ? "更新" : "添加")} mcp-filekite 到 {Path.GetFileName(result.ConfigPath)}（已备份原文件）。",
                              $"{(result.ReplacedExisting ? "Updated" : "Added")} mcp-filekite with '- insert:' patch syntax in {Path.GetFileName(result.ConfigPath)}."),
                            InfoBarSeverity.Success);
                    },
                    "Settings.Ai.Pick.Dsh"));
            }

            if (available)
            {
                moreMenu.Items.Add(BuildClientMenuItem(
                    T("复制接入配置片段", "Copy config snippet"),
                    "\uE8C8",
                    () =>
                    {
                        var package = new DataPackage();
                        package.SetText(ClientSnippet(executable, item.Id));
                        Clipboard.SetContent(package);
                        Notify(T("已复制配置片段", "Copied config snippet"),
                            T($"已复制 {cleanTitle} 的纸鸢 MCP 接入配置。", $"Copied FileKite MCP snippet for {cleanTitle}."),
                            InfoBarSeverity.Success);
                        return Task.CompletedTask;
                    },
                    $"Settings.Ai.CopySnippet.{item.Id}"));
            }

            if (item.Status is McpClientStatus.Connected or McpClientStatus.UpdateAvailable or McpClientStatus.NeedsRepair)
            {
                moreMenu.Items.Add(new MenuFlyoutSeparator());
                moreMenu.Items.Add(BuildClientMenuItem(
                    T("移除纸鸢接入", "Remove FileKite"),
                    "\uE74D",
                    async () =>
                    {
                        var result = await Task.Run(() => integrator.Remove(item.Id));
                        await RefreshClientsAsync();
                        Notify(T($"已移除 {result.Client.DisplayName} 接入", $"Removed {result.Client.DisplayName}"),
                            T("仅移除了纸鸢条目，其他配置已完整保留。", "Removed only FileKite; all other settings were preserved."),
                            InfoBarSeverity.Informational);
                    },
                    $"Settings.Ai.Remove.{item.Id}",
                    danger: true));
            }

            var moreBtn = new Button
            {
                Content = Icon("\uE712", 13.5),
                Style = LocalStyle("SettingButton"),
                Width = 31, Height = 31, MinWidth = 31, Padding = new(0),
                VerticalAlignment = VerticalAlignment.Center,
                Flyout = moreMenu
            };
            NameControl(moreBtn, T($"{cleanTitle} 更多操作", $"More actions for {cleanTitle}"), $"Settings.Ai.More.{item.Id}");
            actions.Children.Add(moreBtn);

            // Strict 4-Axis Grid: 16px pad + 32px icon + 12px gap = x=60px text & divider axis
            var rowGrid = new Grid { ColumnSpacing = 12 };
            rowGrid.ColumnDefinitions.Add(new() { Width = new(32) });
            rowGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new() { Width = new(86) });
            rowGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Place(rowGrid, TintedIconBadge(
                item.Status == McpClientStatus.NeedsRepair ? "\uE7BA" : ClientGlyph(item.Id),
                item.Status == McpClientStatus.NeedsRepair ? "SystemFillColorCautionBrush" : ClientBadgeBrush(item.Id),
                32, 14.5), 0);
            Place(rowGrid, titleStack, 1);
            Place(rowGrid, statusPill, 2);
            Place(rowGrid, actions, 3);

            var rowContent = new StackPanel { Spacing = 8 };
            rowContent.Children.Add(rowGrid);

            if (item.Status is McpClientStatus.NeedsRepair or McpClientStatus.ConfigInvalid)
            {
                var warnMessage = item.Status == McpClientStatus.NeedsRepair
                    ? T("检测到旧版裸写配置缺少 - insert: 包裹，DSH 会静默跳过启动服务",
                        "Legacy entry lacks '- insert:' wrapper, so DSH silently skips launching FileKite")
                    : T($"配置解析失败（{item.ErrorDetail ?? "语法错误"}），未做修改",
                        $"Could not parse config ({item.ErrorDetail ?? "syntax error"}); untouched");
                var warnText = Label(warnMessage, "SettingWarning");
                warnText.FontSize = 11.5;
                var backupHint = Label(T("自动备份原文件", "Auto backup"), "SettingWarning");
                backupHint.FontSize = 11;
                backupHint.FontWeight = FontWeights.SemiBold;
                backupHint.HorizontalAlignment = HorizontalAlignment.Right;

                var bannerGrid = new Grid { ColumnSpacing = 8 };
                bannerGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                bannerGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                Place(bannerGrid, warnText, 0);
                if (item.Status == McpClientStatus.NeedsRepair)
                    Place(bannerGrid, backupHint, 1);

                rowContent.Children.Add(new Border
                {
                    Style = LocalStyle("SettingWarnBanner"),
                    Margin = new(44, 0, 0, 0),
                    Child = bannerGrid
                });
            }

            var innerRow = new Border
            {
                Padding = new(16, 10, 16, 10),
                MinHeight = 56,
                Child = rowContent
            };

            if (item.Status != McpClientStatus.NeedsRepair)
            {
                AutomationProperties.SetAutomationId(innerRow, $"Settings.Ai.Card.{item.Id}");
                return innerRow;
            }

            // Overlay 3px warning accent bar without shifting innerRow padding by 3px
            innerRow.Style = LocalStyle("SettingWarnRow");
            innerRow.CornerRadius = new(isFirst ? 11 : 0, isFirst ? 11 : 0, isLast ? 11 : 0, isLast ? 11 : 0);
            var warnAccentBar = new Border
            {
                Width = 3,
                CornerRadius = new(0, 2, 2, 0),
                Margin = new(0, 8, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = (Brush)Resources["SettingsWarnAccentBrush"],
                IsHitTestVisible = false
            };
            var warnContainer = new Grid();
            warnContainer.Children.Add(innerRow);
            warnContainer.Children.Add(warnAccentBar);
            AutomationProperties.SetAutomationId(warnContainer, $"Settings.Ai.Card.{item.Id}");
            return warnContainer;
        }

        // Section 1: Auto-detected clients in a single refined BentoGroup
        AddSection("本机已检测到的 AI 客户端", "Detected local AI clients",
            "一键接入 重新同步 一键修复 立即更新 已接入 未接入 待修复 待更新 自动检测 DSH DeepSeek Harness Antigravity Codex CLI Claude Code Trae WorkBuddy Gemini CLI Cursor Windsurf VS Code Claude Desktop",
            cards =>
        {
            cards.Children.Add(detectedGroupHost);
        }, () =>
        {
            installAllButton = ActionButton(T("一键接入全部", "Connect all"), async () =>
            {
                var updated = await Task.Run(integrator.InstallOrUpdateDetected);
                await RefreshClientsAsync();
                if (updated.Count > 0)
                {
                    var names = string.Join("、", updated.Select(r => r.Client.DisplayName));
                    Notify(T($"已完成 {updated.Count} 个客户端同步", $"Updated {updated.Count} client(s)"),
                        T($"已处理：{names}。新开对话说「{testPrompt}」即可使用。",
                          $"Updated: {names}. Start a new chat and say \"{testPrompt}\"."),
                        InfoBarSeverity.Success);
                }
            }, canExecute: () => available);
            installAllButton.Style = LocalStyle("SettingPrimaryButton");
            installAllButton.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(installAllButton, "Settings.Ai.InstallAll");

            var refreshBtn = ActionButton(T("重新检测", "Rescan"), RefreshClientsAsync);
            AutomationProperties.SetAutomationId(refreshBtn, "Settings.Ai.RefreshClients");

            return Horizontal(6, installAllButton, refreshBtn);
        });

        // Section 2: Unified Sync, Other Clients, Manual Templates, Diagnostics & Safety
        AddSection("同步、手动配置与安全", "Sync, manual setup & safety",
            "自动同步 手动配置 复制 JSON 命令 DSH insert 诊断 能不能删 风险 取证 工具 清单 隐私 回收站 inspect recycle sidebar prompt skill",
            cards =>
        {
            string[] clients = ["Antigravity", "Codex CLI", "Claude Code", "DSH", "Cursor", "VS Code", T("通用 stdio JSON", "Generic stdio JSON")];
            var selector = new SelectionDropDown
            {
                Style = LocalStyle("SettingDropDownStyle"), Width = 164,
                ItemsSource = clients.Select((client, i) => new SelectionOption(i, client)).ToArray()
            };
            AutomationProperties.SetName(selector, T("选择智能体客户端", "Select agent client"));
            AutomationProperties.SetAutomationId(selector, "Settings.Ai.Client");
            string Config() => McpConfig(executable, clients[selector.SelectedValue]);
            var copy = McpCopyButton(T("复制接入配置", "Copy client setup"), Config, available);
            copy.Style = LocalStyle("SettingPrimaryButton");
            AutomationProperties.SetAutomationId(copy, "Settings.Ai.CopyMcp");
            var manualFormats = Flow(6);
            manualFormats.Children.Add(selector);
            manualFormats.Children.Add(copy);
            manualFormats.Children.Add(McpCopyButton(T("复制路径", "Copy path"), () => executable, available));

            var previewCode = new TextBlock
            {
                Text = Config(), FontFamily = new FontFamily("Consolas"), FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Style = LocalStyle("SettingCaption")
            };
            AutomationProperties.SetAutomationId(previewCode, "Settings.Ai.ConfigPreview");
            selector.RegisterPropertyChangedCallback(SelectionDropDown.SelectedValueProperty, (_, _) => previewCode.Text = Config());
            var previewBox = new Border
            {
                Style = LocalStyle("SettingInset"),
                BorderThickness = new(1), CornerRadius = new(10),
                Padding = new(12, 9, 12, 9),
                Child = previewCode
            };
            var previewTitle = T("查看接入配置", "Preview client setup");
            var previewDisclosure = Disclosure(previewTitle, Texts(previewTitle,
                T("自动指向当前目录的 FileKite.McpServer.exe 与共享索引资料目录",
                  "Targets this installation's FileKite.McpServer.exe and local profile directory"), "\uE943"),
                previewBox, expanded: false);

            var manualBody = new StackPanel { Spacing = 10 };
            manualBody.Children.Add(Pair(Texts(
                T("按客户端格式复制", "Copy by client format"),
                T("适合自定义路径、远程环境或未在上方列出的 MCP 客户端。",
                  "For custom paths, scripts, or other stdio MCP clients.")),
                manualFormats, 400));
            manualBody.Children.Add(previewDisclosure);

            var otherTitle = T("其他支持的 AI 客户端", "Other supported AI clients");
            otherClientsExpander = Disclosure(otherTitle, Texts(otherTitle,
                T("未在本机检测到的客户端，可展开提前写入配置或自定义接入",
                  "Clients not detected on this PC; expand to pre-configure"), "\uE71D"),
                undetectedList, expanded: false, inline: true, flushContent: true);
            AutomationProperties.SetAutomationId(otherClientsExpander, "Settings.Ai.OtherClients");

            var manualTitle = T("手动配置模板（含 DSH insert 补丁）", "Manual setup templates (incl. DSH insert patch)");
            var manualExpander = Disclosure(manualTitle, Texts(manualTitle,
                T("展开复制 JSON、PowerShell 命令或 DSH cordis.patch.yml 补丁片段",
                  "Expand to copy JSON, CLI commands, or DSH cordis.patch.yml snippets"), "\uE756"),
                manualBody, expanded: false, inline: true);
            AutomationProperties.SetAutomationId(manualExpander, "Settings.Ai.ManualSetup");

            var copyInstructions = McpCopyButton(T("复制 AI 调用指令", "Copy AI instructions"), () => instructions);
            AutomationProperties.SetAutomationId(copyInstructions, "Settings.Ai.CopyInstructions");

            var guideBody = new StackPanel { Spacing = 8 };
            guideBody.Children.Add(new Border
            {
                Style = LocalStyle("SettingInset"),
                BorderThickness = new(1), CornerRadius = new(10),
                Padding = new(12, 9, 12, 9),
                Child = new TextBlock
                {
                    Text = instructions, FontSize = 12,
                    TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                    Style = LocalStyle("SettingCaption")
                }
            });

            var toolsList = new StackPanel { Spacing = 4 };
            foreach (var (name, desc) in new[]
            {
                ("open_filekite_sidebar", T("在侧边栏或独立小窗定位五个工作台模块", "Open a workbench module in the sidebar or companion window")),
                ("filekite_list_volumes", T("读取本地磁盘容量与共享索引就绪状态", "List local volume usage and shared index readiness")),
                ("filekite_space_browse", T("按目录或大文件排行查看空间占用", "Browse directory sizes and largest files")),
                ("filekite_search", T("复用共享索引毫秒级检索全盘文件与目录", "Search indexed files and folders with syntax and pinyin")),
                ("filekite_inspect_path", T("采集体积、时效、软件归属、进程占用与子项结构", "Collect size, timestamps, software owner, locks, and structure")),
                ("filekite_get_pending_selection", T("找回小窗提交的指令与证据", "Recover a command and its evidence from the companion window")),
                ("filekite_staging", T("查询、加入、移出或清空暂存引用", "List, add, remove, or clear staged references")),
                ("filekite_batch_preview", T("预览改名、转换或整理的逐项差异", "Preview rename, conversion, or copy changes")),
                ("filekite_batch_execute", T("确认后执行指定方案", "Execute the approved plan")),
                ("filekite_batch_undo", T("复核并撤销最近一批", "Review and undo the last batch")),
                ("filekite_batch_status", T("读取当前方案与撤销状态", "Read the current plan and undo status")),
                ("filekite_cleanup_scan", T("查重、核对软件残留或查看占用进程", "Scan duplicates, application residue, or lock owners")),
                ("filekite_unlock", T("核对进程并确认请求关闭", "Review processes and confirm a close request")),
                ("filekite_quicklook", T("读取选中文件的快速预览", "Preview a selected file")),
                ("filekite_space_growth", T("查看空间增长与历史基线", "Review space growth and historical baselines")),
                ("filekite_folder_migrate", T("预检、确认或迁回文件夹", "Review, approve, or restore a folder migration")),
                ("filekite_clean_residue", T("核对并清理已确认的软件残留", "Review and clean confirmed application residue")),
                ("filekite_shred_paths", T("预检并确认不可逆的文件粉碎", "Preview and confirm irreversible file shredding")),
                ("filekite_cancel_review", T("取消当前连接的待确认操作", "Cancel a pending review for this connection")),
                ("filekite_recycle_paths", T("经用户确认后仅移入回收站，并遵守系统路径保护", "Move confirmed paths to the Recycle Bin with safety checks"))
            })
            {
                var line = new Grid { ColumnSpacing = 10 };
                line.ColumnDefinitions.Add(new() { Width = new(210) });
                line.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                var toolName = Label(name, "SettingLabel");
                toolName.FontFamily = new FontFamily("Consolas");
                toolName.FontSize = 11.5;
                var toolDesc = Label(desc, "SettingCaption");
                Place(line, toolName);
                Place(line, toolDesc, 1);
                toolsList.Children.Add(line);
            }
            guideBody.Children.Add(toolsList);

            var guideTitle = T($"内置工作台工具清单（{toolsList.Children.Count} 项）", $"Built-in workbench tools ({toolsList.Children.Count})");
            var toolsExpander = Disclosure(guideTitle, Texts(guideTitle,
                T("查看空间、搜索、暂存、批处理、诊断与安全清理 MCP 工具说明",
                  "Inspect the MCP tools for space, search, staging, batch, diagnostics, and cleanup"), "\uE90F"),
                guideBody, expanded: false, inline: true);

            cards.Children.Add(BentoGroup(g =>
            {
                g.SwitchRow(
                    T("程序移动或升级时自动同步已接入客户端", "Auto-sync connected clients on move or update"),
                    s => s.AutoSyncAiClients,
                    (s, v) => s with { AutoSyncAiClients = v },
                    T("便携目录变动后后台静默刷新服务路径，不触碰未接入项。",
                      "Silently refreshes server paths in already-connected clients after moving or updating FileKite."),
                    "\uE895");
                g.AddInlineElement(otherClientsExpander, dividerLeft: 60);
                g.AddInlineElement(manualExpander, dividerLeft: 60);
                g.Row(T("AI 文件诊断指令", "AI file diagnostic instructions"), copyInstructions,
                    T("可粘贴到自定义智能体提示词中，约束其先取证再建议删除、所有修改先预览后确认。",
                      "Paste into custom agent prompts to enforce evidence-first diagnostics and preview-before-action."), "\uE8F2");
                g.AddInlineElement(toolsExpander, dividerLeft: 60);
                g.Row(T("本地隐私与安全边界", "Local privacy & safety guardrails"),
                    desc: T("智能体仅收到所选路径、指令与取证摘要；查重与转换均在本地执行，批处理、回收与解锁均需二次确认。",
                        "Agents receive only selected paths, commands, and evidence. Scans and conversions stay local; mutations require explicit approval."),
                    glyph: "\uE72E");
            }));

            initialClientRefresh = RefreshClientsAsync;
        });
    }

    private Grid BuildMetricCell(string label, TextBlock valueBlock)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var cap = Label(label, "SettingCaption");
        cap.FontSize = 11.5;
        valueBlock.HorizontalAlignment = HorizontalAlignment.Right;
        Place(grid, cap, 0);
        Place(grid, valueBlock, 1);
        return grid;
    }

    private static string CompactUserPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "";
        var normalized = fullPath.Replace('/', '\\');
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData) && normalized.StartsWith(appData, StringComparison.OrdinalIgnoreCase))
            return "%APPDATA%" + normalized[appData.Length..];
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData) && normalized.StartsWith(localAppData, StringComparison.OrdinalIgnoreCase))
            return "%LOCALAPPDATA%" + normalized[localAppData.Length..];
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile) && normalized.StartsWith(profile, StringComparison.OrdinalIgnoreCase))
            return "~" + normalized[profile.Length..];
        return normalized;
    }

    private static string ClientSnippet(string exe, McpClientId id) => id switch
    {
        McpClientId.Dsh => McpConfig(exe, "DSH"),
        McpClientId.Codex => McpConfig(exe, "Codex CLI"),
        McpClientId.ClaudeCode => McpConfig(exe, "Claude Code"),
        McpClientId.VsCode => McpConfig(exe, "VS Code"),
        _ => McpConfig(exe, "Generic")
    };

    private Button AiIconButton(string glyph, string tooltip, Func<Task> action)
    {
        var icon = Icon(glyph, 13.5);
        var button = new Button
        {
            Content = icon,
            Style = LocalStyle("SettingButton"),
            Width = 31, Height = 31, Padding = new(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        NameControl(button, tooltip);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { Notify(T("操作未完成", "Could not complete the action"), FormatActionError(error), InfoBarSeverity.Error); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static string ClientBadgeBrush(McpClientId id) => id switch
    {
        McpClientId.Antigravity => "WorkspaceAccentBrush",
        McpClientId.Dsh or McpClientId.Codex or McpClientId.ClaudeCode or McpClientId.GeminiCli => "WorkspaceCategoryDocumentBrush",
        McpClientId.Trae or McpClientId.WorkBuddy or McpClientId.Cursor or McpClientId.Windsurf or McpClientId.VsCode => "WorkspaceCategoryMediaBrush",
        McpClientId.ClaudeDesktop => "WorkspaceCategoryFolderBrush",
        _ => "WorkspaceAccentBrush"
    };

    private static string ClientGlyph(McpClientId id) => id switch
    {
        McpClientId.Antigravity => "\uE99A",
        McpClientId.Dsh or McpClientId.Codex or McpClientId.ClaudeCode or McpClientId.GeminiCli => "\uE756",
        McpClientId.Trae or McpClientId.WorkBuddy or McpClientId.Cursor or McpClientId.Windsurf or McpClientId.VsCode => "\uE943",
        McpClientId.ClaudeDesktop => "\uE8BD",
        _ => "\uE99A"
    };

    private Button McpCopyButton(string label, Func<string> getText, bool enabled = true)
    {
        Button button = null!;
        button = ActionButton(label, () =>
        {
            var package = new DataPackage();
            package.SetText(getText());
            Clipboard.SetContent(package);
            Controls.WorkspaceMotion.FlashCopied(button);
            return Task.CompletedTask;
        }, canExecute: () => enabled);
        return button;
    }

    private static string McpConfig(string exe, string client)
    {
        string[] args = ["--profile", App.ProfileDirectory];
        static string Quote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
        if (client is "Codex CLI" or "Claude Code")
        {
            var command = client == "Codex CLI" ? "codex mcp add filekite" : "claude mcp add --scope user --transport stdio filekite";
            return $"{command} -- {Quote(exe)} --profile {Quote(App.ProfileDirectory)}";
        }
        var json = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        if (client == "DSH")
            return McpClientIntegrator.BuildDshPatchSnippet(exe, App.ProfileDirectory);
        object config = client == "VS Code"
            ? new { servers = new { filekite = new { type = "stdio", command = exe, args } } }
            : new { mcpServers = new { filekite = new { command = exe, args } } };
        return JsonSerializer.Serialize(config, json);
    }

    private void BuildLocalLlmSection(McpClientIntegrator integrator, bool serverAvailable)
    {
        AddSection("本地离线模型（Ollama）", "Local offline model (Ollama)",
            "本地模型 离线 Ollama OpenAI LM Studio llama.cpp 工作台 local llm offline model workbench",
            cards =>
        {
            var urlBox = new TextBox
            {
                MinWidth = 220,
                PlaceholderText = LocalLlmSettings.DefaultOllamaUrl
            };
            AutomationProperties.SetAutomationId(urlBox, "Settings.Ai.LocalLlm.BaseUrl");

            var modelBox = new ComboBox
            {
                IsEditable = true,
                MinWidth = 220,
                PlaceholderText = T("例如 qwen3:8b", "e.g. qwen3:8b")
            };
            AutomationProperties.SetAutomationId(modelBox, "Settings.Ai.LocalLlm.Model");

            var statusText = Label(
                T("写操作与删除操作强制走预检确认，模型无法绕过人工审批。",
                  "All write and delete actions force preview confirmation; local models cannot bypass approval."),
                "SettingCaption");

            async Task CommitUrlAsync()
            {
                if (applying) return;
                var current = App.Preferences.Current.LocalLlm;
                var defaultUrl = current.Provider == LocalLlmProvider.Ollama
                    ? LocalLlmSettings.DefaultOllamaUrl
                    : LocalLlmSettings.DefaultOpenAiUrl;
                var normalized = LocalLlmSettings.NormalizeBaseUrl(urlBox.Text, defaultUrl);
                if (!string.Equals(normalized, current.BaseUrl, StringComparison.Ordinal))
                    await Save(s => s with { LocalLlm = s.LocalLlm with { BaseUrl = normalized } });
            }

            async Task CommitModelAsync(string? raw)
            {
                if (applying) return;
                var trimmed = (raw ?? "").Trim();
                if (!string.Equals(trimmed, App.Preferences.Current.LocalLlm.Model, StringComparison.Ordinal))
                    await Save(s => s with { LocalLlm = s.LocalLlm with { Model = trimmed } });
            }

            urlBox.LostFocus += async (_, _) => await CommitUrlAsync();
            modelBox.LostFocus += async (_, _) => await CommitModelAsync(modelBox.Text);
            modelBox.SelectionChanged += async (_, _) =>
            {
                if (modelBox.SelectedItem is string selected)
                    await CommitModelAsync(selected);
            };

            async Task ProbeAndPopulateAsync(bool notifyUser)
            {
                await CommitUrlAsync();
                var cfg = App.Preferences.Current.LocalLlm;
                statusText.Style = LocalStyle("SettingCaption");
                statusText.Text = T("正在检测本地模型服务…", "Checking local model service…");
                using var client = new LocalLlmClient();
                var probe = await client.ProbeAsync(cfg);
                if (!opened) return;
                if (probe.Success)
                {
                    var prevModel = App.Preferences.Current.LocalLlm.Model;
                    applying = true;
                    try
                    {
                        modelBox.Items.Clear();
                        foreach (var m in probe.Models) modelBox.Items.Add(m.Name);
                        if (!string.IsNullOrWhiteSpace(prevModel)) modelBox.Text = prevModel;
                        else if (probe.Models.Count > 0) modelBox.Text = probe.Models[0].Name;
                    }
                    finally { applying = false; }

                    if (string.IsNullOrWhiteSpace(prevModel) && probe.Models.Count > 0)
                        await CommitModelAsync(probe.Models[0].Name);

                    var ver = string.IsNullOrWhiteSpace(probe.ServerVersion) ? "" : $" v{probe.ServerVersion}";
                    statusText.Style = LocalStyle("SettingSuccess");
                    statusText.Text = T(
                        $"已连接{ver} · 检测到 {probe.Models.Count} 个模型（{probe.ElapsedMs} ms）",
                        $"Connected{ver} · {probe.Models.Count} model(s) found ({probe.ElapsedMs} ms)");
                    if (notifyUser)
                    {
                        Notify(T("本地模型连接正常", "Local model connected"),
                            statusText.Text, InfoBarSeverity.Success);
                    }
                }
                else
                {
                    var host = Uri.TryCreate(cfg.BaseUrl, UriKind.Absolute, out var uri) ? uri.Authority : cfg.BaseUrl;
                    var detail = probe.ErrorKind switch
                    {
                        LocalLlmProbeError.ConnectionRefused when cfg.Provider == LocalLlmProvider.Ollama =>
                            T($"未检测到本机 Ollama 服务（{host}），请先安装并启动 Ollama 后重试。",
                              $"Ollama service was not detected at {host}. Install and start Ollama, then try again."),
                        LocalLlmProbeError.ConnectionRefused =>
                            T($"无法连接到本地模型服务（{host}），请确认服务已启动且地址正确。",
                              $"Could not connect to the local model server at {host}. Check that it is running and the URL is correct."),
                        LocalLlmProbeError.Timeout =>
                            T("连接超时，请确认本地模型服务已启动。", "Connection timed out. Make sure the local model service is running."),
                        LocalLlmProbeError.HostNotFound =>
                            T($"无法解析服务地址（{host}），请检查 URL 拼写。", $"Could not resolve server host ({host}). Check the URL."),
                        _ => probe.Error ?? T("请确认 Ollama 服务已运行且地址正确。", "Check that Ollama is running and the URL is correct.")
                    };
                    statusText.Style = LocalStyle("SettingWarning");
                    statusText.Text = detail;
                    if (notifyUser)
                    {
                        Notify(T("本地模型连接失败", "Local model connection failed"),
                            detail,
                            InfoBarSeverity.Warning);
                    }
                }
            }

            var testBtn = ActionButton(T("测试连通", "Test"), () => ProbeAndPopulateAsync(notifyUser: true));
            AutomationProperties.SetAutomationId(testBtn, "Settings.Ai.LocalLlm.Test");

            var refreshBtn = ActionButton(T("刷新模型", "Refresh"), () => ProbeAndPopulateAsync(notifyUser: false));
            AutomationProperties.SetAutomationId(refreshBtn, "Settings.Ai.LocalLlm.Refresh");

            var openLocalBtn = ActionButton(T("打开本地工作台", "Open local workbench"), () =>
            {
                var launch = integrator.LaunchLocalWorkbench();
                if (launch.Success)
                {
                    Notify(T("已打开本地离线 AI 工作台", "Local AI workbench opened"),
                        T("已启动独立本地工作台，所有文件操作均保留预检与人工确认。",
                          "Started the standalone local workbench with preview confirmation enabled."),
                        InfoBarSeverity.Success);
                }
                else
                {
                    Notify(T("打开本地工作台失败", "Could not open local workbench"),
                        launch.Error ?? T("请检查服务程序与 WebView2 环境。", "Check the server executable and WebView2 runtime."),
                        InfoBarSeverity.Error);
                }
                return Task.CompletedTask;
            }, canExecute: () => serverAvailable);
            openLocalBtn.Style = LocalStyle("SettingPrimaryButton");
            AutomationProperties.SetAutomationId(openLocalBtn, "Settings.Ai.LocalLlm.OpenWorkbench");

            Bind(s =>
            {
                urlBox.Text = s.LocalLlm.BaseUrl;
                modelBox.Text = s.LocalLlm.Model;
            });

            cards.Children.Add(BentoGroup(g =>
            {
                g.SwitchRow(
                    T("启用本地离线模型工作台", "Enable local offline model workbench"),
                    s => s.LocalLlm.Enabled,
                    (s, v) => s with { LocalLlm = s.LocalLlm with { Enabled = v } },
                    T("开启后可不依赖外部客户端，直接用本机 Ollama 驱动纸鸢工作台；关闭时零后台开销。",
                      "Run the FileKite workbench directly with local Ollama without external MCP clients; zero overhead when off."),
                    "\uE99A");
                var providerRow = g.ChoiceRow(
                    T("接口类型", "Provider"),
                    s => s.LocalLlm.Provider,
                    (s, v) =>
                    {
                        var nextUrl = s.LocalLlm.BaseUrl;
                        if (v == LocalLlmProvider.OpenAiCompatible && nextUrl == LocalLlmSettings.DefaultOllamaUrl)
                            nextUrl = LocalLlmSettings.DefaultOpenAiUrl;
                        else if (v == LocalLlmProvider.Ollama && nextUrl == LocalLlmSettings.DefaultOpenAiUrl)
                            nextUrl = LocalLlmSettings.DefaultOllamaUrl;
                        return s with { LocalLlm = s.LocalLlm with { Provider = v, BaseUrl = nextUrl } };
                    },
                    [
                        (LocalLlmProvider.Ollama, T("Ollama 本地服务（推荐）", "Ollama local server (Recommended)")),
                        (LocalLlmProvider.OpenAiCompatible, T("OpenAI 兼容接口（LM Studio / llama.cpp）", "OpenAI-compatible (LM Studio / llama.cpp)"))
                    ],
                    T("本地回环地址自动绕过系统代理，避免代理规则干扰。", "Loopback addresses bypass system proxies automatically."),
                    "\uE774");
                var urlRow = g.Row(
                    T("服务地址", "Base URL"),
                    Horizontal(8, urlBox, testBtn),
                    T("默认 http://127.0.0.1:11434，数据仅在本机流转。", "Default http://127.0.0.1:11434; data stays on this PC."),
                    "\uE968");
                var modelRow = g.Row(
                    T("默认模型", "Default model"),
                    Horizontal(8, modelBox, refreshBtn),
                    T("建议选择支持工具调用（Tool Calling）的 7B–14B 模型，如 qwen3:8b。", "Recommended: 7B-14B model with Tool Calling such as qwen3:8b."),
                    "\uE950");

                statusText.TextWrapping = TextWrapping.Wrap;
                var actionGrid = new Grid { ColumnSpacing = 12 };
                actionGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                actionGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                Grid.SetColumn(openLocalBtn, 0);
                Grid.SetColumn(statusText, 1);
                actionGrid.Children.Add(openLocalBtn);
                actionGrid.Children.Add(statusText);

                var actionRow = new Border
                {
                    Padding = new(16, 10, 16, 12),
                    Child = actionGrid
                };
                var actionDivider = g.AddInlineElement(actionRow, dividerLeft: 16);

                ShowRowWhen(providerRow, s => s.LocalLlm.Enabled);
                ShowRowWhen(urlRow, s => s.LocalLlm.Enabled);
                ShowRowWhen(modelRow, s => s.LocalLlm.Enabled);
                ShowRowWhen((actionRow, actionDivider), s => s.LocalLlm.Enabled);
            }));
        });
    }
}
