using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FileAssistant.Infrastructure.Windows;

internal sealed record InstalledAppEntry(
    string DisplayName,
    string DisplayNameTrimmed,
    string Publisher,
    string PublisherTrimmed,
    string? InstallLocation,
    string? DisplayIcon,
    string? UninstallString);

/// <summary>
/// Lightweight, reflection-free 4-view Windows Uninstall Registry snapshot with short-lived caching.
/// Shared by DuplicatePathPolicy, McpClientModels, and McpServer PathEvidence (eliminating McpServer's dependency on BcuCore).
/// </summary>
internal static partial class InstalledAppsSnapshot
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const long CacheTtlMs = 45_000;
    private static readonly object Gate = new();
    private static InstalledAppEntry[]? cached;
    private static long cachedTick;

    public static InstalledAppEntry[] ReadCached()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var now = Environment.TickCount64;
        lock (Gate)
        {
            if (cached is not null && now - cachedTick < CacheTtlMs)
                return cached;
        }
        var fresh = ReadFresh();
        lock (Gate)
        {
            cached = fresh;
            cachedTick = Environment.TickCount64;
        }
        return fresh;
    }

    public static InstalledAppEntry[] ReadFresh()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var list = new List<InstalledAppEntry>(128);
        var seen = new HashSet<(string Name, string? Location, string? Uninstall)> ();
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(UninstallKey);
                if (uninstall is null) continue;
                foreach (var subName in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = uninstall.OpenSubKey(subName);
                        if (sub is null) continue;
                        if (IsWindowsUpdateEntry(sub, subName)) continue;
                        if (sub.GetValue("DisplayName") is not string rawName || string.IsNullOrWhiteSpace(rawName))
                            continue;
                        var displayName = rawName.Trim();
                        var publisher = (sub.GetValue("Publisher") as string)?.Trim() ?? string.Empty;
                        var installLoc = sub.GetValue("InstallLocation") as string;
                        var displayIcon = sub.GetValue("DisplayIcon") as string;
                        var uninstallStr = sub.GetValue("UninstallString") as string;
                        if (!seen.Add((displayName, installLoc, uninstallStr))) continue;
                        list.Add(new(
                            displayName,
                            TrimApplicationName(displayName),
                            publisher,
                            TrimPublisherName(publisher),
                            installLoc,
                            displayIcon,
                            uninstallStr));
                    }
                    catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException) { }
        }
        return list.ToArray();
    }

    private static bool IsWindowsUpdateEntry(RegistryKey sub, string keyName)
    {
        if (sub.GetValue("ParentKeyName") is string parent && !string.IsNullOrWhiteSpace(parent)) return true;
        if (sub.GetValue("ReleaseType") is string rel &&
            (rel.Contains("Update", StringComparison.OrdinalIgnoreCase) || rel.Contains("Hotfix", StringComparison.OrdinalIgnoreCase)))
            return true;
        return KbKeyRegex().IsMatch(keyName);
    }

    internal static string TrimApplicationName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        var trimmed = TrailingArchOrVersionRegex().Replace(name, string.Empty).Trim();
        return trimmed.Length > 0 ? trimmed : name;
    }

    internal static string TrimPublisherName(string publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher)) return string.Empty;
        var trimmed = PublisherSuffixRegex().Replace(publisher, string.Empty).Trim(' ', ',', '.');
        return trimmed.Length > 0 ? trimmed : publisher;
    }

    [GeneratedRegex(@"^KB\d{5,}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KbKeyRegex();

    [GeneratedRegex(@"(\s+\(?(?:64-bit|32-bit|x64|x86|arm64)\)?|\s+v?\d+(?:\.\d+){1,4}(?:-[A-Za-z0-9.]+)?)+\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingArchOrVersionRegex();

    [GeneratedRegex(@"\b(?:Inc\.?|LLC|Ltd\.?|Corp\.?|Corporation|Co\.?,?\s*Ltd\.?|GmbH|S\.A\.?R\.?L\.?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublisherSuffixRegex();
}
