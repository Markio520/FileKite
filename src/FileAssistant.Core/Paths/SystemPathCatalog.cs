using System.Collections.Frozen;

namespace FileAssistant.Core.Paths;

/// <summary>
/// Canonical Windows boot/system locations, volume-managed folders, and package/VCS cache directory names.
/// </summary>
public static class SystemPathCatalog
{
    public static FrozenSet<string> CriticalBootRootEntries { get; } = new[]
    {
        "Windows", "Windows.old", "Boot", "EFI", "Recovery",
        "bootmgr", "bootnxt", "ntldr",
        "pagefile.sys", "swapfile.sys", "hiberfil.sys", "DumpStack.log.tmp",
        "$WinREAgent", "$WINDOWS.~BT", "$WINDOWS.~WS"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static FrozenSet<string> VolumeSystemDirectories { get; } = new[]
    {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData",
        "Recovery", "Boot", "EFI", "$WinREAgent", "$WINDOWS.~BT", "$WINDOWS.~WS", "$GetCurrent", "PerfLogs",
        "$SysReset", "Config.Msi", "MSOCache"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static FrozenSet<string> VolumeManagedSegmentNames { get; } = new[]
    {
        "$Recycle.Bin", "System Volume Information", "WindowsApps"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static FrozenSet<string> DuplicateManagedSegmentNames { get; } = new[]
    {
        "$Recycle.Bin", "System Volume Information", "WindowsApps", "WpSystem", "XboxGames",
        ".git", ".svn", ".hg", "node_modules", "site-packages", ".venv", ".nuget", ".gradle",
        "steamapps", ".vs", ".dotnet", ".rustup", ".cargo", ".m2"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static FrozenSet<string> DevelopmentCacheNames { get; } = new[]
    {
        "node_modules", ".git", ".svn", ".hg", ".cache", "bin", "obj",
        ".gradle", ".nuget", ".venv", "site-packages", "__pycache__", ".vs", ".cargo", ".m2"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool ContainsManagedSegment(ReadOnlySpan<char> fullPath, FrozenSet<string> segmentSet)
    {
        var lookup = segmentSet.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var range in fullPath.Split(Path.DirectorySeparatorChar))
        {
            var part = fullPath[range];
            if (!part.IsEmpty && lookup.Contains(part)) return true;
        }
        return false;
    }

    public static bool IsCriticalBootRootChild(ReadOnlySpan<char> fullPath, ReadOnlySpan<char> rootPath)
    {
        if (fullPath.Length <= rootPath.Length) return false;
        var relative = fullPath[rootPath.Length..].TrimStart(Path.DirectorySeparatorChar);
        if (relative.IsEmpty) return false;
        int sep = relative.IndexOf(Path.DirectorySeparatorChar);
        var first = sep < 0 ? relative : relative[..sep];
        return CriticalBootRootEntries.GetAlternateLookup<ReadOnlySpan<char>>().Contains(first);
    }
}
