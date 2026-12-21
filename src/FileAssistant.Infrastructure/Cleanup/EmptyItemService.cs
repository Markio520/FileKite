using System.Runtime.InteropServices;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Paths;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.Infrastructure.Cleanup;

public sealed class EmptyItemService : IEmptyItemService
{
    private const FileAttributes Ignore = DuplicatePathPolicy.ExcludedAttributes | FileAttributes.ReparsePoint | FileAttributes.Offline;
    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".gitkeep", ".keep", ".gitignore", ".gitattributes", ".placeholder", "placeholder", "keep", "lock", ".lock",
        "desktop.ini", "thumbs.db", ".nomedia", ".empty", "package-lock.json", "pnpm-lock.yaml"
    };

    private static bool Placeholder(string name) => Placeholders.Contains(name) ||
        name.StartsWith("~$", StringComparison.Ordinal) || name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".lck", StringComparison.OrdinalIgnoreCase);

    private static bool Local(string path) =>
        Path.IsPathFullyQualified(path) && Path.GetPathRoot(path) is { Length: 3 } root && char.IsAsciiLetter(root[0]) &&
        new DriveInfo(root) is { DriveType: DriveType.Fixed, IsReady: true };

    internal static bool MissingLocalTarget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('%') || !Local(path)) return false;
        var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;
            }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception error) when (SpaceScanner.IsFileError(error)) { return false; }
        }
        return false;
    }

    public Task<EmptyScan> ScanAsync(string directory, IProgress<int>? progress, CancellationToken token) =>
        ShellRecycleOperation.RunOnStaAsync(() => Scan(directory, progress, token), "FileKite empty item scan");

    private sealed class Folder(string path, SpaceStamp stamp, Folder? parent)
    {
        public readonly string Path = path;
        public readonly SpaceStamp Stamp = stamp;
        public readonly Folder? Parent = parent;
        public bool Empty = true;
    }

    private static EmptyScan Scan(string directory, IProgress<int>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = WindowsPathSyntax.NormalizeLocal(directory);
        var policy = DuplicatePathPolicy.Capture();
        if (!Local(root) || policy.IsProtected(root) || root.Split(Path.DirectorySeparatorChar).Any(SystemPathCatalog.VolumeSystemDirectories.Contains))
            throw new UnauthorizedAccessException(root);
        SpaceScanner.CheckAncestors(root);
        var exclusions = policy.ScanExclusions(root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rootInfo = SpaceFileMetadata.Read(root);
        if (!rootInfo.Stamp.IsDirectory || rootInfo.Cloud) throw new IOException(root);
        var folders = new List<Folder> { new(root, rootInfo.Stamp, null) };
        var items = new List<EmptyItem>();
        int skipped = 0, visited = 0;
        long next = 0;
        for (var i = 0; i < folders.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var folder = folders[i];
            try
            {
                SpaceScanner.CheckAncestors(folder.Path);
                foreach (var entry in new DirectoryInfo(folder.Path).EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    visited++;
                    if (Environment.TickCount64 >= next)
                    {
                        progress?.Report(visited);
                        next = Environment.TickCount64 + 150;
                    }
                    try
                    {
                        var path = entry.FullName;
                        if ((entry.Attributes & Ignore) != 0 || exclusions.Contains(path) || exclusions.Contains(entry.Name) ||
                            SystemPathCatalog.VolumeSystemDirectories.Contains(entry.Name))
                        {
                            skipped++;
                            folder.Empty = false;
                            continue;
                        }
                        if (entry is DirectoryInfo)
                        {
                            var info = SpaceFileMetadata.Read(path);
                            if (info.Cloud || !info.Stamp.Identity.IsKnown || (info.Stamp.Attributes & Ignore) != 0 ||
                                policy.IsProtected(path)) { skipped++; folder.Empty = false; continue; }
                            folders.Add(new(path, info.Stamp, folder));
                            continue;
                        }
                        folder.Empty = false;
                        bool shortcut = entry.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
                        if (!shortcut && (((FileInfo)entry).Length != 0 || Placeholder(entry.Name))) continue;
                        var file = SpaceFileMetadata.Read(path);
                        if (file.Cloud || file.Stamp.Links != 1 || !file.Stamp.Identity.IsKnown || (file.Stamp.Attributes & Ignore) != 0) continue;
                        if (shortcut)
                        {
                            var target = LauncherShortcuts.Read(new(path, false, null, null)).Target;
                            if (MissingLocalTarget(target)) items.Add(new(path, EmptyKind.BrokenShortcut, file.Stamp, folder.Stamp.Identity, target));
                        }
                        else if (file.Length == 0) items.Add(new(path, EmptyKind.ZeroBytes, file.Stamp, folder.Stamp.Identity));
                    }
                    catch (Exception error) when (SpaceScanner.IsFileError(error)) { skipped++; folder.Empty = false; }
                }
            }
            catch (Exception error) when (SpaceScanner.IsFileError(error)) { skipped++; folder.Empty = false; }
        }
        // Parents precede children in the scan. Propagate every incomplete or non-empty subtree upwards.
        for (int i = folders.Count - 1; i > 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var folder = folders[i];
            if (folder.Empty) items.Add(new(folder.Path, EmptyKind.Folder, folder.Stamp, folder.Parent!.Stamp.Identity));
            else folder.Parent!.Empty = false;
        }
        token.ThrowIfCancellationRequested();
        return new(root, items, skipped);
    }

    public Task<EmptyReceipt> RecycleAsync(EmptyScan scan, IReadOnlyCollection<EmptyItem> selection, nint owner, CancellationToken token) =>
        ShellRecycleOperation.RunOnStaAsync(() =>
        {
            var selected = selection.ToHashSet();
            var removed = new List<string>();
            var skipped = new List<EmptySkip>();
            var policy = DuplicatePathPolicy.Capture();
            var updated = new HashSet<string>(StringComparer.Ordinal);
            var cancelled = false;
            foreach (var item in scan.Items.Where(selected.Contains).OrderByDescending(x => x.Path.Length))
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    ShellRecycleOperation.CheckAvailability(WindowsSpaceRecycler.CheckLocation(item.Path));
                    void Verify(string path)
                    {
                        token.ThrowIfCancellationRequested();
                        CheckTarget(scan.Root, item, path, policy, updated.Contains(path));
                    }
                    Verify(item.Path);
                    ShellRecycleOperation.Recycle(item.Path, owner, Verify);
                    removed.Add(item.Path);
                    updated.Add(Path.GetDirectoryName(item.Path)!);
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (Exception error) when (SpaceScanner.IsFileError(error) || error is COMException)
                {
                    skipped.Add(new(item.Path, error.Message));
                }
            }
            return new EmptyReceipt(removed, skipped, cancelled);
        }, "FileKite empty item recycle");

    internal static void CheckTarget(string root, EmptyItem item, string path, DuplicatePathPolicy policy, bool childRemoved)
    {
        if (path != item.Path || path == root || !WindowsPathSyntax.IsSameOrUnder(path, root)) throw new IOException(path);
        SpaceScanner.CheckAncestors(path);
        using var handle = SpaceFileMetadata.Open(path);
        policy.CheckRecycle(path, handle);
        var info = SpaceFileMetadata.Read(handle);
        var stamp = info.Stamp;
        if (info.Cloud || (stamp.Attributes & Ignore) != 0 || !stamp.Identity.IsKnown || stamp.Identity != item.Stamp.Identity ||
            !item.Parent.IsKnown || SpaceFileMetadata.Read(Path.GetDirectoryName(path)!).Stamp.Identity != item.Parent ||
            (!childRemoved && stamp != item.Stamp)) throw new IOException(path);
        if (item.Kind == EmptyKind.Folder)
        {
            if (!stamp.IsDirectory || Directory.EnumerateFileSystemEntries(path).Any()) throw new IOException(path);
            return;
        }
        if (stamp.IsDirectory || stamp.Links != 1 || stamp != item.Stamp || Placeholder(Path.GetFileName(path))) throw new IOException(path);
        var link = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
        if (item.Kind == EmptyKind.ZeroBytes ? link || info.Length != 0 :
            item.Kind != EmptyKind.BrokenShortcut || !link || LauncherShortcuts.Read(new(path, false, null, null)).Target != item.Target ||
            !MissingLocalTarget(item.Target)) throw new IOException(path);
    }
}
