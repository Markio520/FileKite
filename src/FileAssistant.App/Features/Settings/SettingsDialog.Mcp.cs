using System.Text.Json;
using FileAssistant.App.Controls;
using FileAssistant.Infrastructure.Mcp;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    public static Func<string, string, McpClientIntegrator>? McpIntegratorFactory { get; set; }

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

        var detectedList = new StackPanel { Spacing = 6 };
        var undetectedList = new StackPanel { Spacing = 6 };
        Expander? otherClientsExpander = null;
        Button? installAllButton = null;

        // Top Service Hero Card (clean inset-badge texture matching Engines & Focus pages)
        AddSection("MCP 服务状态", "MCP service status",
            "纸鸢 AI 智能体 MCP 服务 自检 测试口令 侧边栏 工作台 sidebar agent server probe",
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
                ? T("本机 stdio 工作台服务，主程序关闭也可由 AI 按需唤起",
                    "Local stdio workbench server; agents can launch it on demand")
                : T("当前目录缺少 FileKite.McpServer.exe，请重新安装或构建完整包",
                    "FileKite.McpServer.exe is missing; reinstall or rebuild FileKite");
            var subtitle = Label(subtitleText, "SettingCaption");
            subtitle.MaxLines = 1;
            subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(subtitle, subtitleText);

            var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(Horizontal(8, Label("FileKite MCP Server", "SettingHeading"), statusPill));
            titleStack.Children.Add(subtitle);

            var selfTestBtn = ActionButton(T("自检", "Test"), async () =>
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

            var copyPromptBtn = McpCopyButton(T("复制口令", "Copy prompt"), () => testPrompt);
            AutomationProperties.SetAutomationId(copyPromptBtn, "Settings.Ai.CopyPrompt");
            ToolTipService.SetToolTip(copyPromptBtn, T($"复制测试口令：「{testPrompt}」", $"Copy test prompt: \"{testPrompt}\""));

            var openDirBtn = AiIconButton("\uE838", T("打开服务所在目录", "Open server folder"), async () =>
            {
                var dir = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory;
                var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                if (!await Launcher.LaunchFolderAsync(folder))
                    throw new IOException(T("无法打开程序目录。", "Could not open the application folder."));
            });
            AutomationProperties.SetAutomationId(openDirBtn, "Settings.Ai.OpenServerDir");

            var heroGrid = new Grid { ColumnSpacing = 12 };
            heroGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            heroGrid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            heroGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Place(heroGrid, AiIconBadge("\uE99A"), 0);
            Place(heroGrid, titleStack, 1);
            Place(heroGrid, Horizontal(6, selfTestBtn, copyPromptBtn, openDirBtn), 2);
            cards.Children.Add(Card(heroGrid, 62));
        }, showHeading: false);

        async Task RefreshClientsAsync()
        {
            var snapshot = await Task.Run(integrator.InspectAll);
            RenderClientLists(snapshot);
        }

        void RenderClientLists(IReadOnlyList<McpClientInfo> snapshot)
        {
            detectedList.Children.Clear();
            undetectedList.Children.Clear();

            var detected = snapshot.Where(c => c.IsDetected).ToArray();
            var undetected = snapshot.Where(c => !c.IsDetected).ToArray();
            var actionableCount = detected.Count(c => c.Status is McpClientStatus.NotConfigured or McpClientStatus.UpdateAvailable);

            if (installAllButton is not null)
            {
                installAllButton.Visibility = actionableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
                installAllButton.IsEnabled = available && actionableCount > 0;
                installAllButton.Content = detected.Any(c => c.Status == McpClientStatus.NotConfigured)
                    ? T($"一键接入全部 ({actionableCount})", $"Connect all ({actionableCount})")
                    : T($"一键更新全部 ({actionableCount})", $"Update all ({actionableCount})");
            }

            if (detected.Length == 0)
            {
                detectedList.Children.Add(Card(Texts(
                    T("暂未检测到已安装的 AI 客户端", "No supported AI clients detected"),
                    T("可展开下方「其他支持的 AI 客户端」提前写入配置，或使用「手动配置」接入自定义客户端。",
                      "Expand Other supported AI clients below to pre-configure, or use Manual setup for custom clients."),
                    "\uE946"), 54));
            }
            else
            {
                foreach (var item in detected)
                    detectedList.Children.Add(BuildClientCard(item));
            }

            foreach (var item in undetected)
                undetectedList.Children.Add(BuildClientCard(item));
            undetectedList.Children.Add(BuildDshCard());

            if (otherClientsExpander is not null)
                otherClientsExpander.Visibility = Visibility.Visible;
        }

        Border BuildClientCard(McpClientInfo item)
        {
            var (pillStyle, dotStyle, textStyle, pillLabel) = item.Status switch
            {
                McpClientStatus.Connected => (
                    "SettingStatusPillOk", "SettingStatusDotOk", "SettingSuccess",
                    T("已接入", "Connected")),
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

            var capText = item.SupportsSidebar
                ? item.ConfiguredVersion is { Length: > 0 } ver
                    ? T($"侧边栏 · v{ver}", $"Sidebar · v{ver}")
                    : T("侧边栏 + 技能", "Sidebar + skill")
                : T("独立小窗", "Window");
            var capLabel = Label(capText, "SettingCaption");
            capLabel.FontSize = 10.5;
            capLabel.TextWrapping = TextWrapping.NoWrap;
            var capBadge = new Border
            {
                Style = LocalStyle("SettingBuiltinBadge"),
                BorderThickness = new(1), CornerRadius = new(4),
                Padding = new(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center,
                Child = capLabel
            };

            var nameLabel = Label(item.DisplayName);
            nameLabel.FontWeight = FontWeights.SemiBold;
            nameLabel.TextWrapping = TextWrapping.NoWrap;

            var descText = item.Status switch
            {
                McpClientStatus.ConfigInvalid => T(
                    $"配置解析失败（{item.ErrorDetail ?? "语法错误"}），未做修改",
                    $"Could not parse config ({item.ErrorDetail ?? "syntax error"}); untouched"),
                McpClientStatus.UpdateAvailable => T(
                    "路径或版本已变更，点击更新即可同步",
                    "Path or version changed; click Update to sync"),
                McpClientStatus.Connected when item.SupportsSidebar => T(
                    "重载插件或新开对话，说「用纸鸢打开工作台」",
                    "Reload plugin or start a new chat to use"),
                McpClientStatus.Connected => T(
                    "新开会话，说「用纸鸢打开工作台」唤起小窗",
                    "Start a new chat and ask for the workbench"),
                _ => T(
                    "仅合并 filekite 单条目并先备份原文件",
                    "Merges only filekite with automatic backup")
            };
            var descLabel = Label(descText, item.Status == McpClientStatus.ConfigInvalid ? "SettingWarning" : "SettingCaption");
            descLabel.MaxLines = 1;
            descLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(descLabel, $"{descText}\n{item.ConfigPath}");

            var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(Horizontal(7, nameLabel, capBadge));
            titleStack.Children.Add(descLabel);

            var dot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new(3),
                Style = LocalStyle(dotStyle), VerticalAlignment = VerticalAlignment.Center
            };
            var badgeText = Label(pillLabel, textStyle);
            badgeText.FontSize = 11.5;
            badgeText.FontWeight = FontWeights.SemiBold;
            badgeText.TextWrapping = TextWrapping.NoWrap;
            var statusInner = Horizontal(5, dot, badgeText);
            statusInner.HorizontalAlignment = HorizontalAlignment.Center;
            var statusPill = new Border
            {
                Width = 84, Height = 24, CornerRadius = new(12),
                BorderThickness = new(1), Padding = new(6, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Style = LocalStyle(pillStyle),
                Child = statusInner
            };
            AutomationProperties.SetAutomationId(statusPill, $"Settings.Ai.Status.{item.Id}");

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var openConfigDirBtn = AiIconButton("\uE838",
                T($"打开配置目录：{item.ConfigPath}", $"Open config folder: {item.ConfigPath}"),
                async () =>
                {
                    var dir = Directory.Exists(item.ConfigPath)
                        ? item.ConfigPath
                        : Path.GetDirectoryName(item.ConfigPath) ?? AppContext.BaseDirectory;
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                    if (!await Launcher.LaunchFolderAsync(folder))
                        throw new IOException(T("无法打开配置目录。", "Could not open the configuration folder."));
                });
            AutomationProperties.SetAutomationId(openConfigDirBtn, $"Settings.Ai.Open.{item.Id}");

            if (item.Status == McpClientStatus.ConfigInvalid)
            {
                actions.Children.Add(openConfigDirBtn);
            }
            else
            {
                var installLabel = item.Status switch
                {
                    McpClientStatus.Connected => T("更新", "Sync"),
                    McpClientStatus.UpdateAvailable => T("一键更新", "Update"),
                    _ => T("一键接入", "Connect")
                };
                var installBtn = ActionButton(installLabel, async () =>
                {
                    var result = await Task.Run(() => integrator.InstallOrUpdate(item.Id));
                    await RefreshClientsAsync();
                    var tip = item.SupportsSidebar
                        ? T("已同步最新侧边栏插件与顾问技能。重载插件或新开对话说「用纸鸢打开工作台」即可使用。",
                            "Installed the latest sidebar plugin and advisor skill. Reload or open a new chat to use it.")
                        : T("已写入用户级配置并备份原文件。新开对话说「用纸鸢打开工作台」即可唤起小窗。",
                            "Merged user config with a backup. Open a new chat and ask FileKite to open the workbench.");
                    Notify(T($"已接入 {result.Client.DisplayName}", $"Connected {result.Client.DisplayName}"), tip, InfoBarSeverity.Success);
                }, canExecute: () => available);
                installBtn.MinWidth = item.Status == McpClientStatus.Connected ? 52 : 78;
                if (item.Status is McpClientStatus.NotConfigured or McpClientStatus.NotInstalled or McpClientStatus.UpdateAvailable)
                    installBtn.Style = LocalStyle("SettingPrimaryButton");
                AutomationProperties.SetAutomationId(installBtn, $"Settings.Ai.Install.{item.Id}");
                actions.Children.Add(installBtn);

                if (item.Status is McpClientStatus.Connected or McpClientStatus.UpdateAvailable)
                {
                    var removeBtn = ActionButton(T("移除", "Remove"), async () =>
                    {
                        var result = await Task.Run(() => integrator.Remove(item.Id));
                        await RefreshClientsAsync();
                        Notify(T($"已移除 {result.Client.DisplayName} 接入", $"Removed {result.Client.DisplayName}"),
                            T("仅移除了纸鸢条目，其他配置已完整保留。", "Removed only FileKite; all other settings were preserved."),
                            InfoBarSeverity.Informational);
                    });
                    AutomationProperties.SetAutomationId(removeBtn, $"Settings.Ai.Remove.{item.Id}");
                    actions.Children.Add(removeBtn);
                }

                if (Directory.Exists(item.ConfigPath) || File.Exists(item.ConfigPath))
                    actions.Children.Add(openConfigDirBtn);
            }

            // Strict 4-column grid matching SettingsDialog.Engines.cs vertical rhythm
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = new(86) });
            grid.ColumnDefinitions.Add(new() { Width = new(174) });
            Place(grid, AiIconBadge(ClientGlyph(item.Id)), 0);
            Place(grid, titleStack, 1);
            Place(grid, statusPill, 2);
            Place(grid, actions, 3);

            var card = Card(grid, 60);
            AutomationProperties.SetAutomationId(card, $"Settings.Ai.Card.{item.Id}");
            return card;
        }

        Border BuildDshCard()
        {
            var defaultYaml = integrator.FindDefaultDshYamlPath();
            var exists = File.Exists(defaultYaml);
            var capLabel = Label(T("独立小窗", "Window"), "SettingCaption");
            capLabel.FontSize = 10.5;
            var capBadge = new Border
            {
                Style = LocalStyle("SettingBuiltinBadge"),
                BorderThickness = new(1), CornerRadius = new(4),
                Padding = new(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center,
                Child = capLabel
            };
            var nameLabel = Label("DeepSeek Harness (DSH)");
            nameLabel.FontWeight = FontWeights.SemiBold;
            var descText = exists
                ? T($"将自动写入 {Path.GetFileName(defaultYaml)}（先备份原文件）", $"Writes to {Path.GetFileName(defaultYaml)} with backup")
                : T("一键写入默认 ~/.dsh/cordis.yml，或点右侧图标选自定义 YAML", "Writes ~/.dsh/cordis.yml, or pick a custom YAML on the right");
            var descLabel = Label(descText, "SettingCaption");
            descLabel.MaxLines = 1;
            descLabel.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(descLabel, defaultYaml);
            var titleStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(Horizontal(7, nameLabel, capBadge));
            titleStack.Children.Add(descLabel);

            var quickBtn = ActionButton(T("一键接入", "Connect"), async () =>
            {
                var result = await Task.Run(() => integrator.InstallDshYaml());
                Notify(T("已写入 DSH 配置", "Updated DSH configuration"),
                    T($"已{(result.ReplacedExisting ? "更新" : "添加")} mcp-filekite 到 {result.ConfigPath}（已备份原文件）。",
                      $"{(result.ReplacedExisting ? "Updated" : "Added")} mcp-filekite in {result.ConfigPath} with backup."),
                    InfoBarSeverity.Success);
            }, canExecute: () => available);
            quickBtn.Style = LocalStyle("SettingPrimaryButton");
            quickBtn.MinWidth = 78;
            AutomationProperties.SetAutomationId(quickBtn, "Settings.Ai.Install.Dsh");

            var pickCustomBtn = AiIconButton("\uE8E5", T("选择自定义 cordis.yml 文件", "Pick custom cordis.yml file"), async () =>
            {
                var picker = new FileOpenPicker();
                picker.FileTypeFilter.Add(".yml");
                picker.FileTypeFilter.Add(".yaml");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
                if (await picker.PickSingleFileAsync() is not { } selected) return;
                var result = await Task.Run(() => integrator.InstallDshYaml(selected.Path));
                Notify(T("已写入 DSH 配置", "Updated DSH configuration"),
                    T($"已{(result.ReplacedExisting ? "更新" : "添加")} mcp-filekite 到 {Path.GetFileName(result.ConfigPath)}（已备份原文件）。",
                      $"{(result.ReplacedExisting ? "Updated" : "Added")} mcp-filekite in {Path.GetFileName(result.ConfigPath)} with backup."),
                    InfoBarSeverity.Success);
            });
            AutomationProperties.SetAutomationId(pickCustomBtn, "Settings.Ai.Pick.Dsh");

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Place(grid, AiIconBadge("\uE756"), 0);
            Place(grid, titleStack, 1);
            Place(grid, Horizontal(6, quickBtn, pickCustomBtn), 2);
            return Card(grid, 60);
        }

        // Section 1: Auto-detected clients with header action buttons (same pattern as Engines page)
        AddSection("本机 AI 客户端", "Local AI clients",
            "一键接入 自动检测 Antigravity Codex CLI Claude Code Gemini CLI Cursor Windsurf VS Code Claude Desktop DSH",
            cards =>
        {
            cards.Children.Add(detectedList);

            SwitchRow(cards,
                T("程序目录或版本变更时自动同步", "Auto-sync connected clients on move or update"),
                s => s.AutoSyncAiClients,
                (s, v) => s with { AutoSyncAiClients = v },
                T("移动便携目录或软件升级后，后台静默更新已接入客户端中的服务路径（不影响未接入项）。",
                  "Silently refreshes server paths in already-connected clients after moving or updating FileKite."),
                "\uE895");

            var otherTitle = T("其他支持的 AI 客户端", "Other supported AI clients");
            otherClientsExpander = Disclosure(otherTitle, Texts(otherTitle,
                T("未在本机检测到的客户端（含 Windsurf、Gemini CLI、DSH 等），可展开按需接入",
                  "Clients not detected on this PC (including Windsurf, Gemini CLI, DSH); expand to connect")),
                undetectedList, expanded: false);
            AutomationProperties.SetAutomationId(otherClientsExpander, "Settings.Ai.OtherClients");
            cards.Children.Add(otherClientsExpander);

            RenderClientLists(integrator.InspectAll());
        }, () =>
        {
            installAllButton = ActionButton(T("一键接入全部", "Connect all"), async () =>
            {
                var updated = await Task.Run(integrator.InstallOrUpdateDetected);
                await RefreshClientsAsync();
                if (updated.Count > 0)
                {
                    var names = string.Join("、", updated.Select(r => r.Client.DisplayName));
                    Notify(T($"已完成 {updated.Count} 个客户端接入", $"Connected {updated.Count} client(s)"),
                        T($"已同步：{names}。新开对话说「{testPrompt}」即可使用。",
                          $"Updated: {names}. Start a new chat and say \"{testPrompt}\"."),
                        InfoBarSeverity.Success);
                }
            }, canExecute: () => available);
            installAllButton.Style = LocalStyle("SettingPrimaryButton");
            installAllButton.Visibility = Visibility.Collapsed;
            AutomationProperties.SetAutomationId(installAllButton, "Settings.Ai.InstallAll");

            var refreshBtn = ActionButton(T("重新检测", "Rescan"), RefreshClientsAsync);
            AutomationProperties.SetAutomationId(refreshBtn, "Settings.Ai.RefreshClients");

            // Ensure initial button visibility matches current detected state
            RenderClientLists(integrator.InspectAll());
            return Horizontal(6, installAllButton, refreshBtn);
        });

        // Section 2: Decluttered Advanced / Manual Setup + Diagnostics & Safety
        AddSection("高级配置与安全规范", "Advanced setup & safety",
            "手动配置 复制 JSON 命令 诊断 能不能删 风险 取证 工具 清单 隐私 回收站 inspect recycle sidebar prompt skill",
            cards =>
        {
            // Collapsible Manual Configuration (keeps page uncluttered while preserving all 7 templates)
            string[] clients = ["Antigravity", "Codex CLI", "Claude Code", "DSH", "Cursor", "VS Code", T("通用 stdio JSON", "Generic stdio JSON")];
            var selector = new SelectionDropDown
            {
                Style = LocalStyle("SettingDropDownStyle"), Width = 160,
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
                BorderThickness = new(1), CornerRadius = new(6),
                Padding = new(10, 8, 10, 8),
                Child = previewCode
            };
            var previewTitle = T("查看接入配置", "Preview client setup");
            var previewDisclosure = Disclosure(previewTitle, Texts(previewTitle,
                T("自动指向当前目录的 FileKite.McpServer.exe 与共享索引资料目录",
                  "Targets this installation's FileKite.McpServer.exe and local profile directory")),
                previewBox, expanded: false);

            var manualBody = new StackPanel { Spacing = 10 };
            manualBody.Children.Add(Pair(Texts(
                T("按客户端格式复制", "Copy by client format"),
                T("适合自定义路径、远程环境或未在上方列出的 MCP 客户端。",
                  "For custom paths, scripts, or other stdio MCP clients.")),
                manualFormats, 400));
            manualBody.Children.Add(previewDisclosure);

            var manualTitle = T("手动配置与自定义客户端", "Manual setup & custom clients");
            var manualExpander = Disclosure(manualTitle, Texts(manualTitle,
                T("展开复制 JSON、PowerShell 命令或 DSH YAML 配置片段",
                  "Expand to copy JSON, PowerShell commands, or DSH YAML snippets")),
                manualBody, expanded: false);
            AutomationProperties.SetAutomationId(manualExpander, "Settings.Ai.ManualSetup");
            cards.Children.Add(manualExpander);

            var copyInstructions = McpCopyButton(T("复制 AI 调用指令", "Copy AI instructions"), () => instructions);
            AutomationProperties.SetAutomationId(copyInstructions, "Settings.Ai.CopyInstructions");
            Row(cards, T("AI 文件诊断指令", "AI file diagnostic instructions"), copyInstructions,
                T("可粘贴到自定义智能体提示词中，约束其先取证再建议删除、所有修改先预览后确认。",
                  "Paste into custom agent prompts to enforce evidence-first diagnostics and preview-before-action."));

            var guideBody = new StackPanel { Spacing = 8 };
            guideBody.Children.Add(new Border
            {
                Style = LocalStyle("SettingInset"),
                BorderThickness = new(1), CornerRadius = new(6),
                Padding = new(10, 8, 10, 8),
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

            var guideTitle = T("内置工作台工具清单（14 项）", "Built-in workbench tools (14)");
            cards.Children.Add(Disclosure(guideTitle, Texts(guideTitle,
                T("查看空间、搜索、暂存、批处理、诊断与安全清理 MCP 工具说明",
                  "Inspect all 14 MCP tools for space, search, staging, batch, diagnostics, and cleanup")),
                guideBody, expanded: false));

            Row(cards, T("本地隐私与安全边界", "Local privacy & safety guardrails"),
                desc: T("智能体仅收到所选路径、指令与取证摘要；查重与转换均在本地执行，批处理、回收与解锁均需二次确认。",
                    "Agents receive only selected paths, commands, and evidence. Scans and conversions stay local; mutations require explicit approval."),
                glyph: "\uE72E");
        });
    }

    private Border AiIconBadge(string glyph)
    {
        var icon = Icon(glyph, 16);
        icon.Style = LocalStyle("SettingEngineIconGlyph");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        return new Border
        {
            Width = 36, Height = 36, CornerRadius = new(8), BorderThickness = new(1),
            Style = LocalStyle("SettingInset"), VerticalAlignment = VerticalAlignment.Center,
            Child = icon
        };
    }

    private Button AiIconButton(string glyph, string tooltip, Func<Task> action)
    {
        var icon = Icon(glyph, 13.5);
        var button = new Button
        {
            Content = icon,
            Style = LocalStyle("SettingButton"),
            Width = 30, Height = 28, Padding = new(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        NameControl(button, tooltip);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { Notify(T("操作未完成", "Could not complete the action"), error.Message, InfoBarSeverity.Error); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static string ClientGlyph(McpClientId id) => id switch
    {
        McpClientId.Antigravity => "\uE99A",
        McpClientId.Codex or McpClientId.ClaudeCode or McpClientId.GeminiCli => "\uE756",
        McpClientId.Cursor or McpClientId.Windsurf or McpClientId.VsCode => "\uE943",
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
        {
            return $"- id: mcp-filekite\n  name: '@deepseek-ai/dsh-mcp-client'\n  config:\n    serverName: filekite\n    transport: stdio\n    toolCallTimeoutMs: 300000\n    command: {JsonSerializer.Serialize(exe, json)}\n    args: [\"--profile\", {JsonSerializer.Serialize(App.ProfileDirectory, json)}]";
        }
        object config = client == "VS Code"
            ? new { servers = new { filekite = new { type = "stdio", command = exe, args } } }
            : new { mcpServers = new { filekite = new { command = exe, args } } };
        return JsonSerializer.Serialize(config, json);
    }
}
