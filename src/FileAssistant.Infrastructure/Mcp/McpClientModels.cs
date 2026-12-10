using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;

namespace FileAssistant.Infrastructure.Mcp;

public enum McpClientId
{
    Antigravity,
    Codex,
    ClaudeCode,
    GeminiCli,
    Cursor,
    Windsurf,
    VsCode,
    ClaudeDesktop,
    Dsh,
    Trae,
    WorkBuddy
}

public enum McpClientStatus
{
    NotInstalled,
    NotConfigured,
    Connected,
    UpdateAvailable,
    ConfigInvalid,
    NeedsRepair
}

public sealed record McpClientInfo(
    McpClientId Id,
    string DisplayName,
    string ConfigPath,
    bool IsDetected,
    McpClientStatus Status,
    string? ConfiguredCommand,
    string? ConfiguredVersion,
    string? ErrorDetail,
    bool SupportsSidebar);

public sealed record McpClientMutationResult(
    McpClientInfo Client,
    string? BackupPath);

public sealed record McpServerProbeResult(
    bool Success,
    string? ServerName,
    string? ServerVersion,
    int ToolCount,
    long ElapsedMs,
    string? Error);

public sealed record DshYamlInstallResult(
    string ConfigPath,
    string? BackupPath,
    bool ReplacedExisting);

public sealed record McpClientEnvironment(
    string UserProfile,
    string AppData,
    string LocalAppData,
    Func<string, bool> CommandExists,
    Func<string, bool>? AppInstalled = null)
{
    private const long CacheTtlMs = 30_000;
    private static readonly object cacheGate = new();
    private static HashSet<string>? cachedPathCommands;
    private static string? cachedPathEnv;
    private static long pathCommandsLoadedTick;

    public static McpClientEnvironment Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ExistsOnPath,
        HasInstalledDisplayName);

    public bool IsAppInstalled(params string[] keywords)
    {
        if (AppInstalled is null || keywords.Length == 0) return false;
        foreach (var keyword in keywords)
        {
            if (!string.IsNullOrWhiteSpace(keyword) && AppInstalled(keyword))
                return true;
        }
        return false;
    }

    private static bool HasInstalledDisplayName(string keyword)
    {
        foreach (var entry in Windows.InstalledAppsSnapshot.ReadCached())
        {
            if (entry.DisplayName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ExistsOnPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return false;
        HashSet<string> stems;
        var now = Environment.TickCount64;
        lock (cacheGate)
        {
            if (cachedPathCommands is null || cachedPathEnv != pathEnv || now - pathCommandsLoadedTick >= CacheTtlMs)
            {
                cachedPathCommands = IndexPathCommands(pathEnv);
                cachedPathEnv = pathEnv;
                pathCommandsLoadedTick = now;
            }
            stems = cachedPathCommands;
        }
        return stems.Contains(command);
    }

    private static HashSet<string> IndexPathCommands(string pathEnv)
    {
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');
            if (dir.Length == 0) continue;
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var ext = Path.GetExtension(file);
                    if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase))
                    {
                        stems.Add(Path.GetFileNameWithoutExtension(file));
                    }
                }
            }
            catch
            {
                // Ignore inaccessible or malformed PATH directories.
            }
        }
        return stems;
    }
}
