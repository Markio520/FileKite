using System.ComponentModel;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.McpServer;

[Flags]
internal enum InspectionDetails { Basic = 0, Ownership = 1, Locks = 2, Directory = 4, Full = Ownership | Locks | Directory }

public sealed partial class PathEvidence(string? profile = null)
{
    private readonly string profileDirectory = Path.GetFullPath(profile ?? AppProfile.Directory);
    private static readonly string DesktopProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileAssistant");
    private static readonly SemaphoreSlim NativeInspection = new(1);

    public object Inspect(string[] paths, CancellationToken cancellationToken = default) => Inspect(paths, cancellationToken, InspectionDetails.Full);

    internal object Inspect(string[] paths, CancellationToken cancellationToken, InspectionDetails details)
    {
        CheckCount(paths);
        cancellationToken.ThrowIfCancellationRequested();
        var inventory = details.HasFlag(InspectionDetails.Ownership) ? ReadInventory() : null;
        return new { items = paths.Select(path => InspectOne(path, inventory, details, cancellationToken)).ToArray() };
    }

    private sealed class Report(string path)
    {
        public string Path { get; set; } = path;
        public string? ResolvedPath { get; set; }
        public bool? Exists { get; set; }
        public string Kind { get; set; } = "unknown";
        public object? Attributes { get; set; }
        public long? LogicalBytes { get; set; }
        public long? AllocatedBytes { get; set; }
        public int? FileCount { get; set; }
        public int? DirectoryCount { get; set; }
        public uint? HardLinkCount { get; set; }
        public DateTime? ModifiedUtc { get; set; }
        public DateTime? AccessedUtc { get; set; }
        public string Category { get; set; } = "unknown";
        public object? Ownership { get; set; }
        public bool OwnershipChecked { get; set; }
        public object[] Locks { get; set; } = [];
        public bool LocksChecked { get; set; }
        public object[] Children { get; set; } = [];
        public object[] Extensions { get; set; } = [];
        public bool DirectorySummaryChecked { get; set; }
        public bool Protected => ProtectionReason is not null;
        public string? ProtectionReason { get; set; }
        public bool Partial { get; set; }
        public List<string> Warnings { get; } = [];
    }

    private Report InspectOne(string path, Inventory? inventory, InspectionDetails details, CancellationToken token)
    {
        var report = new Report(path);
        try
        {
            token.ThrowIfCancellationRequested();
            path = report.Path = CleanupPathPolicy.Normalize(path);
            report.Category = Category(path);
            report.ProtectionReason = ProtectionReason(path);
            CleanupPathPolicy.CheckAncestors(path);
            var attributes = File.GetAttributes(path);
            report.Exists = true;
            var info = new FileInfo(path);
            report.Kind = attributes.HasFlag(FileAttributes.Directory) ? "directory" : "file";
            report.ModifiedUtc = info.LastWriteTimeUtc;
            report.AccessedUtc = info.LastAccessTimeUtc;
            if (report.Kind == "file") report.LogicalBytes = info.Length;
            report.Attributes = Flags(attributes, SpaceFileMetadata.IsOffline(attributes), null);
            if (inventory is not null)
            {
                report.OwnershipChecked = true;
                report.Ownership = Ownership(path, inventory);
                if (inventory.Warning is { } warning) { report.Warnings.Add(warning); report.Partial = true; }
            }

            using var handle = SpaceFileMetadata.Open(path);
            var metadata = SpaceFileMetadata.Read(handle, out var lastAccess, out var tag);
            var resolved = report.ResolvedPath = DuplicatePathPolicy.ResolveLocalPath(handle);
            report.ProtectionReason ??= TargetRestriction(path, resolved, metadata);
            if (resolved is not null && !Same(path, resolved))
            {
                report.Category = Category(resolved);
                if (inventory is not null) report.Ownership = Ownership(resolved, inventory);
            }
            report.Attributes = Flags(metadata.Stamp.Attributes, metadata.Cloud, tag == 0xA000000C);
            if (!metadata.Stamp.IsDirectory) report.HardLinkCount = metadata.Stamp.Links;
            report.ModifiedUtc = DateTime.FromFileTimeUtc(metadata.Stamp.Modified);
            report.AccessedUtc = DateTime.FromFileTimeUtc(lastAccess);
            if (!metadata.Stamp.IsDirectory)
            {
                report.AllocatedBytes = metadata.Allocation >= 0 ? metadata.Allocation : null;
                report.LogicalBytes = metadata.Length;
                report.FileCount = report.DirectoryCount = 0;
            }
            if (metadata.Stamp.IsReparsePoint || metadata.Cloud)
            {
                report.Partial = true;
                report.Warnings.Add("Metadata was read without traversing the link or hydrating cloud content.");
                return report;
            }
            if (metadata.Stamp.IsDirectory)
            {
                if (details.HasFlag(InspectionDetails.Directory))
                {
                    report.DirectorySummaryChecked = true;
                    SampleDirectory(path, report, token);
                }
                else report.Partial = true;
            }
        }
        catch (Exception error) when (SpaceScanner.IsFileError(error))
        {
            if (error is FileNotFoundException or DirectoryNotFoundException or Win32Exception { NativeErrorCode: 2 or 3 })
                report.Exists = false;
            else report.ProtectionReason ??= "The target could not be verified: " + error.Message;
            report.Warnings.Add(error.Message);
            report.Partial = true;
        }
        if (report.Exists == true && details.HasFlag(InspectionDetails.Locks))
        {
            report.LocksChecked = true;
            FindLocks(report, token);
        }
        return report;
    }

    private static object Flags(FileAttributes attributes, bool cloud, bool? symbolicLink) => new
    {
        hidden = attributes.HasFlag(FileAttributes.Hidden), system = attributes.HasFlag(FileAttributes.System),
        readOnly = attributes.HasFlag(FileAttributes.ReadOnly), reparsePoint = attributes.HasFlag(FileAttributes.ReparsePoint),
        symbolicLink, cloudPlaceholder = cloud
    };

    private static void SampleDirectory(string path, Report report, CancellationToken token)
    {
        // A whole volume and a single cache folder share the same tool. Keep interactive
        // latency bounded and label the counts from an interrupted scan as partial.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1200));
        using var snapshot = new SpaceScanner().Scan(path, null, budget.Token);
        token.ThrowIfCancellationRequested();
        var root = snapshot.Entries[0];
        report.Partial |= snapshot.IsPartial;
        if (snapshot.IsPartial) report.Warnings.Add("Directory totals and samples are partial because the scan reached its time or access limit.");
        report.AllocatedBytes = root.CountedBytes;
        report.LogicalBytes = root.LogicalBytes;
        report.FileCount = snapshot.Files;
        report.DirectoryCount = snapshot.Folders - 1;
        report.Children = snapshot.Children(0).Select(id => snapshot.Entries[id])
            .OrderByDescending(row => row.CountedBytes).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).Take(15)
            .Select(row => new { row.Name, kind = row.IsDirectory ? "directory" : "file", row.LogicalBytes,
                allocatedBytes = row.UnknownAllocation ? (long?)null : row.CountedBytes, partial = row.IsPartial || row.IsSkipped }).ToArray();
        var extensions = new Dictionary<string, (int Count, long Bytes)>(StringComparer.OrdinalIgnoreCase);
        var lookup = extensions.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var entry in snapshot.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!report.Protected && (entry.Stamp.IsReparsePoint || entry.IsCloud ||
                entry.Stamp.Attributes.HasFlag(FileAttributes.System) || ManagedNames.Contains(entry.Name)))
                report.ProtectionReason = "The selection contains a Windows-managed item, reparse point or cloud placeholder.";
            if (entry.IsDirectory) continue;
            var extension = Path.GetExtension(entry.Name.AsSpan());
            lookup.TryGetValue(extension, out var previous);
            lookup[extension] = (previous.Count + 1, previous.Bytes + entry.CountedBytes);
        }
        report.Extensions = extensions
            .Select(pair => new { extension = pair.Key, count = pair.Value.Count, allocatedBytes = pair.Value.Bytes })
            .OrderByDescending(group => group.allocatedBytes).ThenByDescending(group => group.count).Take(15).ToArray();
    }

    private static void FindLocks(Report report, CancellationToken token)
    {
        // Win32 Restart Manager calls (RmGetList) can block in native code past CancellationToken signaling.
        // Allow only one outstanding native lookup after the interactive caller times out.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1500));
        token.ThrowIfCancellationRequested();
        if (!NativeInspection.Wait(0))
        {
            report.Partial = true;
            report.Warnings.Add("A previous process ownership lookup is still running.");
            return;
        }
        var targetPath = report.Path;
        var lookupToken = budget.Token;
        var task = Task.Run(() =>
        {
            try { return WindowsFileLocks.Inspect([targetPath], lookupToken); }
            catch (Exception error) when (SpaceScanner.IsFileError(error))
            {
                return new CleanupResponse { LockQueryPartial = true, Warnings = [error.Message] };
            }
            finally { NativeInspection.Release(); }
        });
        try
        {
            var result = task.WaitAsync(TimeSpan.FromMilliseconds(1800), token).GetAwaiter().GetResult();
            report.Locks = result.Locks.Take(64).Select(owner => new { pid = owner.ProcessId, name = owner.Name }).ToArray();
            report.Warnings.AddRange(result.Warnings.Take(3));
            if (result.LockQueryPartial || result.LockQueryMayNeedElevation || result.Warnings.Length != 0 || result.Locks.Length > 64)
            {
                report.Partial = true;
                report.Warnings.Add("Process ownership could only be checked partially.");
            }
        }
        catch (TimeoutException)
        {
            budget.Cancel();
            report.Partial = true;
            report.Warnings.Add("Process ownership lookup exceeded the interactive time limit.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            report.Partial = true;
            report.Warnings.Add("Process ownership lookup exceeded the time limit.");
        }
        catch (Exception error) when (SpaceScanner.IsFileError(error))
        {
            report.Partial = true;
            report.Warnings.Add(error.Message);
        }
    }

    private static void CheckCount(string[] paths)
    {
        if (paths is null || paths.Length is < 1 or > 10 || paths.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Supply between one and ten nonempty local paths.", nameof(paths));
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal string? ProtectionReason(string path)
    {
        try { CleanupPathPolicy.Check(path, allowMissingAncestors: true); }
        catch (Exception error) when (SpaceScanner.IsFileError(error)) { return error.Message; }
        if (CleanupPathPolicy.Within(path, profileDirectory) || CleanupPathPolicy.Within(profileDirectory, path) ||
            CleanupPathPolicy.Within(path, DesktopProfile) || CleanupPathPolicy.Within(DesktopProfile, path))
            return "The target belongs to or contains a FileKite profile.";
        var root = Path.GetPathRoot(path)!;
        if (FileAssistant.Core.Paths.SystemPathCatalog.IsCriticalBootRootChild(path, root))
            return "Windows manages this system location.";
        return null;
    }

    private static string? TargetRestriction(string path, string? resolved, SpaceFileMetadata.Metadata data)
    {
        if (data.Stamp.IsReparsePoint || data.Cloud) return "The target is a reparse point or a cloud placeholder.";
        if (resolved is null || !Same(path, resolved)) return "The path is an alias or its physical location could not be verified.";
        if (data.Stamp.Attributes.HasFlag(FileAttributes.System)) return "Windows marks the target as a system item.";
        return null;
    }
}
