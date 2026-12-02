using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using FileAssistant.Infrastructure.Cleanup;
using Klocman.Tools;
using UninstallTools;

namespace FileAssistant.CleanupHost;

internal sealed partial class BcuSoftwareEngine
{
    private static string? GetSteamManifest(ApplicationUninstallerEntry entry, string directory)
    {
        const string prefix = "Steam App ";
        var key = entry.RegistryKeyName;
        if (key is null || !key.StartsWith(prefix, StringComparison.Ordinal) ||
            !uint.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0 ||
            !ProcessStartCommand.TryParse(entry.UninstallString, out var command) ||
            !string.Equals(Path.GetFileName(command.FileName), "steam.exe", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(command.Arguments.Trim(), $"steam://uninstall/{id}", StringComparison.OrdinalIgnoreCase))
            return null;
        var common = Directory.GetParent(directory);
        if (common?.Name.Equals("common", StringComparison.OrdinalIgnoreCase) != true ||
            common.Parent is not { } apps || !apps.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.Combine(apps.FullName, $"appmanifest_{id}.acf");
    }

    private static bool IsSteamClientRoot(ApplicationUninstallerEntry other, string location, ApplicationUninstallerEntry target) =>
        string.Equals(other.RegistryKeyName, "Steam", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.Combine(location, "steam.exe"), LocalPath(CommandPath(target.UninstallString)), StringComparison.OrdinalIgnoreCase);

    private static void EnsureSteamClosed()
    {
        var clients = Process.GetProcessesByName("steam");
        foreach (var client in clients) client.Dispose();
        if (clients.Length > 0) throw new IOException("请先从 Steam 菜单退出客户端，再双击卸载。");
    }

    private static void VerifySteamManifest(ApplicationUninstallerEntry entry, string directory, string manifest, CancellationToken token)
    {
        var expectedId = entry.RegistryKeyName["Steam App ".Length..];
        var appFolder = Path.GetFileName(directory);
        // Steam writes one quoted key/value pair per line. Only AppState's own fields establish ownership.
        bool matched = false;
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(manifest)!, "appmanifest_*.acf"))
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(CleanupPathPolicy.Check(file));
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 2_000_000)
                throw new IOException("无法核对 Steam 库的安装清单。");
            var lines = File.ReadAllLines(info.FullName);
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int depth = 0;
            bool shared = false;
            foreach (var line in lines.Select(line => line.Trim()).Where(line => line.Length > 0))
            {
                if (line == "{") { depth++; continue; }
                if (line == "}") { if (--depth <= 1) shared = false; continue; }
                if (depth == 1 && line.Equals("\"SharedDepots\"", StringComparison.OrdinalIgnoreCase)) shared = true;
                var pair = SteamField().Match(line);
                if (!pair.Success) continue;
                if (depth == 1 && !fields.TryAdd(pair.Groups[1].Value, pair.Groups[2].Value))
                    throw new IOException("Steam 安装清单含有重复字段。");
                if (shared && depth == 2 && pair.Groups[2].Value == expectedId &&
                    !file.Equals(manifest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("其他 Steam 应用仍在使用这个软件的共享内容。");
            }
            if (depth != 0 || lines.FirstOrDefault()?.Trim() != "\"AppState\"" ||
                !fields.TryGetValue("installdir", out var folder) || folder.Length == 0 ||
                folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder is "." or "..")
                throw new IOException("无法核对 Steam 库中的独立安装目录。");
            bool sameFolder = folder.Equals(appFolder, StringComparison.OrdinalIgnoreCase);
            if (file.Equals(manifest, StringComparison.OrdinalIgnoreCase))
            {
                if (!sameFolder || fields.GetValueOrDefault("appid") != expectedId || fields.GetValueOrDefault("StateFlags") != "4")
                    throw new IOException("Steam 安装清单与登记不一致，或软件正在更新。");
                matched = true;
            }
            else if (sameFolder) throw new IOException("其他 Steam 应用正在共用此安装目录。");
        }
        if (!matched && !FileCleanupEngine.IsGone(directory)) throw new IOException("找不到此软件的 Steam 安装清单。");
    }

    [GeneratedRegex("^\"([^\"]+)\"\\s+\"([^\"]*)\"$")]
    private static partial Regex SteamField();
}
