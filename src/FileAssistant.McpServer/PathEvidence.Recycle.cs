using System.Security.Cryptography;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.McpServer;

public sealed record RecycleItem(string Path, string Status, bool Protected, string? ProtectionReason, long? AllocatedBytes, string Message)
{
    public int? FileCount { get; init; }
    public int? DirectoryCount { get; init; }
}
public sealed record RecycleReceipt(bool Confirmed, bool RequiresConfirmation, IReadOnlyList<RecycleItem> Items,
    long TotalBytes, long RecycledBytes, long? ReleasedBytes, string[] InvalidatedPaths)
{
    public string? PreviewId { get; init; }
    public DateTimeOffset? PreviewExpiresAt { get; init; }
    public string? ErrorCode { get; init; }
}

public sealed partial class PathEvidence
{
    private readonly Lock recycleGate = new();
    private readonly TimeProvider recycleClock = TimeProvider.System;
    private static readonly TimeSpan RecyclePreviewLifetime = TimeSpan.FromMinutes(5);
    private const int MaximumRecyclePreviews = 32;
    // One receipt covers every explicitly selected path, including descendants covered by a parent.
    private sealed record RecyclePreview(string[] Paths, Dictionary<string, byte[]> RootDigests, DateTimeOffset ExpiresAt);
    private readonly Dictionary<string, RecyclePreview> previews = new(StringComparer.Ordinal);

    internal PathEvidence(string? profile, TimeProvider recycleClock) : this(profile) => this.recycleClock = recycleClock;

    public RecycleReceipt Recycle(string[] paths, bool confirmed, CancellationToken cancellationToken = default, string? previewId = null)
    {
        CheckCount(paths);
        lock (recycleGate) return RecycleBatch(paths, confirmed, previewId, cancellationToken);
    }

    private RecycleReceipt RecycleBatch(string[] paths, bool confirmed, string? previewId, CancellationToken token)
    {
        var items = new List<RecycleItem>();
        var reviewed = new Dictionary<string, CleanupRoot>(StringComparer.OrdinalIgnoreCase);
        var allocations = new Dictionary<string, Allocation>(StringComparer.OrdinalIgnoreCase);
        // Visit parents before children so a nested selection is checked and moved once.
        var normalized = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in paths)
        {
            try
            {
                var path = CleanupPathPolicy.Normalize(input);
                if (normalized.TryAdd(path, path) || normalized[path] == path) continue;
                const string reason = "The selection contains paths that differ only by letter case. Select the intended path once.";
                items.Add(new(path, "protected", true, reason, null, reason));
            }
            catch (Exception error) when (SpaceScanner.IsFileError(error))
            { items.Add(new(input, "protected", true, error.Message, null, error.Message)); }
        }
        var selected = normalized.Keys.OrderBy(path => path.Length).ThenBy(path => path, StringComparer.Ordinal).ToArray();
        RecyclePreview? preview = null;
        if (confirmed)
        {
            var now = recycleClock.GetUtcNow();
            if (string.IsNullOrWhiteSpace(previewId))
                return Rejected("recycle_preview_required", "Preview the exact selection before confirming recycle.");
            // A confirmation attempt consumes the receipt even if the selection has changed or execution is interrupted.
            if (!previews.Remove(previewId, out preview) || now >= preview.ExpiresAt)
                return Rejected("recycle_preview_expired", "The recycle preview expired or is no longer available. Preview again.");
            if (items.Count != 0 || !selected.SequenceEqual(preview.Paths, StringComparer.Ordinal))
                return Rejected("recycle_preview_mismatch", "The selected paths differ from the recycle preview. Preview the current selection again.");
        }

        var digests = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var path in selected)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (ProtectionReason(path) is { } reason) throw new ProtectedPathException(reason);
                using var handle = SpaceFileMetadata.Open(path);
                var metadata = SpaceFileMetadata.Read(handle);
                if (TargetRestriction(path, DuplicatePathPolicy.ResolveLocalPath(handle), metadata) is { } restricted)
                    throw new ProtectedPathException(restricted);
                WindowsSpaceRecycler.CheckLocation(path);
                if (reviewed.Keys.Any(parent => CleanupPathPolicy.Within(path, parent)))
                {
                    items.Add(new(path, "covered", false, null, 0, "Covered by the selected parent directory."));
                    continue;
                }
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                budget.CancelAfter(TimeSpan.FromSeconds(12));
                var allocation = new Allocation();
                var root = FileCleanupEngine.Inspect(path, budget.Token, (child, data) =>
                {
                    if (data.Stamp.IsReparsePoint || data.Cloud)
                        throw new ProtectedPathException("The selection contains a reparse point or cloud placeholder: " + child);
                    if (data.Stamp.Attributes.HasFlag(FileAttributes.System) || ManagedNames.Contains(Path.GetFileName(child)))
                        throw new ProtectedPathException("The selection contains a Windows-managed item: " + child);
                    allocation.Add(data);
                });
                var digest = Digest(root);
                if (preview != null && (!preview.RootDigests.TryGetValue(path, out var previous) || !previous.AsSpan().SequenceEqual(digest)))
                    throw new IOException("The item changed after preview. Review the current target and confirm again.");
                digests.Add(path, digest);
                reviewed.Add(path, root);
                allocations.Add(path, allocation);
                var files = root.Nodes.Count(node => !node.Stamp.IsDirectory);
                items.Add(new(path, "pending", false, null, allocation.Bytes, "Awaiting explicit confirmation.")
                    { FileCount = metadata.Stamp.IsDirectory ? files : 0, DirectoryCount = Math.Max(0, root.Nodes.Count - files - 1) });
            }
            catch (ProtectedPathException error) { items.Add(new(path, "protected", true, error.Message, null, error.Message)); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { items.Add(new(path, "failed", false, null, null, "Preflight timed out. Select a smaller subtree.")); }
            catch (Exception error) when (SpaceScanner.IsFileError(error))
            { items.Add(new(path, "failed", false, null, null, error.Message)); }
        }
        var total = Allocation.Total(allocations.Values);
        var valid = items.All(item => item.Status is "pending" or "covered");
        if (!confirmed)
        {
            if (!valid) return new(false, false, items, total, 0, 0, []);
            var id = Guid.NewGuid().ToString("N");
            var expiresAt = RememberPreview(id, selected, digests);
            return new(false, true, items, total, 0, 0, []) { PreviewId = id, PreviewExpiresAt = expiresAt };
        }
        if (!valid || digests.Count != preview!.RootDigests.Count)
        {
            items = items.Select(item => item.Status is "pending" or "covered"
                ? item with { Status = "blocked", Message = "The reviewed selection could not be verified. Preview the selection again." }
                : item).ToList();
            return new(true, false, items, total, 0, 0, []) { ErrorCode = "recycle_target_changed" };
        }
        if (recycleClock.GetUtcNow() >= preview.ExpiresAt)
            return Rejected("recycle_preview_expired", "The recycle preview expired during verification. Preview again.");

        var plan = new CleanupPlan(reviewed.Values.ToArray(), [], DateTimeOffset.UtcNow);
        // The existing native Shell adapter verifies file identities in PreDeleteItem,
        // rejects a permanent transfer and requires a recycle-bin destination receipt.
        var results = RunInSta(plan, token).ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        items = items.Select(item =>
        {
            if (!results.TryGetValue(item.Path, out var result)) return item;
            return item with { Status = result.Status == CleanupStatus.Succeeded ? "recycled" : "failed", Message = result.Message };
        }).ToList();
        var recycled = items.Where(item => item.Status == "recycled").ToArray();
        // The native move preserves file data in this volume's recycle bin. Concurrent
        // writes elsewhere on the drive cannot be attributed to this operation.
        return new(true, false, items, total, Allocation.Total(recycled.Select(item => allocations[item.Path])),
            0, recycled.Select(item => item.Path).ToArray());

        RecycleReceipt Rejected(string code, string message) => new(true, false,
            paths.Select(path => new RecycleItem(path, "blocked", false, null, null, message)).ToArray(), 0, 0, 0, [])
            { ErrorCode = code };
    }

    private DateTimeOffset RememberPreview(string id, string[] paths, Dictionary<string, byte[]> digests)
    {
        var now = recycleClock.GetUtcNow();
        foreach (var expired in previews.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
            previews.Remove(expired);
        if (previews.Count >= MaximumRecyclePreviews)
            previews.Remove(previews.MinBy(pair => pair.Value.ExpiresAt).Key);
        var expiry = now + RecyclePreviewLifetime;
        previews.Add(id, new(paths, digests, expiry));
        return expiry;
    }

    private static CleanupResult[] RunInSta(CleanupPlan plan, CancellationToken token)
    {
        var completion = new TaskCompletionSource<CleanupResult[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { completion.SetResult(new FileCleanupEngine().Run(plan, CleanupMethod.Recycle, null, token)); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true, Name = "FileKite MCP Recycle Bin" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task.GetAwaiter().GetResult();
    }

    private static readonly HashSet<string> ManagedNames = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "WindowsApps", "System Volume Information" };

    private sealed class Allocation
    {
        private long singleLinkBytes;
        private readonly Dictionary<SpaceIdentity, long> shared = [];
        public long Bytes => singleLinkBytes + shared.Values.Sum();

        public void Add(SpaceFileMetadata.Metadata item)
        {
            if (item.Stamp.IsDirectory) return;
            if (item.Allocation < 0) throw new IOException("Windows could not verify the allocated size of a selected file.");
            if (item.Stamp.Links > 1) shared.TryAdd(item.Stamp.Identity, item.Allocation);
            else singleLinkBytes += item.Allocation;
        }

        public static long Total(IEnumerable<Allocation> allocations)
        {
            var seen = new HashSet<SpaceIdentity>();
            return allocations.Sum(item => item.singleLinkBytes + item.shared.Where(pair => seen.Add(pair.Key)).Sum(pair => pair.Value));
        }
    }

    private static byte[] Digest(CleanupRoot root)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(stream);
        foreach (var node in root.Nodes.OrderBy(node => node.RelativePath, StringComparer.Ordinal))
        {
            writer.Write(node.RelativePath);
            writer.Write(node.Stamp.Identity.Volume);
            writer.Write(node.Stamp.Identity.Low);
            writer.Write(node.Stamp.Identity.High);
            writer.Write(node.Stamp.Modified);
            writer.Write(node.Stamp.Changed);
            writer.Write((int)node.Stamp.Attributes);
            writer.Write(node.Stamp.Links);
            writer.Write(node.Length);
        }
        stream.FlushFinalBlock();
        return hash.Hash!;
    }

    private sealed class ProtectedPathException(string message) : IOException(message);
}
