using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FileAssistant.Infrastructure.Mcp;

public sealed class McpClientIntegrator
{
    private const string ServerKey = "filekite";
    private const string AntigravityPluginResource = "FileAssistant.AntigravityPlugin.json";
    private const string AntigravitySkillResource = "FileAssistant.AntigravitySkill.md";

    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly Lazy<(string PluginJson, string Version, string SkillMarkdown)> EmbeddedAntigravity = new(LoadEmbeddedAntigravity);

    private readonly string executablePath;
    private readonly string profileDirectory;
    private readonly McpClientEnvironment env;

    public McpClientIntegrator(string executablePath, string profileDirectory, McpClientEnvironment? environment = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("Executable path is required.", nameof(executablePath));
        if (string.IsNullOrWhiteSpace(profileDirectory)) throw new ArgumentException("Profile directory is required.", nameof(profileDirectory));
        this.executablePath = Path.GetFullPath(executablePath);
        this.profileDirectory = Path.GetFullPath(profileDirectory);
        env = environment ?? McpClientEnvironment.Current;
    }

    public static string BundledAntigravityVersion => EmbeddedAntigravity.Value.Version;

    public IReadOnlyList<McpClientInfo> InspectAll() =>
    [
        Inspect(McpClientId.Dsh),
        Inspect(McpClientId.Antigravity),
        Inspect(McpClientId.ClaudeCode),
        Inspect(McpClientId.Codex),
        Inspect(McpClientId.Trae),
        Inspect(McpClientId.WorkBuddy),
        Inspect(McpClientId.GeminiCli),
        Inspect(McpClientId.Cursor),
        Inspect(McpClientId.Windsurf),
        Inspect(McpClientId.VsCode),
        Inspect(McpClientId.ClaudeDesktop)
    ];

    public McpClientInfo Inspect(McpClientId id) => Inspect(id, detectUnconfigured: true);

    private McpClientInfo Inspect(McpClientId id, bool detectUnconfigured) => id switch
    {
        McpClientId.Dsh => InspectDsh(detectUnconfigured),
        McpClientId.Antigravity => InspectAntigravity(detectUnconfigured),
        McpClientId.Codex => InspectCodex(detectUnconfigured),
        McpClientId.ClaudeCode => InspectJsonClient(
            id, "Claude Code",
            Path.Combine(env.UserProfile, ".claude.json"),
            rootKey: "mcpServers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.Combine(env.UserProfile, ".claude"))
                || env.CommandExists("claude"))),
        McpClientId.Trae => InspectTrae(detectUnconfigured),
        McpClientId.WorkBuddy => InspectJsonClient(
            id, "WorkBuddy",
            Path.Combine(env.UserProfile, ".workbuddy", "mcp.json"),
            rootKey: "mcpServers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.Combine(env.UserProfile, ".workbuddy"))
                || Directory.Exists(Path.Combine(env.AppData, "WorkBuddy"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "WorkBuddy"))
                || env.IsAppInstalled("WorkBuddy"))),
        McpClientId.GeminiCli => InspectJsonClient(
            id, "Gemini CLI",
            Path.Combine(env.UserProfile, ".gemini", "settings.json"),
            rootKey: "mcpServers",
            detect: () => detectUnconfigured && env.CommandExists("gemini")),
        McpClientId.Cursor => InspectJsonClient(
            id, "Cursor",
            Path.Combine(env.UserProfile, ".cursor", "mcp.json"),
            rootKey: "mcpServers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.Combine(env.UserProfile, ".cursor"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "cursor"))
                || env.CommandExists("cursor")
                || env.IsAppInstalled("Cursor"))),
        McpClientId.Windsurf => InspectJsonClient(
            id, "Windsurf",
            Path.Combine(env.UserProfile, ".codeium", "windsurf", "mcp_config.json"),
            rootKey: "mcpServers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.Combine(env.UserProfile, ".codeium", "windsurf"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "Windsurf"))
                || env.CommandExists("windsurf")
                || env.IsAppInstalled("Windsurf"))),
        McpClientId.VsCode => InspectJsonClient(
            id, "VS Code",
            Path.Combine(env.AppData, "Code", "User", "mcp.json"),
            rootKey: "servers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.Combine(env.AppData, "Code", "User"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "Microsoft VS Code"))
                || env.CommandExists("code")
                || env.IsAppInstalled("Visual Studio Code"))),
        McpClientId.ClaudeDesktop => InspectJsonClient(
            id, "Claude Desktop",
            Path.Combine(env.AppData, "Claude", "claude_desktop_config.json"),
            rootKey: "mcpServers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.Combine(env.AppData, "Claude"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "AnthropicClaude"))
                || env.IsAppInstalled("Claude"))),
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, null)
    };

    public McpClientMutationResult InstallOrUpdate(McpClientId id)
    {
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("FileKite MCP server executable was not found.", executablePath);

        return id switch
        {
            McpClientId.Dsh => InstallDshClient(),
            McpClientId.Antigravity => InstallAntigravity(),
            McpClientId.Codex => InstallCodex(),
            McpClientId.ClaudeCode => InstallJsonClient(id, Path.Combine(env.UserProfile, ".claude.json"), "mcpServers", includeStdioType: true),
            McpClientId.Trae => InstallJsonClient(id, ResolveTraeConfigPath(), "mcpServers", includeStdioType: false),
            McpClientId.WorkBuddy => InstallJsonClient(id, Path.Combine(env.UserProfile, ".workbuddy", "mcp.json"), "mcpServers", includeStdioType: false),
            McpClientId.GeminiCli => InstallJsonClient(id, Path.Combine(env.UserProfile, ".gemini", "settings.json"), "mcpServers", includeStdioType: false),
            McpClientId.Cursor => InstallJsonClient(id, Path.Combine(env.UserProfile, ".cursor", "mcp.json"), "mcpServers", includeStdioType: false),
            McpClientId.Windsurf => InstallJsonClient(id, Path.Combine(env.UserProfile, ".codeium", "windsurf", "mcp_config.json"), "mcpServers", includeStdioType: false),
            McpClientId.VsCode => InstallJsonClient(id, Path.Combine(env.AppData, "Code", "User", "mcp.json"), "servers", includeStdioType: true),
            McpClientId.ClaudeDesktop => InstallJsonClient(id, Path.Combine(env.AppData, "Claude", "claude_desktop_config.json"), "mcpServers", includeStdioType: false),
            _ => throw new ArgumentOutOfRangeException(nameof(id), id, null)
        };
    }

    public McpClientMutationResult Remove(McpClientId id) => id switch
    {
        McpClientId.Dsh => RemoveDshClient(),
        McpClientId.Antigravity => RemoveAntigravity(),
        McpClientId.Codex => RemoveCodex(),
        McpClientId.ClaudeCode => RemoveJsonClient(id, Path.Combine(env.UserProfile, ".claude.json"), "mcpServers"),
        McpClientId.Trae => RemoveJsonClient(id, ResolveTraeConfigPath(), "mcpServers"),
        McpClientId.WorkBuddy => RemoveJsonClient(id, Path.Combine(env.UserProfile, ".workbuddy", "mcp.json"), "mcpServers"),
        McpClientId.GeminiCli => RemoveJsonClient(id, Path.Combine(env.UserProfile, ".gemini", "settings.json"), "mcpServers"),
        McpClientId.Cursor => RemoveJsonClient(id, Path.Combine(env.UserProfile, ".cursor", "mcp.json"), "mcpServers"),
        McpClientId.Windsurf => RemoveJsonClient(id, Path.Combine(env.UserProfile, ".codeium", "windsurf", "mcp_config.json"), "mcpServers"),
        McpClientId.VsCode => RemoveJsonClient(id, Path.Combine(env.AppData, "Code", "User", "mcp.json"), "servers"),
        McpClientId.ClaudeDesktop => RemoveJsonClient(id, Path.Combine(env.AppData, "Claude", "claude_desktop_config.json"), "mcpServers"),
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, null)
    };

    public IReadOnlyList<McpClientMutationResult> InstallOrUpdateDetected()
    {
        var results = new List<McpClientMutationResult>();
        foreach (var item in InspectAll())
        {
            if (item.IsDetected && item.Status is McpClientStatus.NotConfigured or McpClientStatus.UpdateAvailable or McpClientStatus.NeedsRepair)
                results.Add(InstallOrUpdate(item.Id));
        }
        return results;
    }

    public IReadOnlyList<McpClientMutationResult> SyncOutdatedConnected()
    {
        if (!File.Exists(executablePath)) return [];
        var results = new List<McpClientMutationResult>();
        foreach (var id in Enum.GetValues<McpClientId>())
        {
            try
            {
                var item = Inspect(id, detectUnconfigured: false);
                if (item.Status is McpClientStatus.UpdateAvailable or McpClientStatus.NeedsRepair)
                    results.Add(InstallOrUpdate(item.Id));
            }
            catch
            {
                // Isolate per-client write/parse failures so other connected clients still sync.
            }
        }
        return results;
    }

    public static string BuildDshPatchSnippet(string executable, string profile) =>
        DshYamlConfig.BuildPatchSnippet(executable, profile);

    public string FindDefaultDshYamlPath()
    {
        var desktopDir = Path.Combine(env.UserProfile, ".dsh", "profiles", "desktop");
        var desktopPatch = Path.Combine(desktopDir, "cordis.patch.yml");
        if (File.Exists(desktopPatch) || Directory.Exists(desktopDir))
            return desktopPatch;

        string[] candidates =
        [
            Path.Combine(env.UserProfile, ".dsh", "cordis.patch.yml"),
            Path.Combine(env.UserProfile, ".dsh", "profiles", "default", "cordis.patch.yml"),
            Path.Combine(env.UserProfile, ".dsh", "cordis.yml"),
            Path.Combine(env.AppData, "dsh", "cordis.patch.yml")
        ];
        foreach (var path in candidates)
            if (File.Exists(path)) return path;
        return desktopPatch;
    }

    public DshYamlInstallResult InstallDshYaml(string? cordisYamlPath = null)
    {
        var resolvedTarget = string.IsNullOrWhiteSpace(cordisYamlPath) ? FindDefaultDshYamlPath() : cordisYamlPath;
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("FileKite MCP server executable was not found.", executablePath);

        var fullPath = Path.GetFullPath(resolvedTarget);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var existing = File.Exists(fullPath) ? File.ReadAllText(fullPath, Encoding.UTF8) : string.Empty;
        string? backup = BackupIfExists(fullPath);
        var (updated, replaced) = DshYamlConfig.Upsert(existing, executablePath, profileDirectory, preferPatchInsert: true);
        WriteFileAtomic(fullPath, updated);
        return new DshYamlInstallResult(fullPath, backup, replaced);
    }

    public async Task<McpServerProbeResult> LaunchTestWindowAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(executablePath))
            return new McpServerProbeResult(false, null, null, 0, 0, "FileKite.McpServer.exe was not found.");

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeoutCts.Token;

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("--profile");
        startInfo.ArgumentList.Add(profileDirectory);

        Process? process = null;
        bool launched = false;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
                return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, "Could not start FileKite.McpServer.exe.");

            var initRequest = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"filekite-window-test","version":"1.0"}}}""";
            await process.StandardInput.WriteLineAsync(initRequest.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            var initLine = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(initLine))
                return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, "MCP server exited before initialize completed.");

            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""".AsMemory(), ct).ConfigureAwait(false);
            var openRequest = """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"open_filekite_sidebar","arguments":{"module":"space"}}}""";
            await process.StandardInput.WriteLineAsync(openRequest.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            var openLine = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(openLine))
            {
                var err = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
                return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds,
                    string.IsNullOrWhiteSpace(err) ? "Companion window did not respond." : err.Trim());
            }

            using (var doc = JsonDocument.Parse(openLine))
            {
                if (doc.RootElement.TryGetProperty("error", out var rpcErr))
                    return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, rpcErr.ToString());
                if (doc.RootElement.TryGetProperty("result", out var res) &&
                    res.TryGetProperty("isError", out var isErr) && isErr.ValueKind == JsonValueKind.True)
                    return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, res.ToString());
            }

            // Close stdin so FileKite.McpServer stays open waiting solely for the user to close the companion window.
            launched = true;
            try { process.StandardInput.Close(); } catch { }
            return new McpServerProbeResult(true, "FileKite Workbench", null, 1, sw.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, "Timed out waiting for the companion window to open.");
        }
        catch (Exception ex)
        {
            return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, ex.Message);
        }
        finally
        {
            if (process is not null)
            {
                if (!launched)
                {
                    // The shared MCP host may still serve other clients.
                    try { process.StandardInput.Close(); } catch { }
                }
                process.Dispose();
            }
        }
    }

    public McpServerProbeResult LaunchLocalWorkbench()
    {
        var dir = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory;
        var hostPath = Path.Combine(dir, "FileKite.McpHost.exe");
        var target = File.Exists(hostPath) ? hostPath : executablePath;
        if (!File.Exists(target))
            return new McpServerProbeResult(false, null, null, 0, 0, "FileKite.McpServer.exe was not found.");

        var sw = Stopwatch.StartNew();
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = target,
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--local-workbench");
            startInfo.ArgumentList.Add("--profile");
            startInfo.ArgumentList.Add(profileDirectory);
            using var process = Process.Start(startInfo);
            if (process is null)
                return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, "Could not start the local AI workbench.");
            return new McpServerProbeResult(true, "filekite-local", null, 20, sw.ElapsedMilliseconds, null);
        }
        catch (Exception ex)
        {
            return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    public async Task<McpServerProbeResult> ProbeServerAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(executablePath))
            return new McpServerProbeResult(false, null, null, 0, 0, "FileKite.McpServer.exe was not found.");

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
        var ct = timeoutCts.Token;

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("--profile");
        startInfo.ArgumentList.Add(profileDirectory);

        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
                return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, "Could not start FileKite.McpServer.exe.");

            var initRequest = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"filekite-self-test","version":"1.0"}}}""";
            await process.StandardInput.WriteLineAsync(initRequest.AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            var initLine = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(initLine))
            {
                var err = await process.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
                return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds,
                    string.IsNullOrWhiteSpace(err) ? "MCP server exited without an initialize response." : err.Trim());
            }

            string? serverName = null;
            string? serverVersion = null;
            using (var doc = JsonDocument.Parse(initLine))
            {
                if (doc.RootElement.TryGetProperty("error", out var rpcErr))
                    return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, rpcErr.ToString());
                if (doc.RootElement.TryGetProperty("result", out var res) &&
                    res.TryGetProperty("serverInfo", out var info) && info.ValueKind == JsonValueKind.Object)
                {
                    if (info.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String)
                        serverName = title.GetString();
                    else if (info.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                        serverName = name.GetString();
                    if (info.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.String)
                        serverVersion = ver.GetString();
                }
            }

            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""".AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""".AsMemory(), ct).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);

            var toolsLine = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(toolsLine))
                return new McpServerProbeResult(false, serverName, serverVersion, 0, sw.ElapsedMilliseconds, "MCP server did not return a tools/list response.");

            int toolCount = 0;
            using (var doc = JsonDocument.Parse(toolsLine))
            {
                if (doc.RootElement.TryGetProperty("error", out var rpcErr))
                    return new McpServerProbeResult(false, serverName, serverVersion, 0, sw.ElapsedMilliseconds, rpcErr.ToString());
                if (doc.RootElement.TryGetProperty("result", out var res) &&
                    res.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array)
                    toolCount = tools.GetArrayLength();
            }

            process.StandardInput.Close();
            try
            {
                using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
                await process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
            }
            catch { }

            return new McpServerProbeResult(toolCount > 0, serverName, serverVersion, toolCount, sw.ElapsedMilliseconds,
                toolCount > 0 ? null : "MCP server reported zero tools.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, "MCP handshake timed out.");
        }
        catch (Exception ex)
        {
            return new McpServerProbeResult(false, null, null, 0, sw.ElapsedMilliseconds, ex.Message);
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    process.StandardInput.Close(); // The shared MCP host may still serve other clients.
                }
                catch { }
                process.Dispose();
            }
        }
    }

    private McpClientInfo InspectDsh(bool detectUnconfigured = true)
    {
        var dshRoot = Path.Combine(env.UserProfile, ".dsh");
        var configPath = FindDefaultDshYamlPath();
        if (!File.Exists(configPath))
        {
            var detected = detectUnconfigured && (Directory.Exists(dshRoot)
                || Directory.Exists(Path.Combine(env.AppData, "@deepseek-ai", "dsh-desktop"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "dsh-desktop"))
                || env.CommandExists("dsh")
                || env.IsAppInstalled("DeepSeek Harness", "DSH Desktop"));
            return new McpClientInfo(
                McpClientId.Dsh, "DeepSeek Harness (DSH)", configPath, detected,
                detected ? McpClientStatus.NotConfigured : McpClientStatus.NotInstalled,
                null, null, null, SupportsSidebar: false);
        }

        try
        {
            var content = File.ReadAllText(configPath, Encoding.UTF8);
            var parsed = DshYamlConfig.Inspect(content);
            if (!parsed.Found)
            {
                return new McpClientInfo(
                    McpClientId.Dsh, "DeepSeek Harness (DSH)", configPath, true,
                    McpClientStatus.NotConfigured, null, null, null, SupportsSidebar: false);
            }

            bool isPatchFile = configPath.EndsWith(".patch.yml", StringComparison.OrdinalIgnoreCase)
                || configPath.EndsWith(".patch.yaml", StringComparison.OrdinalIgnoreCase)
                || !parsed.IsLegacyPluginsList;

            if (isPatchFile && !parsed.IsWrappedInInsert)
            {
                return new McpClientInfo(
                    McpClientId.Dsh, "DeepSeek Harness (DSH)", configPath, true,
                    McpClientStatus.NeedsRepair, parsed.Command, null,
                    "Legacy entry is missing '- insert:' wrapper; DSH skips launching it.",
                    SupportsSidebar: false);
            }

            bool cwdMatches = string.IsNullOrWhiteSpace(parsed.Cwd) || SamePath(parsed.Cwd, Path.GetDirectoryName(executablePath));
            var status = MatchesTarget(parsed.Command, parsed.Args) && cwdMatches && parsed.HasTimeout
                ? McpClientStatus.Connected
                : McpClientStatus.UpdateAvailable;

            return new McpClientInfo(
                McpClientId.Dsh, "DeepSeek Harness (DSH)", configPath, true, status,
                parsed.Command, null, null, SupportsSidebar: false);
        }
        catch (Exception ex)
        {
            return new McpClientInfo(
                McpClientId.Dsh, "DeepSeek Harness (DSH)", configPath, true,
                McpClientStatus.ConfigInvalid, null, null, ex.Message, SupportsSidebar: false);
        }
    }

    private McpClientMutationResult InstallDshClient()
    {
        var result = InstallDshYaml();
        return new McpClientMutationResult(InspectDsh(), result.BackupPath);
    }

    private McpClientMutationResult RemoveDshClient()
    {
        var configPath = FindDefaultDshYamlPath();
        if (!File.Exists(configPath))
            return new McpClientMutationResult(InspectDsh(), null);
        var existing = File.ReadAllText(configPath, Encoding.UTF8);
        var (updated, removed) = DshYamlConfig.Remove(existing);
        string? backup = null;
        if (removed)
        {
            backup = BackupIfExists(configPath);
            WriteFileAtomic(configPath, updated);
        }
        return new McpClientMutationResult(InspectDsh(), backup);
    }

    private string ResolveTraeConfigPath(bool checkInstalledRegistry = true)
    {
        var traeCnUser = Path.Combine(env.AppData, "Trae CN", "User");
        var traeGlobalUser = Path.Combine(env.AppData, "Trae", "User");
        if (File.Exists(Path.Combine(traeCnUser, "mcp.json"))
            || Directory.Exists(traeCnUser)
            || Directory.Exists(Path.Combine(env.UserProfile, ".trae-cn"))
            || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "Trae CN")))
            return Path.Combine(traeCnUser, "mcp.json");
        if (File.Exists(Path.Combine(traeGlobalUser, "mcp.json"))
            || Directory.Exists(traeGlobalUser)
            || Directory.Exists(Path.Combine(env.UserProfile, ".trae"))
            || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "Trae")))
            return Path.Combine(traeGlobalUser, "mcp.json");
        if (checkInstalledRegistry && env.IsAppInstalled("Trae CN"))
            return Path.Combine(traeCnUser, "mcp.json");
        if (checkInstalledRegistry && env.IsAppInstalled("Trae"))
            return Path.Combine(traeGlobalUser, "mcp.json");
        return Path.Combine(traeCnUser, "mcp.json");
    }

    private McpClientInfo InspectTrae(bool detectUnconfigured = true)
    {
        var configPath = ResolveTraeConfigPath(checkInstalledRegistry: detectUnconfigured);
        bool isCn = configPath.Contains("Trae CN", StringComparison.OrdinalIgnoreCase);
        return InspectJsonClient(
            McpClientId.Trae,
            isCn ? "Trae CN" : "Trae",
            configPath,
            "mcpServers",
            detect: () => detectUnconfigured && (Directory.Exists(Path.GetDirectoryName(configPath)!)
                || Directory.Exists(Path.Combine(env.UserProfile, ".trae-cn"))
                || Directory.Exists(Path.Combine(env.UserProfile, ".trae"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "Trae CN"))
                || Directory.Exists(Path.Combine(env.LocalAppData, "Programs", "Trae"))
                || env.CommandExists("trae")
                || env.IsAppInstalled("Trae CN", "Trae")));
    }

    private string AntigravityPluginDir => Path.Combine(env.UserProfile, ".gemini", "config", "plugins", "filekite");

    private McpClientInfo InspectAntigravity(bool detectUnconfigured = true)
    {
        var geminiRoot = Path.Combine(env.UserProfile, ".gemini");
        var pluginDir = AntigravityPluginDir;
        var mcpConfigPath = Path.Combine(pluginDir, "mcp_config.json");
        var pluginJsonPath = Path.Combine(pluginDir, "plugin.json");
        var skillPath = Path.Combine(pluginDir, "skills", "filekite-advisor", "SKILL.md");

        if (!Directory.Exists(pluginDir) || !File.Exists(mcpConfigPath))
        {
            var detected = detectUnconfigured && (Directory.Exists(Path.Combine(geminiRoot, "antigravity"))
                || Directory.Exists(Path.Combine(geminiRoot, "config"))
                || env.CommandExists("agy"));
            return new McpClientInfo(
                McpClientId.Antigravity, "Antigravity", pluginDir, detected,
                detected ? McpClientStatus.NotConfigured : McpClientStatus.NotInstalled,
                null, null, null, SupportsSidebar: true);
        }

        try
        {
            string? version = null;
            if (File.Exists(pluginJsonPath))
            {
                using var pdoc = JsonDocument.Parse(File.ReadAllText(pluginJsonPath, Encoding.UTF8));
                if (pdoc.RootElement.ValueKind == JsonValueKind.Object &&
                    pdoc.RootElement.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.String)
                    version = ver.GetString();
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(mcpConfigPath, Encoding.UTF8));
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("mcpServers", out var servers) || servers.ValueKind != JsonValueKind.Object ||
                !servers.TryGetProperty(ServerKey, out var entry) || entry.ValueKind != JsonValueKind.Object)
            {
                return new McpClientInfo(McpClientId.Antigravity, "Antigravity", pluginDir, true,
                    McpClientStatus.UpdateAvailable, null, version, null, SupportsSidebar: true);
            }

            var command = entry.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.String ? cmd.GetString() : null;
            var args = ReadStringArray(entry, "args");
            var cwd = entry.TryGetProperty("cwd", out var cwdProp) && cwdProp.ValueKind == JsonValueKind.String ? cwdProp.GetString() : null;

            bool directMatch = MatchesTarget(command, args);
            string? stagedExe = null;
            bool stagedMatch = !directMatch && MatchesStagedAntigravityRuntime(pluginDir, command, cwd, args, out stagedExe);
            string? reportedCommand = stagedMatch ? stagedExe : command;

            var bundle = EmbeddedAntigravity.Value;
            bool versionMatches = string.Equals(version, bundle.Version, StringComparison.Ordinal);
            bool skillMatches = File.Exists(skillPath) && NormalizeNewlines(File.ReadAllText(skillPath, Encoding.UTF8)) == NormalizeNewlines(bundle.SkillMarkdown);

            var status = (directMatch || stagedMatch) && versionMatches && skillMatches
                ? McpClientStatus.Connected
                : McpClientStatus.UpdateAvailable;

            return new McpClientInfo(McpClientId.Antigravity, "Antigravity", pluginDir, true, status,
                reportedCommand, version, null, SupportsSidebar: true);
        }
        catch (Exception ex)
        {
            return new McpClientInfo(McpClientId.Antigravity, "Antigravity", pluginDir, true,
                McpClientStatus.ConfigInvalid, null, null, ex.Message, SupportsSidebar: true);
        }
    }

    private McpClientMutationResult InstallAntigravity()
    {
        var pluginDir = AntigravityPluginDir;
        var mcpConfigPath = Path.Combine(pluginDir, "mcp_config.json");
        var pluginJsonPath = Path.Combine(pluginDir, "plugin.json");
        var skillPath = Path.Combine(pluginDir, "skills", "filekite-advisor", "SKILL.md");

        string? backup = BackupIfExists(mcpConfigPath);
        Directory.CreateDirectory(Path.GetDirectoryName(skillPath)!);

        var bundle = EmbeddedAntigravity.Value;
        WriteFileAtomic(pluginJsonPath, bundle.PluginJson);
        WriteFileAtomic(skillPath, bundle.SkillMarkdown);

        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerKey] = new JsonObject
                {
                    ["command"] = executablePath,
                    ["args"] = new JsonArray("--profile", profileDirectory),
                    ["cwd"] = Path.GetDirectoryName(executablePath)
                }
            }
        };
        WriteFileAtomic(mcpConfigPath, root.ToJsonString(WriteJsonOptions) + "\n");
        return new McpClientMutationResult(InspectAntigravity(), backup);
    }

    private McpClientMutationResult RemoveAntigravity()
    {
        var pluginDir = AntigravityPluginDir;
        var mcpConfigPath = Path.Combine(pluginDir, "mcp_config.json");
        string? backup = BackupIfExists(mcpConfigPath);
        if (Directory.Exists(pluginDir))
            DeleteDirectoryResilient(pluginDir);
        return new McpClientMutationResult(InspectAntigravity(), backup);
    }

    private McpClientInfo InspectCodex(bool detectUnconfigured = true)
    {
        var codexDir = Path.Combine(env.UserProfile, ".codex");
        var configPath = Path.Combine(codexDir, "config.toml");

        if (!File.Exists(configPath))
        {
            var detected = detectUnconfigured && (Directory.Exists(codexDir) || env.CommandExists("codex"));
            return new McpClientInfo(
                McpClientId.Codex, "Codex", configPath, detected,
                detected ? McpClientStatus.NotConfigured : McpClientStatus.NotInstalled,
                null, null, null, SupportsSidebar: false);
        }

        try
        {
            var content = File.ReadAllText(configPath, Encoding.UTF8);
            var parsed = CodexTomlConfig.Inspect(content);
            if (!parsed.Found)
            {
                return new McpClientInfo(McpClientId.Codex, "Codex", configPath, true,
                    McpClientStatus.NotConfigured, null, null, null, SupportsSidebar: false);
            }
            if (parsed.IsInvalid)
            {
                return new McpClientInfo(McpClientId.Codex, "Codex", configPath, true,
                    McpClientStatus.ConfigInvalid, parsed.Command, null, parsed.Error, SupportsSidebar: false);
            }
            var status = MatchesTarget(parsed.Command, parsed.Args) ? McpClientStatus.Connected : McpClientStatus.UpdateAvailable;
            return new McpClientInfo(McpClientId.Codex, "Codex", configPath, true, status,
                parsed.Command, null, null, SupportsSidebar: false);
        }
        catch (Exception ex)
        {
            return new McpClientInfo(McpClientId.Codex, "Codex", configPath, true,
                McpClientStatus.ConfigInvalid, null, null, ex.Message, SupportsSidebar: false);
        }
    }

    private McpClientMutationResult InstallCodex()
    {
        var configPath = Path.Combine(env.UserProfile, ".codex", "config.toml");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        var existing = File.Exists(configPath) ? File.ReadAllText(configPath, Encoding.UTF8) : string.Empty;
        string? backup = BackupIfExists(configPath);
        var updated = CodexTomlConfig.Upsert(existing, executablePath, ["--profile", profileDirectory]);
        WriteFileAtomic(configPath, updated);
        return new McpClientMutationResult(InspectCodex(), backup);
    }

    private McpClientMutationResult RemoveCodex()
    {
        var configPath = Path.Combine(env.UserProfile, ".codex", "config.toml");
        if (!File.Exists(configPath))
            return new McpClientMutationResult(InspectCodex(), null);
        var existing = File.ReadAllText(configPath, Encoding.UTF8);
        var (updated, removed) = CodexTomlConfig.Remove(existing);
        string? backup = null;
        if (removed)
        {
            backup = BackupIfExists(configPath);
            WriteFileAtomic(configPath, updated);
        }
        return new McpClientMutationResult(InspectCodex(), backup);
    }

    private McpClientInfo InspectJsonClient(McpClientId id, string displayName, string configPath, string rootKey, Func<bool> detect)
    {
        if (!File.Exists(configPath))
        {
            var detected = detect();
            return new McpClientInfo(id, displayName, configPath, detected,
                detected ? McpClientStatus.NotConfigured : McpClientStatus.NotInstalled,
                null, null, null, SupportsSidebar: false);
        }

        try
        {
            var raw = File.ReadAllText(configPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return new McpClientInfo(id, displayName, configPath, true,
                    McpClientStatus.NotConfigured, null, null, null, SupportsSidebar: false);
            }
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new McpClientInfo(id, displayName, configPath, true,
                    McpClientStatus.ConfigInvalid, null, null, "Configuration root must be a JSON object.", SupportsSidebar: false);
            }
            if (!doc.RootElement.TryGetProperty(rootKey, out var servers) || servers.ValueKind != JsonValueKind.Object ||
                !servers.TryGetProperty(ServerKey, out var entry))
            {
                return new McpClientInfo(id, displayName, configPath, true,
                    McpClientStatus.NotConfigured, null, null, null, SupportsSidebar: false);
            }
            if (entry.ValueKind != JsonValueKind.Object)
            {
                return new McpClientInfo(id, displayName, configPath, true,
                    McpClientStatus.ConfigInvalid, null, null, $"Entry '{rootKey}.{ServerKey}' must be a JSON object.", SupportsSidebar: false);
            }

            var command = entry.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.String ? cmd.GetString() : null;
            var args = ReadStringArray(entry, "args");
            bool vsCodeTypeOk = id != McpClientId.VsCode ||
                (entry.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && string.Equals(t.GetString(), "stdio", StringComparison.OrdinalIgnoreCase));
            var status = vsCodeTypeOk && MatchesTarget(command, args) ? McpClientStatus.Connected : McpClientStatus.UpdateAvailable;
            return new McpClientInfo(id, displayName, configPath, true, status, command, null, null, SupportsSidebar: false);
        }
        catch (Exception ex)
        {
            return new McpClientInfo(id, displayName, configPath, true,
                McpClientStatus.ConfigInvalid, null, null, ex.Message, SupportsSidebar: false);
        }
    }

    private McpClientMutationResult InstallJsonClient(McpClientId id, string configPath, string rootKey, bool includeStdioType)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        JsonObject root;
        if (File.Exists(configPath))
        {
            var raw = File.ReadAllText(configPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw))
            {
                root = new JsonObject();
            }
            else
            {
                var parsed = JsonNode.Parse(raw) as JsonObject
                    ?? throw new InvalidDataException($"Configuration file '{configPath}' does not contain a JSON object at the root.");
                root = parsed;
            }
        }
        else
        {
            root = new JsonObject();
        }

        if (root[rootKey] is not JsonObject servers)
        {
            if (root[rootKey] is not null)
                throw new InvalidDataException($"Property '{rootKey}' in '{configPath}' is not a JSON object.");
            servers = new JsonObject();
            root[rootKey] = servers;
        }

        var serverEntry = new JsonObject();
        if (includeStdioType) serverEntry["type"] = "stdio";
        serverEntry["command"] = executablePath;
        serverEntry["args"] = new JsonArray("--profile", profileDirectory);
        servers[ServerKey] = serverEntry;

        string? backup = BackupIfExists(configPath);
        WriteFileAtomic(configPath, root.ToJsonString(WriteJsonOptions) + "\n");
        return new McpClientMutationResult(Inspect(id), backup);
    }

    private McpClientMutationResult RemoveJsonClient(McpClientId id, string configPath, string rootKey)
    {
        if (!File.Exists(configPath))
            return new McpClientMutationResult(Inspect(id), null);

        var raw = File.ReadAllText(configPath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(raw))
            return new McpClientMutationResult(Inspect(id), null);

        var root = JsonNode.Parse(raw) as JsonObject
            ?? throw new InvalidDataException($"Configuration file '{configPath}' does not contain a JSON object at the root.");

        string? backup = null;
        if (root[rootKey] is JsonObject servers && servers.Remove(ServerKey))
        {
            backup = BackupIfExists(configPath);
            WriteFileAtomic(configPath, root.ToJsonString(WriteJsonOptions) + "\n");
        }
        return new McpClientMutationResult(Inspect(id), backup);
    }

    private bool MatchesTarget(string? command, IReadOnlyList<string>? args)
    {
        if (string.IsNullOrWhiteSpace(command) || !SamePath(command, executablePath))
            return false;
        if (args is null) return false;
        if (args.Count == 2 && string.Equals(args[0], "--profile", StringComparison.Ordinal) && SamePath(args[1], profileDirectory))
            return true;
        if (args.Count == 0 && SamePath(profileDirectory, Path.Combine(env.LocalAppData, "FileAssistant")))
            return true;
        return false;
    }

    private bool MatchesStagedAntigravityRuntime(string pluginDir, string? command, string? cwd, IReadOnlyList<string>? args, out string? stagedExe)
    {
        stagedExe = null;
        if (string.IsNullOrWhiteSpace(command) || string.IsNullOrWhiteSpace(cwd) || args is null)
            return false;
        if (!command.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase))
            return false;
        var resolvedCwd = cwd.Replace("${PLUGIN_ROOT}", pluginDir, StringComparison.Ordinal).Replace('/', Path.DirectorySeparatorChar);
        var candidate = Path.Combine(resolvedCwd, "FileKite.McpServer.exe");
        if (!args.Any(a => a.Contains("FileKite.McpServer.exe", StringComparison.OrdinalIgnoreCase)) || !File.Exists(candidate))
            return false;
        if (!SamePath(profileDirectory, Path.Combine(env.LocalAppData, "FileAssistant")))
            return false;
        stagedExe = Path.GetFullPath(candidate);
        return true;
    }

    private static IReadOnlyList<string>? ReadStringArray(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return [];
        if (prop.ValueKind != JsonValueKind.Array) return null;
        var items = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) return null;
            items.Add(item.GetString()!);
        }
        return items;
    }

    private static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? BackupIfExists(string path)
    {
        if (!File.Exists(path)) return null;
        var backup = path + ".filekite.bak";
        if (File.Exists(backup))
        {
            var attrs = File.GetAttributes(backup);
            const FileAttributes blocked = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
            if ((attrs & blocked) != 0)
                File.SetAttributes(backup, attrs & ~blocked);
        }
        File.Copy(path, backup, overwrite: true);
        return backup;
    }

    private static void WriteFileAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, content, Utf8NoBom);
            if (File.Exists(path)) File.Replace(temp, path, destinationBackupFileName: null);
            else File.Move(temp, path);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    private static void DeleteDirectoryResilient(string directory)
    {
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4) { Thread.Sleep(150 * attempt); }
            catch (UnauthorizedAccessException) when (attempt < 4) { Thread.Sleep(150 * attempt); }
        }
        foreach (var file in new[] { "mcp_config.json", "plugin.json" })
        {
            var full = Path.Combine(directory, file);
            if (File.Exists(full)) File.Delete(full);
        }
        var skillsDir = Path.Combine(directory, "skills");
        if (Directory.Exists(skillsDir))
        {
            try { Directory.Delete(skillsDir, recursive: true); } catch { }
        }
    }

    private static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');

    private static (string PluginJson, string Version, string SkillMarkdown) LoadEmbeddedAntigravity()
    {
        var asm = Assembly.GetExecutingAssembly();
        var pluginJson = ReadResource(asm, AntigravityPluginResource);
        var skillMd = ReadResource(asm, AntigravitySkillResource);
        string version = "2.0.0";
        using var doc = JsonDocument.Parse(pluginJson);
        if (doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
            version = s;
        return (pluginJson, version, skillMd);
    }

    private static string ReadResource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource '{name}'.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
