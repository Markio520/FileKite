using System.Text;
using System.Text.Json;
using FileAssistant.Infrastructure.Mcp;

namespace FileAssistant.Infrastructure.Tests;

public sealed class McpClientIntegratorTests : IDisposable
{
    private readonly string root;
    private readonly string userProfile;
    private readonly string appData;
    private readonly string localAppData;
    private readonly string executable;
    private readonly string profileDir;
    private readonly HashSet<string> commands = new(StringComparer.OrdinalIgnoreCase);

    public McpClientIntegratorTests()
    {
        root = Path.Combine(Path.GetTempPath(), "FileKite-McpIntegrator-" + Guid.NewGuid().ToString("N"));
        userProfile = Path.Combine(root, "User");
        appData = Path.Combine(userProfile, "AppData", "Roaming");
        localAppData = Path.Combine(userProfile, "AppData", "Local");
        var appDir = Path.Combine(root, "纸鸢 FileKite");
        executable = Path.Combine(appDir, "FileKite.McpServer.exe");
        profileDir = Path.Combine(localAppData, "FileAssistant");

        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(profileDir);
        File.WriteAllText(executable, "stub");
    }

    private McpClientIntegrator CreateIntegrator(string? customExecutable = null, string? customProfile = null) =>
        new(customExecutable ?? executable, customProfile ?? profileDir,
            new McpClientEnvironment(userProfile, appData, localAppData, cmd => commands.Contains(cmd)));

    [Fact]
    public void InspectAll_DetectsInstalledClientsByDirectoryAndPath()
    {
        Directory.CreateDirectory(Path.Combine(userProfile, ".gemini", "config"));
        Directory.CreateDirectory(Path.Combine(userProfile, ".codex"));
        commands.Add("claude");

        var all = CreateIntegrator().InspectAll();
        Assert.Equal(11, all.Count);

        var byId = all.ToDictionary(x => x.Id);
        Assert.True(byId[McpClientId.Antigravity].IsDetected);
        Assert.Equal(McpClientStatus.NotConfigured, byId[McpClientId.Antigravity].Status);
        Assert.True(byId[McpClientId.Codex].IsDetected);
        Assert.Equal(McpClientStatus.NotConfigured, byId[McpClientId.Codex].Status);
        Assert.True(byId[McpClientId.ClaudeCode].IsDetected);
        Assert.Equal(McpClientStatus.NotConfigured, byId[McpClientId.ClaudeCode].Status);

        Assert.False(byId[McpClientId.Dsh].IsDetected);
        Assert.False(byId[McpClientId.Trae].IsDetected);
        Assert.False(byId[McpClientId.WorkBuddy].IsDetected);
        Assert.False(byId[McpClientId.GeminiCli].IsDetected);
        Assert.False(byId[McpClientId.Cursor].IsDetected);
        Assert.Equal(McpClientStatus.NotInstalled, byId[McpClientId.Cursor].Status);
        Assert.False(byId[McpClientId.Windsurf].IsDetected);
        Assert.False(byId[McpClientId.VsCode].IsDetected);
        Assert.False(byId[McpClientId.ClaudeDesktop].IsDetected);
    }

    [Fact]
    public void GeminiCli_Windsurf_DshYaml_AndAutoSyncOutdated_WorkCleanly()
    {
        commands.Add("gemini");
        Directory.CreateDirectory(Path.Combine(userProfile, ".codeium", "windsurf"));

        var integrator = CreateIntegrator();
        Assert.True(integrator.Inspect(McpClientId.GeminiCli).IsDetected);
        Assert.True(integrator.Inspect(McpClientId.Windsurf).IsDetected);

        var gRes = integrator.InstallOrUpdate(McpClientId.GeminiCli);
        Assert.Equal(McpClientStatus.Connected, gRes.Client.Status);
        Assert.True(File.Exists(Path.Combine(userProfile, ".gemini", "settings.json")));

        var wRes = integrator.InstallOrUpdate(McpClientId.Windsurf);
        Assert.Equal(McpClientStatus.Connected, wRes.Client.Status);
        Assert.True(File.Exists(Path.Combine(userProfile, ".codeium", "windsurf", "mcp_config.json")));

        // Moving FileKite -> SyncOutdatedConnected updates ONLY already-connected clients, not undetected ones.
        var movedExe = Path.Combine(root, "Relocated", "FileKite.McpServer.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(movedExe)!);
        File.WriteAllText(movedExe, "stub");
        var moved = CreateIntegrator(customExecutable: movedExe);
        var synced = moved.SyncOutdatedConnected();
        Assert.Equal(2, synced.Count);
        Assert.All(synced, s => Assert.Equal(McpClientStatus.Connected, s.Client.Status));
        Assert.Equal(McpClientStatus.NotInstalled, moved.Inspect(McpClientId.Cursor).Status);

        // DSH cordis.yml upsert & replace
        var cordisPath = Path.Combine(root, "cordis.yml");
        File.WriteAllText(cordisPath, "plugins:\n  - id: other-tool\n    name: '@org/other'\n", new UTF8Encoding(false));
        var added = moved.InstallDshYaml(cordisPath);
        Assert.False(added.ReplacedExisting);
        Assert.True(File.Exists(cordisPath + ".filekite.bak"));
        var yaml1 = File.ReadAllText(cordisPath, Encoding.UTF8);
        Assert.Contains("id: other-tool", yaml1);
        Assert.Contains("id: mcp-filekite", yaml1);
        Assert.Contains("Relocated", yaml1);

        var replaced = CreateIntegrator().InstallDshYaml(cordisPath);
        Assert.True(replaced.ReplacedExisting);
        var yaml2 = File.ReadAllText(cordisPath, Encoding.UTF8);
        Assert.Equal(1, yaml2.Split("id: mcp-filekite").Length - 1);
        Assert.Contains("id: other-tool", yaml2);
        Assert.DoesNotContain("Relocated", yaml2);
    }

    [Fact]
    public void Antigravity_InstallUpdateAndRemove_ManagesPluginBundleSafely()
    {
        Directory.CreateDirectory(Path.Combine(userProfile, ".gemini", "config"));
        var integrator = CreateIntegrator();

        var installed = integrator.InstallOrUpdate(McpClientId.Antigravity);
        Assert.Equal(McpClientStatus.Connected, installed.Client.Status);
        Assert.Equal(McpClientIntegrator.BundledAntigravityVersion, installed.Client.ConfiguredVersion);

        var pluginDir = Path.Combine(userProfile, ".gemini", "config", "plugins", "filekite");
        Assert.True(File.Exists(Path.Combine(pluginDir, "plugin.json")));
        Assert.True(File.Exists(Path.Combine(pluginDir, "skills", "filekite-advisor", "SKILL.md")));

        var mcpBytes = File.ReadAllBytes(Path.Combine(pluginDir, "mcp_config.json"));
        Assert.False(mcpBytes.Length >= 3 && mcpBytes[0] == 0xEF && mcpBytes[1] == 0xBB && mcpBytes[2] == 0xBF);
        using (var doc = JsonDocument.Parse(mcpBytes))
        {
            var entry = doc.RootElement.GetProperty("mcpServers").GetProperty("filekite");
            Assert.Equal(executable, entry.GetProperty("command").GetString());
            Assert.Equal(["--profile", profileDir], entry.GetProperty("args").EnumerateArray().Select(x => x.GetString()!).ToArray());
        }

        // Moving FileKite to a new folder should flag UpdateAvailable.
        var movedExe = Path.Combine(root, "Moved", "FileKite.McpServer.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(movedExe)!);
        File.WriteAllText(movedExe, "stub");
        var movedIntegrator = CreateIntegrator(customExecutable: movedExe);
        Assert.Equal(McpClientStatus.UpdateAvailable, movedIntegrator.Inspect(McpClientId.Antigravity).Status);

        var updated = movedIntegrator.InstallOrUpdate(McpClientId.Antigravity);
        Assert.Equal(McpClientStatus.Connected, updated.Client.Status);
        Assert.NotNull(updated.BackupPath);
        Assert.True(File.Exists(updated.BackupPath!));

        var removed = movedIntegrator.Remove(McpClientId.Antigravity);
        Assert.Equal(McpClientStatus.NotConfigured, removed.Client.Status);
        Assert.False(Directory.Exists(pluginDir));
    }

    [Fact]
    public void Antigravity_RecognizesStagedPluginRuntimeAsConnected()
    {
        var pluginDir = Path.Combine(userProfile, ".gemini", "config", "plugins", "filekite");
        var stagedDir = Path.Combine(pluginDir, "server", "abc123");
        Directory.CreateDirectory(stagedDir);
        File.WriteAllText(Path.Combine(stagedDir, "FileKite.McpServer.exe"), "stub");

        // Install first to get matching plugin.json & SKILL.md, then rewrite mcp_config.json to staged cmd.exe format.
        var integrator = CreateIntegrator();
        integrator.InstallOrUpdate(McpClientId.Antigravity);
        File.WriteAllText(Path.Combine(pluginDir, "mcp_config.json"), """
        {
          "mcpServers": {
            "filekite": {
              "command": "cmd.exe",
              "cwd": "${PLUGIN_ROOT}/server/abc123",
              "args": ["/d", "/c", ".\\FileKite.McpServer.exe"]
            }
          }
        }
        """, new UTF8Encoding(false));

        var inspected = integrator.Inspect(McpClientId.Antigravity);
        Assert.Equal(McpClientStatus.Connected, inspected.Status);
        Assert.Equal(Path.Combine(stagedDir, "FileKite.McpServer.exe"), inspected.ConfiguredCommand);
    }

    [Fact]
    public void Codex_UpsertUpdateAndRemove_PreservesCommentsAndOtherServers()
    {
        var codexDir = Path.Combine(userProfile, ".codex");
        Directory.CreateDirectory(codexDir);
        var configPath = Path.Combine(codexDir, "config.toml");
        var initial = "# User Codex config\r\nmodel = \"gpt-5\"\r\n\r\n[mcp_servers.blender]\r\ncommand = 'D:\\Blender\\mcp.exe'\r\n\r\n[windows]\r\nsandbox = \"workspace-write\"\r\n";
        File.WriteAllText(configPath, initial, new UTF8Encoding(false));

        var integrator = CreateIntegrator();
        Assert.Equal(McpClientStatus.NotConfigured, integrator.Inspect(McpClientId.Codex).Status);

        var installed = integrator.InstallOrUpdate(McpClientId.Codex);
        Assert.Equal(McpClientStatus.Connected, installed.Client.Status);
        Assert.True(File.Exists(configPath + ".filekite.bak"));

        var afterInstall = File.ReadAllText(configPath, Encoding.UTF8);
        Assert.Contains("# User Codex config", afterInstall);
        Assert.Contains("[mcp_servers.blender]", afterInstall);
        Assert.Contains("[windows]", afterInstall);
        Assert.Contains("[mcp_servers.filekite]", afterInstall);
        Assert.Contains("\r\n", afterInstall);

        // Simulate stale literal-quoted entry + multiline args -> UpdateAvailable -> Update preserves rest.
        var stale = "# Keep me\r\n[mcp_servers.filekite]\r\ncommand = 'C:\\Old\\FileKite.McpServer.exe'\r\nargs = [\r\n  '--profile',\r\n  'C:\\Old\\Profile'\r\n]\r\n\r\n[mcp_servers.blender]\r\ncommand = 'D:\\Blender\\mcp.exe'\r\n";
        File.WriteAllText(configPath, stale, new UTF8Encoding(false));
        Assert.Equal(McpClientStatus.UpdateAvailable, integrator.Inspect(McpClientId.Codex).Status);

        var updated = integrator.InstallOrUpdate(McpClientId.Codex);
        Assert.Equal(McpClientStatus.Connected, updated.Client.Status);
        Assert.Contains("[mcp_servers.blender]", File.ReadAllText(configPath, Encoding.UTF8));

        // Remove only [mcp_servers.filekite]
        var removed = integrator.Remove(McpClientId.Codex);
        Assert.Equal(McpClientStatus.NotConfigured, removed.Client.Status);
        var afterRemove = File.ReadAllText(configPath, Encoding.UTF8);
        Assert.DoesNotContain("[mcp_servers.filekite]", afterRemove);
        Assert.Contains("# Keep me", afterRemove);
        Assert.Contains("[mcp_servers.blender]", afterRemove);
    }

    [Fact]
    public void JsonClients_MergeAndRemove_PreserveExistingSettingsAndHandleInvalidJson()
    {
        // Claude Code (.claude.json)
        var claudePath = Path.Combine(userProfile, ".claude.json");
        File.WriteAllText(claudePath, """{"userID":"u-1","mcpServers":{"other":{"command":"other.exe"}}}""", new UTF8Encoding(false));

        // VS Code (servers key + type: stdio)
        var vsCodeDir = Path.Combine(appData, "Code", "User");
        Directory.CreateDirectory(vsCodeDir);
        var vsCodePath = Path.Combine(vsCodeDir, "mcp.json");
        File.WriteAllText(vsCodePath, """{"servers":{"existing":{"type":"stdio","command":"a.exe"}}}""", new UTF8Encoding(false));

        // Cursor with broken JSON
        var cursorDir = Path.Combine(userProfile, ".cursor");
        Directory.CreateDirectory(cursorDir);
        var cursorPath = Path.Combine(cursorDir, "mcp.json");
        File.WriteAllText(cursorPath, "{ broken json", new UTF8Encoding(false));

        var integrator = CreateIntegrator();
        Assert.Equal(McpClientStatus.ConfigInvalid, integrator.Inspect(McpClientId.Cursor).Status);

        var batch = integrator.InstallOrUpdateDetected();
        Assert.Equal(2, batch.Count);
        Assert.Contains(batch, r => r.Client.Id == McpClientId.ClaudeCode && r.Client.Status == McpClientStatus.Connected);
        Assert.Contains(batch, r => r.Client.Id == McpClientId.VsCode && r.Client.Status == McpClientStatus.Connected);

        // Broken Cursor config must remain untouched
        Assert.Equal("{ broken json", File.ReadAllText(cursorPath, Encoding.UTF8));

        using (var claudeDoc = JsonDocument.Parse(File.ReadAllText(claudePath, Encoding.UTF8)))
        {
            Assert.Equal("u-1", claudeDoc.RootElement.GetProperty("userID").GetString());
            Assert.Equal("other.exe", claudeDoc.RootElement.GetProperty("mcpServers").GetProperty("other").GetProperty("command").GetString());
            var fk = claudeDoc.RootElement.GetProperty("mcpServers").GetProperty("filekite");
            Assert.Equal("stdio", fk.GetProperty("type").GetString());
            Assert.Equal(executable, fk.GetProperty("command").GetString());
        }

        using (var vsDoc = JsonDocument.Parse(File.ReadAllText(vsCodePath, Encoding.UTF8)))
        {
            Assert.Equal("a.exe", vsDoc.RootElement.GetProperty("servers").GetProperty("existing").GetProperty("command").GetString());
            var fk = vsDoc.RootElement.GetProperty("servers").GetProperty("filekite");
            Assert.Equal("stdio", fk.GetProperty("type").GetString());
            Assert.Equal(executable, fk.GetProperty("command").GetString());
        }

        var removedClaude = integrator.Remove(McpClientId.ClaudeCode);
        Assert.Equal(McpClientStatus.NotConfigured, removedClaude.Client.Status);
        using (var claudeDoc = JsonDocument.Parse(File.ReadAllText(claudePath, Encoding.UTF8)))
        {
            Assert.False(claudeDoc.RootElement.GetProperty("mcpServers").TryGetProperty("filekite", out _));
            Assert.True(claudeDoc.RootElement.GetProperty("mcpServers").TryGetProperty("other", out _));
        }
    }

    [Fact]
    public void Dsh_DesktopPatch_DetectsLegacyBareEntry_RepairsWithInsert_AndRemovesCleanly()
    {
        var desktopDir = Path.Combine(userProfile, ".dsh", "profiles", "desktop");
        Directory.CreateDirectory(desktopDir);
        var patchPath = Path.Combine(desktopDir, "cordis.patch.yml");
        var legacyYaml = """
            - id: agent-default-model
              name: "@deepseek-ai/dsh-agent-default-model"
              config:
                provider: ds

            - id: mcp-filekite
              name: "@deepseek-ai/dsh-mcp-client"
              config:
                serverName: filekite
                transport: stdio
                toolCallTimeoutMs: 300000
                command: C:\Old\FileKite.McpServer.exe
                args:
                  - --profile
                  - C:\Old\Profile
            """;
        File.WriteAllText(patchPath, legacyYaml + "\n", new UTF8Encoding(false));

        var integrator = CreateIntegrator();
        var inspected = integrator.Inspect(McpClientId.Dsh);
        Assert.True(inspected.IsDetected);
        Assert.Equal(patchPath, inspected.ConfigPath);
        Assert.Equal(McpClientStatus.NeedsRepair, inspected.Status);

        var repaired = integrator.InstallOrUpdate(McpClientId.Dsh);
        Assert.Equal(McpClientStatus.Connected, repaired.Client.Status);
        Assert.True(File.Exists(patchPath + ".filekite.bak"));

        var updatedYaml = File.ReadAllText(patchPath, Encoding.UTF8);
        Assert.Contains("- id: agent-default-model", updatedYaml);
        Assert.Contains("- insert:", updatedYaml);
        Assert.Contains("    - id: mcp-filekite", updatedYaml);
        Assert.Contains("cwd:", updatedYaml);
        Assert.DoesNotContain(@"C:\Old\FileKite.McpServer.exe", updatedYaml);
        Assert.Equal(1, updatedYaml.Split("id: mcp-filekite").Length - 1);

        var removed = integrator.Remove(McpClientId.Dsh);
        Assert.Equal(McpClientStatus.NotConfigured, removed.Client.Status);
        var afterRemove = File.ReadAllText(patchPath, Encoding.UTF8);
        Assert.Contains("- id: agent-default-model", afterRemove);
        Assert.DoesNotContain("mcp-filekite", afterRemove);
        Assert.DoesNotContain("- insert:", afterRemove);
    }

    [Fact]
    public void TraeCn_AndWorkBuddy_DetectInstallAndRemoveCleanly()
    {
        Directory.CreateDirectory(Path.Combine(appData, "Trae CN", "User"));
        Directory.CreateDirectory(Path.Combine(userProfile, ".workbuddy"));

        var integrator = CreateIntegrator();
        var trae = integrator.Inspect(McpClientId.Trae);
        var wb = integrator.Inspect(McpClientId.WorkBuddy);
        Assert.True(trae.IsDetected);
        Assert.Equal("Trae CN", trae.DisplayName);
        Assert.Equal(McpClientStatus.NotConfigured, trae.Status);
        Assert.True(wb.IsDetected);
        Assert.Equal(McpClientStatus.NotConfigured, wb.Status);

        var batch = integrator.InstallOrUpdateDetected();
        Assert.Equal(2, batch.Count);
        Assert.Equal(McpClientStatus.Connected, integrator.Inspect(McpClientId.Trae).Status);
        Assert.Equal(McpClientStatus.Connected, integrator.Inspect(McpClientId.WorkBuddy).Status);

        Assert.Equal(McpClientStatus.NotConfigured, integrator.Remove(McpClientId.Trae).Client.Status);
        Assert.Equal(McpClientStatus.NotConfigured, integrator.Remove(McpClientId.WorkBuddy).Client.Status);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
