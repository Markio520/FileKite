using System.Diagnostics;
using System.Text.Json;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.McpServer;

internal sealed partial class WorkbenchTools
{
    private const int MaximumDuplicateReviewEntries = 100_000;
    private readonly Dictionary<(string Roots, long MinimumBytes), DuplicateGroup[]> duplicateReviews = new();
    private sealed record LockScan(string Id, string[] Paths, CleanupLock[] Owners);
    private LockScan? lockScan;

    private (string Id, HashSet<string> Paths)? residueScan;

    private string? residuePreviewId;

    public bool CancelReview(string id)
    {
        lock (gate)
        {
            if (current?.Id == id && !current.Executed) current.Invalidated("cancelled", "The preview was cancelled.");
            else if (shredReview?.Id == id) shredReview = null;
            else if (migrationReview?.Id == id) migrationReview = null;
            else if (lockScan?.Id == id) lockScan = null;
            else if (residueScan?.Id == id)
            {
                residueScan = null;
                if (residuePreviewId != null) evidence.CancelRecycle(residuePreviewId);
                residuePreviewId = null;
            }
            else return evidence.CancelRecycle(id);
            return true;
        }
    }

    private object Residues(string[] paths, CancellationToken token)
    {
        var data = JsonSerializer.SerializeToElement(PathEvidence.ScanResidues(paths, token), McpSession.Json);
        if (residuePreviewId != null) evidence.CancelRecycle(residuePreviewId);
        residuePreviewId = null;
        residueScan = (data.GetProperty("scanId").GetString()!, data.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("status").GetString() is "possibleResidue" or "registeredInstall" or "possibleProductData").Select(i => i.GetProperty("path").GetString()!).ToHashSet(PathsComparer));
        return data;
    }

    private object CleanResidue(JsonElement args, CancellationToken token)
    {
        var paths = ToolService.GetPaths(args).Select(CleanupPathPolicy.Normalize).ToArray();
        if (residueScan is not { } review || review.Id != Str(args, "scanId") || !paths.All(review.Paths.Contains))
            throw new ArgumentException("Only remnants identified in the reviewed scan can be selected.");
        var fresh = JsonSerializer.SerializeToElement(PathEvidence.ScanResidues(paths, token, refresh: true), McpSession.Json);
        var eligible = fresh.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("status").GetString() == "possibleResidue")
            .Select(i => i.GetProperty("path").GetString()!).ToHashSet(PathsComparer);
        if (!paths.All(eligible.Contains)) throw new IOException("此位置仍有软件登记或缺少卸载残留证据。请在软件卸载后重新核对。");
        if (Confirmed(args) && (residuePreviewId == null || Str(args, "previewId") != residuePreviewId))
            throw new ArgumentException("Preview this residue selection again.");
        using var guard = GuardRecycle(paths);
        if (!Confirmed(args) && residuePreviewId != null) evidence.CancelRecycle(residuePreviewId);
        var receipt = evidence.Recycle(paths, Confirmed(args), token, Str(args, "previewId"));
        residuePreviewId = Confirmed(args) ? null : receipt.PreviewId;
        return receipt;
    }

    private object Scan(JsonElement args, CancellationToken token)
    {
        var paths = Paths(args);
        return Str(args, "kind") switch
        {
            "duplicates" => ScanDuplicates(paths, args.TryGetProperty("minBytes", out var n) ? n.GetInt64() : 102_400, token),
            "residue" => Residues(paths, token),
            "locks" => ScanLocks(paths, token),
            _ => throw new ArgumentException("Unknown cleanup scan kind.")
        };
    }

    private static object DuplicateRow(DuplicateFile file, string keep) => new
    {
        file.Path, name = Path.GetFileName(file.Path), kind = "file", sizeBytes = file.Size, allocatedBytes = file.Allocated,
        keep = PathsComparer.Equals(file.Path, keep), modifiedUtc = DateTime.FromFileTimeUtc(file.Stamp.Modified)
    };

    private object ScanDuplicates(string[] roots, long minBytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minBytes);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromMinutes(2));
        var candidates = new List<DuplicateFile>();
        var warnings = new List<string>();
        int skipped = 0, visited = 0;
        var policy = DuplicatePathPolicy.Capture();
        var seen = new HashSet<string>(PathsComparer);
        var clock = Stopwatch.StartNew();
        IReadOnlyList<FileAssistant.Indexing.IndexInfo> availableIndexes = [];
        try { availableIndexes = indexes.List(); }
        catch { }

        foreach (var root in roots)
        {
            var exclusionsList = policy.ScanExclusions(root);
            var covering = availableIndexes
                .Where(i => i.HasFullSnapshot && FileAssistant.Indexing.IndexStore.Within(root, i.Root))
                .OrderByDescending(i => i.Root.Length)
                .FirstOrDefault();

            if (covering is not null && Directory.Exists(root))
            {
                try
                {
                    CleanupPathPolicy.CheckAncestors(root);
                    var rootData = SpaceFileMetadata.Read(root);
                    if (!rootData.Cloud && !rootData.Stamp.IsReparsePoint)
                    {
                        var indexedCandidates = indexes.ForRoot(covering.Root)
                            .DuplicateCandidates(root, DuplicateMode.Exact, null, budget.Token, minBytes, exclusionsList, DuplicatePathPolicy.FileKiteBundleNames);
                        foreach (var item in indexedCandidates)
                        {
                            if (seen.Add(item.Path))
                                candidates.Add(item);
                        }
                        continue;
                    }
                }
                catch (Exception error) when (SpaceScanner.IsFileError(error) || error is Microsoft.Data.Sqlite.SqliteException)
                {
                    // Fall back to direct filesystem walk if the index has not recorded this folder yet.
                }
            }

            var exclusions = exclusionsList.ToHashSet(PathsComparer);
            try { CleanupPathPolicy.CheckAncestors(root); }
            catch (Exception error) when (SpaceScanner.IsFileError(error))
            { skipped++; if (warnings.Count < 10) warnings.Add(root + " · " + error.Message); continue; }

            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var path))
            {
                budget.Token.ThrowIfCancellationRequested();
                if (visited >= 100_000 || clock.Elapsed > TimeSpan.FromSeconds(30))
                {
                    if (!warnings.Contains("Candidate enumeration was partial. Narrow the scope for complete results."))
                        warnings.Add("Candidate enumeration was partial. Narrow the scope for complete results.");
                    break;
                }
                if (!seen.Add(path)) continue;
                visited++;
                try
                {
                    if (exclusions.Contains(path) || exclusions.Contains(Path.GetFileName(path))) { skipped++; continue; }
                    var data = SpaceFileMetadata.Read(path);
                    if (data.Cloud || data.Stamp.IsReparsePoint ||
                        (data.Stamp.Attributes & DuplicatePathPolicy.ExcludedAttributes) != 0 && path != Path.GetPathRoot(path))
                    { skipped++; continue; }
                    if (data.Stamp.IsDirectory)
                    {
                        if (!PathsComparer.Equals(path, Path.GetPathRoot(path)) && policy.IsProtected(path)) { skipped++; continue; }
                        foreach (var child in Directory.EnumerateFileSystemEntries(path))
                        {
                            if (pending.Count + visited >= 100_000) { if (warnings.Count < 10) warnings.Add("Directory entry limit reached."); break; }
                            pending.Push(child);
                        }
                    }
                    else if (data.Length >= minBytes && data.Stamp.Links == 1 && data.Stamp.Identity.IsKnown && !policy.IsProtected(path))
                        candidates.Add(new(path, data.Length, data.Allocation, data.Stamp));
                }
                catch (Exception error) when (SpaceScanner.IsFileError(error))
                { skipped++; if (warnings.Count < 10) warnings.Add(path + " · " + error.Message); }
            }
        }
        bool adaptive = roots.Length == 1 && DuplicateScanner.LocalNtfsRoot(roots[0]) is not null;
        // Keep the reviewed groups for this connection, not the scanner's in-memory hash cache.
        var duplicates = new DuplicateScanner(exactCachePath: Path.Combine(profile, "duplicate-hashes.v1.bin"));
        var report = duplicates.ScanAsync(candidates, DuplicateMode.Exact, 100, null, null, budget.Token, adaptiveReads: adaptive).GetAwaiter().GetResult();
        var groups = report.Groups.Take(100).ToArray();
        if (groups.Length < report.Groups.Count) warnings.Add($"Showing 100 of {report.Groups.Count} groups. Narrow the scope to see more.");
        RememberDuplicateGroups(roots, minBytes, groups, warnings.Count == 0 && report.Skipped == 0);
        var rows = groups.Select(group =>
        {
            var keep = DuplicateSelection.Keep(group, KeepRule.LatestModified, []).Path;
            return new { keepPath = keep, reclaimableBytes = group.Reclaimable, count = group.Files.Count,
                totalCount = group.Files.Count, truncated = group.Files.Count > 100,
                items = new[] { group.Files.First(f => f.Path == keep) }.Concat(group.Files.Where(f => f.Path != keep)).Take(100)
                    .Select(f => DuplicateRow(f, keep)).ToArray() };
        }).ToArray();
        return new { kind = "duplicates", scanId = Guid.NewGuid().ToString("N"), groups = rows, totalGroups = report.Groups.Count, minBytes, items = Array.Empty<object>(), report.Candidates,
            skipped = skipped + report.Skipped, warnings };
    }

    private void RememberDuplicateGroups(string[] roots, long minBytes, DuplicateGroup[] groups, bool complete)
    {
        var key = (string.Join('\0', roots.Order(StringComparer.Ordinal)), minBytes);
        var previous = duplicateReviews.GetValueOrDefault(key);
        // An incomplete scan is evidence about discovered groups only. Omitted groups may still exist.
        if (!complete && previous is not null)
            groups = [.. groups, .. previous.Where(old => !groups.Any(group => group.Files.SequenceEqual(old.Files)))];
        if (groups.Length == 0)
        {
            duplicateReviews.Remove(key);
            return;
        }
        if (groups.Sum(group => group.Files.Count) + duplicateReviews.Values.Where(review => review != previous)
            .Sum(review => review.Sum(group => group.Files.Count)) > MaximumDuplicateReviewEntries)
            throw new IOException("Duplicate review storage is full for this connection. Narrow the scan or start a new MCP connection.");
        duplicateReviews[key] = groups;
    }

    public IDisposable GuardRecycle(string[] paths)
    {
        var pins = new SurvivorPins();
        try
        {
            lock (gate)
            {
                if (duplicateReviews.Count == 0) return pins;
                string[] selected;
                try { selected = paths.Select(CleanupPathPolicy.Normalize).ToArray(); }
                catch (Exception error) when (SpaceScanner.IsFileError(error)) { return pins; } // Recycler reports and blocks the invalid batch.
                foreach (var group in duplicateReviews.Values.SelectMany(groups => groups))
                {
                    var affected = group.Files.Where(f => selected.Any(s => CleanupPathPolicy.Within(f.Path, s))).ToArray();
                    if (affected.Length == 0) continue;
                    var keep = DuplicateSelection.Keep(group, KeepRule.LatestModified, []);
                    if (affected.Contains(keep)) throw new IOException("The selection includes the retained original: " + keep.Path);
                    CleanupPathPolicy.CheckAncestors(keep.Path);
                    var handle = File.Open(keep.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    pins.Handles.Add(handle);
                    if (SpaceFileMetadata.Read(handle.SafeFileHandle).Stamp != keep.Stamp ||
                        affected.Any(file => SpaceFileMetadata.Read(file.Path).Stamp != file.Stamp))
                        throw new IOException("A duplicate group changed. Scan again before recycling.");
                }
            }
            return pins;
        }
        catch { pins.Dispose(); throw; }
    }

    private sealed class SurvivorPins : IDisposable
    {
        public List<FileStream> Handles { get; } = [];
        public void Dispose() { foreach (var handle in Handles) handle.Dispose(); }
    }

    private object ScanLocks(string[] paths, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var items = new List<object>();
        var warnings = new List<string>();
        var owners = new List<CleanupLock>();
        foreach (var path in paths)
        {
            var found = WindowsFileLocks.Inspect([path], budget.Token);
            owners.AddRange(found.Locks);
            items.Add(new { path, name = Path.GetFileName(path), kind = Directory.Exists(path) ? "directory" : "file",
                sizeBytes = File.Exists(path) ? (long?)new FileInfo(path).Length : null, locks = found.Locks.Select(LockRow).ToArray() });
            warnings.AddRange(found.Warnings.Take(3));
            if (found.LockQueryMayNeedElevation || found.LockQueryPartial) warnings.Add("Lock evidence is partial: " + path);
        }
        lockScan = new(Guid.NewGuid().ToString("N"), paths, owners.DistinctBy(o => (o.ProcessId, o.StartTime)).ToArray());
        return new { kind = "locks", scanId = lockScan.Id, items, locks = lockScan.Owners.Select(LockRow).ToArray(), warnings };
    }

    private static object LockRow(CleanupLock owner) => new { pid = owner.ProcessId, name = owner.Name, canClose = owner.CanClose,
        risk = owner.CanClose ? "A normal window-close request may prompt to save unsaved work." : "Protected or unavailable for safe close." };

    private object Unlock(JsonElement args, CancellationToken token)
    {
        if (lockScan is not { } scan || scan.Id != Str(args, "scanId")) throw new IOException("Refresh the lock scan first.");
        var pids = args.GetProperty("pids");
        if (pids.ValueKind != JsonValueKind.Array || pids.GetArrayLength() is < 1 or > 100) throw new ArgumentException("Select 1–100 reviewed processes.");
        var selected = pids.EnumerateArray().Select(p => p.GetInt32()).Distinct()
            .Select(pid => scan.Owners.SingleOrDefault(o => o.ProcessId == pid) ?? throw new IOException("Process was not in the reviewed scan.")).ToArray();
        if (selected.Any(o => !o.CanClose)) throw new IOException("The selection contains a protected process.");
        if (!Confirmed(args)) return new { confirmed = false, items = selected.Select(o => new { pid = o.ProcessId, name = o.Name,
            status = "pending", message = "Request normal close; unsaved work may require attention." }).ToArray(), warnings = Array.Empty<string>() };
        var rows = selected.Select(owner =>
        {
            var close = WindowsFileLocks.Close(scan.Paths, [owner], terminate: false, token);
            var item = close.Results.Single();
            return new { pid = owner.ProcessId, name = owner.Name, status = item.Status == CleanupStatus.Succeeded ? "success" :
                item.Status == CleanupStatus.NeedsAttention ? "needsAttention" : "failed", message = item.Message };
        }).ToArray();
        lockScan = null;
        return new { confirmed = true, items = rows, warnings = Array.Empty<string>() };
    }
}
