using System.Collections.Frozen;
using System.Text.RegularExpressions;
using FileAssistant.Core.Paths;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.Duplicates;

/// <summary>Locations where identical bytes can still belong to independent Windows or application installs.</summary>
public sealed class DuplicatePathPolicy
{
    private static FrozenSet<string> VolumeDirectories => SystemPathCatalog.VolumeSystemDirectories;
    private static FrozenSet<string> ManagedDirectories => SystemPathCatalog.DuplicateManagedSegmentNames;

    private static readonly string[] StandardLocations =
    [
        ..new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData }
            .Select(Environment.GetFolderPath).Where(p => p.Length > 0),
        FileAssistant.Core.BundledLayout.AppDirectory
    ];

    private static readonly string UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly string[] UserDataLocations =
        new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath).Where(p => p.Length > 0).ToArray();
    private static readonly string[] SharedUserFolders =
        new[] { Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }
            .Select(Environment.GetFolderPath).Where(p => p.Length > 0).ToArray();

    public static IReadOnlyList<string> FileKiteBundleNames { get; } = Array.AsReadOnly(
        new[] { "FileAssistant.App", "FileAssistant.CleanupHost", "FileAssistant.SpaceScan", "FileAssistant.IndexLab" });

    internal const FileAttributes ExcludedAttributes = FileAttributes.Hidden | FileAttributes.System;

    private readonly string[] installedLocations;

    internal DuplicatePathPolicy(IEnumerable<string> registeredLocations) =>
        installedLocations = StandardLocations.Concat(registeredLocations).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static DuplicatePathPolicy Capture()
    {
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in InstalledAppsSnapshot.ReadCached())
        {
            var path = RegisteredLocation(app.InstallLocation, app.DisplayIcon, app.UninstallString);
            if (path is null || !locations.Add(path)) continue;
            if (TryResolveLocalPath(path) is { } resolved && IsDedicatedFolder(resolved))
                locations.Add(resolved);
        }
        return new(locations);
    }

    internal static string? RegisteredLocation(string? location, string? icon, string? uninstaller)
    {
        if (NormalizeRegistration(location?.Trim().Trim('"')) is { } folder &&
            IsDedicatedFolder(folder) && Directory.Exists(folder)) return folder;

        // Some installers omit InstallLocation. Both paths must corroborate an existing install.
        var executable = RegisteredExe(icon);
        var uninstallExe = RegisteredExe(uninstaller);
        if (executable is null || uninstallExe is null || Path.GetDirectoryName(uninstallExe) is not { } parent ||
            !IsDedicatedFolder(parent) || !Within(executable, parent)) return null;
        return parent;
    }

    internal static string? RegisteredExe(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var match = Regex.Match(value.Trim(), @"^(?:""([^""]+\.exe)""|([^""]+?\.exe)(?=,|\s|$))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var path = NormalizeRegistration(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
        return path is not null && File.Exists(path) ? path : null;
    }

    private static string? NormalizeRegistration(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = CleanupPathPolicy.Normalize(Environment.ExpandEnvironmentVariables(path));
            string root = Path.GetPathRoot(full)!;
            return new DriveInfo(root).DriveType is DriveType.Fixed or DriveType.Removable ? full : null;
        }
        catch (Exception error) when (SpaceScanner.IsFileError(error)) { return null; }
    }

    private static bool IsDedicatedFolder(string path) =>
        !Path.GetPathRoot(path)!.Equals(path, StringComparison.OrdinalIgnoreCase) &&
        !SharedUserFolders.Any(folder => Within(folder, path));

    public bool IsProtected(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (IsKnownProtected(full)) return true;
        return HasProtectedAncestor(TryResolveLocalPath(full) ?? full);
    }

    private bool IsKnownProtected(string full)
    {
        var root = Path.GetPathRoot(full)!;
        if (installedLocations.Any(p => Within(full, p))) return true;
        ReadOnlySpan<char> relative = full.AsSpan(root.Length);
        int separator = relative.IndexOf(Path.DirectorySeparatorChar);
        var first = separator < 0 ? relative : relative[..separator];
        if (VolumeDirectories.GetAlternateLookup<ReadOnlySpan<char>>().Contains(first)) return true;
        var managed = ManagedDirectories.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var range in relative.Split(Path.DirectorySeparatorChar))
            if (managed.Contains(relative[range])) return true;
        return false;
    }

    private bool HasProtectedAncestor(string full)
    {
        if (IsKnownProtected(full)) return true;
        for (string? current = full; !string.IsNullOrEmpty(current) && current != Path.GetPathRoot(current);
            current = Path.GetDirectoryName(current))
        {
            try
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.System) != 0 ||
                    (attributes & FileAttributes.Directory) != 0 && IsFileKiteBundle(current)) return true;
            }
            catch (Exception error) when (SpaceScanner.IsFileError(error)) { }
        }
        return false;
    }

    private static bool IsFileKiteBundle(string folder) => FileKiteBundleNames.Any(name =>
        File.Exists(Path.Join(folder, name + ".exe")) && File.Exists(Path.Join(folder, name + ".dll")) &&
        File.Exists(Path.Join(folder, name + ".deps.json")));

    public string[] ScanExclusions(string scope)
    {
        var root = Path.GetPathRoot(scope)!;
        var paths = VolumeDirectories.Select(name => Path.Join(root, name)).Concat(installedLocations);
        // Disk and profile scans benefit from skipping per-user application caches, including other profiles.
        var users = Path.GetDirectoryName(UserProfile);
        bool broadScope = scope.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            UserProfile.Length > 0 && (Within(UserProfile, scope) ||
                users is not null && users.Equals(Path.GetDirectoryName(scope), StringComparison.OrdinalIgnoreCase));
        return broadScope ? [..paths, ..ManagedDirectories, ..UserDataLocations, "AppData"] : [..paths, ..ManagedDirectories];
    }

    internal void CheckRecycle(string path, SafeFileHandle file)
    {
        var resolved = ResolveLocalPath(file);
        if (resolved is null) throw new IOException("无法核对路径，或文件属于受保护位置。");
        if (IsKnownProtected(Path.GetFullPath(path)) || HasProtectedAncestor(resolved))
            throw new IOException("系统或软件管理的文件不能在查重中清理。");
    }

    private static string? TryResolveLocalPath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
        try
        {
            using var handle = SpaceFileMetadata.Open(path);
            return ResolveLocalPath(handle);
        }
        catch (Exception error) when (SpaceScanner.IsFileError(error)) { return null; }
    }

    // Recognize the actual directory even when the supplied path uses a DOS alias.
    internal static string? ResolveLocalPath(SafeFileHandle file) => Win32FileOperations.ResolveLocalPath(file);

    private static bool Within(string path, string root) => WindowsPathSyntax.IsSameOrUnder(path, root);
}
