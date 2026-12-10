using System.Reflection;
using FileAssistant.App.Controls;
using System.Text.Json;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Mcp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckMcpSettings(FrameworkElement root, WorkspacePage workspace)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "FileKite.McpServer.exe");
        Require(Path.IsPathFullyQualified(executable) && File.Exists(executable), "The staged workbench has no MCP executable.");
        var sandboxRoot = Path.Combine(Path.GetTempPath(), "FileKite-McpUiProbe-" + Guid.NewGuid().ToString("N"));
        var fakeUser = Path.Combine(sandboxRoot, "User");
        var fakeAppData = Path.Combine(fakeUser, "AppData", "Roaming");
        var fakeLocal = Path.Combine(fakeUser, "AppData", "Local");
        Directory.CreateDirectory(Path.Combine(fakeUser, ".dsh", "profiles", "desktop"));
        File.WriteAllText(Path.Combine(fakeUser, ".dsh", "profiles", "desktop", "cordis.patch.yml"),
            "plugins:\n  - id: mcp-filekite\n    name: '@deepseek-ai/dsh-mcp-client'\n    config:\n      transport: stdio\n      command: 'C:/old/FileKite.McpServer.exe'\n");
        Directory.CreateDirectory(Path.Combine(fakeUser, ".gemini", "config"));
        Directory.CreateDirectory(Path.Combine(fakeUser, ".codex"));
        Directory.CreateDirectory(Path.Combine(fakeUser, ".claude"));
        Directory.CreateDirectory(Path.Combine(fakeUser, ".workbuddy"));
        Directory.CreateDirectory(Path.Combine(fakeAppData, "Trae CN", "User"));
        Directory.CreateDirectory(Path.Combine(fakeAppData, "Claude"));
        Directory.CreateDirectory(fakeLocal);
        var sandboxIntegrator = new McpClientIntegrator(executable, profile,
            new McpClientEnvironment(fakeUser, fakeAppData, fakeLocal, _ => false));
        // Pre-connect Antigravity and Codex so screenshot showcases NeedsRepair + Connected + Ready states cleanly.
        sandboxIntegrator.InstallOrUpdate(McpClientId.Antigravity);
        sandboxIntegrator.InstallOrUpdate(McpClientId.Codex);
        SettingsDialog.McpIntegratorFactory = (exe, prof) =>
            new McpClientIntegrator(exe, prof, new McpClientEnvironment(fakeUser, fakeAppData, fakeLocal, _ => false));
        try
        {
            foreach (var language in new[] { InterfaceLanguage.SimplifiedChinese, InterfaceLanguage.TraditionalChinese, InterfaceLanguage.English })
            {
                foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                {
                    bool light = theme == ElementTheme.Light;
                    await Preferences.UpdateAsync(s => s with
                    {
                        Language = language, Mode = light ? AppearanceMode.Light : AppearanceMode.Dark,
                        Palette = light ? "sand" : "charcoal"
                    });
                    await Until(() => root.ActualTheme == theme, "The workspace theme did not settle.");
                    var opening = workspace.OpenSettingsAsync(initialPage: "ai");
                    var dialog = await Opened(workspace, opening);
                    string Local(string zh, string en) => InterfaceText.Get(zh, en, language);
                    var installAll = WithId<Button>(dialog, "Settings.Ai.InstallAll");
                    var installCodex = WithId<Button>(dialog, "Settings.Ai.Install.Codex");
                    var selfTest = WithId<Button>(dialog, "Settings.Ai.SelfTest");
                    var copyPrompt = WithId<Button>(dialog, "Settings.Ai.CopyPrompt");
                    var status = Local("服务已就绪", "Server ready");
                    await Until(() => selfTest.ActualHeight >= 24 && installCodex.ActualHeight >= 24 && installCodex.ActualTheme == theme,
                        "Detected AI client cards did not finish layout.");
                    Require(Elements(dialog).OfType<TextBlock>().Any(tb => tb.Text == status), "Missing MCP service status.");
                    Require(installCodex.IsEnabled && selfTest.IsEnabled && copyPrompt.IsEnabled && installAll.Visibility == Visibility.Visible,
                        "Expected detected client one-click and self-test actions.");

                    var layoutRoot = Part<Grid>(dialog, "DialogLayout");
                    McpClientId[] detectedIds = [McpClientId.Dsh, McpClientId.Antigravity, McpClientId.Codex, McpClientId.ClaudeCode, McpClientId.Trae, McpClientId.WorkBuddy, McpClientId.ClaudeDesktop];
                    double baseStatusX = WithId<Border>(dialog, $"Settings.Ai.Status.{detectedIds[0]}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                    double basePrimaryX = WithId<Button>(dialog, $"Settings.Ai.Install.{detectedIds[0]}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                    double baseMoreX = WithId<Button>(dialog, $"Settings.Ai.More.{detectedIds[0]}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                    foreach (var cid in detectedIds)
                    {
                        double sx = WithId<Border>(dialog, $"Settings.Ai.Status.{cid}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                        double px = WithId<Button>(dialog, $"Settings.Ai.Install.{cid}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                        double mx = WithId<Button>(dialog, $"Settings.Ai.More.{cid}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                        Require(Math.Abs(sx - baseStatusX) <= 1.0 && Math.Abs(px - basePrimaryX) <= 1.0 && Math.Abs(mx - baseMoreX) <= 1.0,
                            $"Detected row {cid} drifted horizontally (status={sx:F1}/{baseStatusX:F1}, primary={px:F1}/{basePrimaryX:F1}, more={mx:F1}/{baseMoreX:F1}).");
                    }

                    // Capture default clean AI Plugin page before expanding manual config.
                    await SavePng(layoutRoot, $"mcp-{language}-{theme}");

                    var otherExpander = WithId<Expander>(dialog, "Settings.Ai.OtherClients");
                    otherExpander.IsExpanded = true;
                    await Settle(otherExpander);
                    var pageScroll = Part<ScrollViewer>(dialog, "PageScroll");
                    pageScroll.ChangeView(null, otherExpander.TransformToVisual( (UIElement)pageScroll.Content ).TransformPoint(new(0, 0)).Y - 120, null, true);
                    await Settle(otherExpander);
                    double cursorPrimaryX = WithId<Button>(dialog, $"Settings.Ai.Install.{McpClientId.Cursor}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                    double cursorStatusX = WithId<Border>(dialog, $"Settings.Ai.Status.{McpClientId.Cursor}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                    double cursorMoreX = WithId<Button>(dialog, $"Settings.Ai.More.{McpClientId.Cursor}").TransformToVisual(layoutRoot).TransformPoint(new(0, 0)).X;
                    Require(Math.Abs(cursorStatusX - baseStatusX) <= 1.0 && Math.Abs(cursorPrimaryX - basePrimaryX) <= 1.0 && Math.Abs(cursorMoreX - baseMoreX) <= 1.0,
                        $"Expanded OtherClients row drifted from detected list (status={cursorStatusX:F1}/{baseStatusX:F1}, primary={cursorPrimaryX:F1}/{basePrimaryX:F1}, more={cursorMoreX:F1}/{baseMoreX:F1}).");
                    if (language == InterfaceLanguage.SimplifiedChinese)
                        await SavePng(layoutRoot, $"mcp-expanded-{language}-{theme}");

                    var manualExpander = WithId<Expander>(dialog, "Settings.Ai.ManualSetup");
                    manualExpander.IsExpanded = true;
                    await Settle(manualExpander);
                    var selector = WithId<SelectionDropDown>(dialog, "Settings.Ai.Client");
                    var copy = WithId<Button>(dialog, "Settings.Ai.CopyMcp");
                    var instructions = WithId<Button>(dialog, "Settings.Ai.CopyInstructions");
                    var previewExpander = WithName<Expander>(dialog, Local("查看接入配置", "Preview client setup"));
                    previewExpander.IsExpanded = true;
                    await Settle(previewExpander);
                    var preview = WithId<TextBlock>(dialog, "Settings.Ai.ConfigPreview");
                    await Until(() => selector.ActualWidth > 24 && copy.ActualHeight >= 24 && copy.ActualTheme == theme,
                        "Client selection and copy actions did not finish layout.");
                    var captions = new[] { Local("复制接入配置", "Copy client setup"), Local("复制 AI 调用指令", "Copy AI instructions") };
                    Require(copy.IsEnabled && instructions.IsEnabled && (string)copy.Content == captions[0] && (string)instructions.Content == captions[1],
                        "Native MCP action captions or availability did not match the selected language.");
                    var choices = ((IEnumerable<SelectionOption>)selector.ItemsSource!).ToArray();
                    Require(choices.Length == 7, "Expected seven client configurations.");
                    foreach (var option in choices)
                    {
                        selector.SelectedValue = option.Value;
                        var package = new DataPackage();
                        package.SetText(preview.Text);
                        var config = await package.GetView().GetTextAsync();
                        VerifyClientConfig(option.Text, config, executable);
                    }
                    selector.SelectedValue = 0;
                    await VerifyMcpFeedback([copy, instructions], captions, Local("已复制", "Copied"));
                    evidence.Add(new { language = language.ToString(), theme = theme.ToString(), status, executable,
                        clients = choices.Select(o => o.Text).ToArray(), detectedActions = true, transport = "process-local DataPackage" });
                    dialog.Hide();
                    await opening;
                }
            }
        }
        finally
        {
            SettingsDialog.McpIntegratorFactory = null;
            if (Directory.Exists(sandboxRoot))
            {
                try { Directory.Delete(sandboxRoot, recursive: true); } catch { }
            }
        }
    }

    private static void VerifyClientConfig(string client, string config, string executable)
    {
        string Quote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
        if (client is "Codex CLI" or "Claude Code")
        {
            var prefix = client == "Codex CLI" ? "codex mcp add filekite" : "claude mcp add --scope user --transport stdio filekite";
            Require(config == $"{prefix} -- {Quote(executable)} --profile {Quote(profile)}", "Incorrect CLI registration command.");
            return;
        }
        if (client == "DSH")
        {
            var lines = config.Split('\n');
            var command = lines.Single(l => l.TrimStart().StartsWith("command: ", StringComparison.Ordinal)).TrimStart()[9..];
            var arguments = lines.Single(l => l.TrimStart().StartsWith("args: ", StringComparison.Ordinal)).TrimStart()[6..];
            Require(lines[0] == "- insert:" &&
                lines.Any(l => l.Trim() == "- id: mcp-filekite") &&
                lines.Any(l => l.Trim() == "name: '@deepseek-ai/dsh-mcp-client'") &&
                lines.Any(l => l.Trim() == "transport: stdio") &&
                SamePath(JsonSerializer.Deserialize<string>(command), executable) &&
                JsonSerializer.Deserialize<string[]>(arguments)!.SequenceEqual(["--profile", profile]), "Incorrect DSH plugin configuration.");
            return;
        }
        using var doc = JsonDocument.Parse(config);
        var server = doc.RootElement.GetProperty(client == "VS Code" ? "servers" : "mcpServers").GetProperty("filekite");
        Require(SamePath(server.GetProperty("command").GetString(), executable)
            && server.GetProperty("args").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["--profile", profile])
            && (client != "VS Code" || server.GetProperty("type").GetString() == "stdio"), "Incorrect stdio JSON configuration.");
    }

    private static async Task VerifyMcpFeedback(Button[] buttons, string[] captions, string copied)
    {
        // The private desktop shares the window station's system clipboard.
        var motion = typeof(SettingsDialog).Assembly.GetType("FileAssistant.App.Controls.WorkspaceMotion")!;
        var flash = motion.GetMethod("FlashCopied", BindingFlags.Public | BindingFlags.Static)!;
        foreach (var button in buttons) flash.Invoke(null, [button, null]);
        await Until(() => buttons.All(b => b.Content is StackPanel p && p.Children.OfType<TextBlock>().Any(tb => tb.Text == copied)),
            "Native copy feedback was not localized.");
        await Until(() => buttons.Select(b => b.Content as string).SequenceEqual(captions), "Copy feedback did not restore all action captions.");
    }
}
