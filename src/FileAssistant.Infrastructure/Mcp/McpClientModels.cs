using System;
using System.IO;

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
    ClaudeDesktop
}

public enum McpClientStatus
{
    NotInstalled,
    NotConfigured,
    Connected,
    UpdateAvailable,
    ConfigInvalid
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
    Func<string, bool> CommandExists)
{
    public static McpClientEnvironment Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ExistsOnPath);

    private static bool ExistsOnPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return false;
        string[] extensions = [".exe", ".cmd", ".bat", ""];
        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');
            if (dir.Length == 0) continue;
            foreach (var ext in extensions)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir, command + ext))) return true;
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }
        return false;
    }
}
