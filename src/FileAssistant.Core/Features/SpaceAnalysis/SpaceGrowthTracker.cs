namespace FileAssistant.Core.Features.SpaceAnalysis;

public sealed record SpaceBaselineFolder(string RelativePath, long Bytes);

public sealed record SpaceBaselineSnapshot(
    string Id,
    string Root,
    DateTimeOffset CapturedAt,
    string Label,
    bool Pinned,
    bool LogicalSize,
    string ScanMethod,
    bool IsPartial,
    long TotalBytes,
    int Files,
    int Folders,
    SpaceBaselineFolder[] Directories,
    long? DirectRootBytes = null);

public sealed record SpaceBaselineSummary(
    string Id,
    string Root,
    DateTimeOffset CapturedAt,
    string Label,
    bool Pinned,
    bool LogicalSize,
    string ScanMethod,
    bool IsPartial,
    long TotalBytes,
    int Files,
    int Folders);

public sealed record SpaceGrowthItem(
    string RelativePath,
    string FullPath,
    string Name,
    string ParentRelativePath,
    long PreviousBytes,
    long CurrentBytes,
    long DeltaBytes,
    bool IsNew,
    bool IsRemoved,
    double SharePercent);

public sealed record SpaceGrowthReport(
    SpaceBaselineSummary Baseline,
    DateTimeOffset ComparedAt,
    long CurrentTotalBytes,
    long NetDeltaBytes,
    long TotalGrownBytes,
    long TotalShrunkBytes,
    string ScopeWarning,
    bool HotspotsOnly,
    IReadOnlyList<SpaceGrowthItem> Items);

public interface ISpaceBaselineStore
{
    IReadOnlyList<SpaceBaselineSummary> List(string root);
    SpaceBaselineSnapshot? Load(string root, string id);
    SpaceBaselineSummary Save(SpaceBaselineSnapshot snapshot, bool autoCapture);
    bool Delete(string root, string id);
}

public static class SpaceGrowthEngine
{
    private const int MaxDepth = 8;
    private const int MaxFolders = 12_000;
    private const long MinCapturedFolderBytes = 1024 * 1024; // 1 MiB threshold keeps snapshots tiny (~100-300 KB gzipped).
    private const int MaxChildrenPerFolder = 400;

    public static SpaceBaselineSnapshot Capture(
        SpaceSnapshot snapshot,
        bool logical,
        string label,
        bool pinned,
        CancellationToken token = default)
    {
        var total = snapshot.Entries.Count > 0 ? snapshot.Entries[0].TotalBytes(logical) : 0;
        var dirs = new List<SpaceBaselineFolder>(Math.Min(1024, Math.Max(16, snapshot.Folders / 4)))
        {
            new("", total)
        };

        long directRootBytes = 0;
        if (snapshot.Entries.Count > 1)
        {
            foreach (var childId in snapshot.Children(0))
            {
                token.ThrowIfCancellationRequested();
                var entry = snapshot.Entries[childId];
                if (!entry.IsDirectory) directRootBytes += entry.TotalBytes(logical);
            }

            var queue = new Queue<(int Id, int Depth, string Rel)>();
            queue.Enqueue((0, 0, ""));
            while (queue.Count > 0 && dirs.Count < MaxFolders)
            {
                token.ThrowIfCancellationRequested();
                var (parentId, depth, parentRel) = queue.Dequeue();
                if (depth >= MaxDepth) continue;

                var page = SpaceQueries.Folders(snapshot, parentId, 0, MaxChildrenPerFolder, token, logical);
                foreach (var item in page.Items)
                {
                    token.ThrowIfCancellationRequested();
                    var bytes = item.Entry.TotalBytes(logical);
                    if (bytes < MinCapturedFolderBytes) break; // Page is sorted descending by size.
                    var rel = parentRel.Length == 0 ? item.Entry.Name : string.Concat(parentRel, "\\", item.Entry.Name);
                    if (rel.Length == 0) continue;
                    dirs.Add(new(rel, bytes));
                    if (dirs.Count >= MaxFolders) break;
                    if (item.HasChildren && depth + 1 < MaxDepth)
                        queue.Enqueue((item.Id, depth + 1, rel));
                }
            }
        }

        return new(
            Id: Guid.NewGuid().ToString("N")[..12],
            Root: snapshot.Root,
            CapturedAt: DateTimeOffset.Now,
            Label: label,
            Pinned: pinned,
            LogicalSize: logical,
            ScanMethod: snapshot.ScanMethod,
            IsPartial: snapshot.IsPartial,
            TotalBytes: total,
            Files: snapshot.Files,
            Folders: snapshot.Folders,
            Directories: dirs.ToArray(),
            DirectRootBytes: directRootBytes);
    }

    public static SpaceGrowthReport Compare(
        SpaceBaselineSnapshot baseline,
        SpaceBaselineSnapshot current,
        bool hotspotsOnly,
        long minDeltaBytes = 1024 * 1024)
    {
        var oldMap = new Dictionary<string, long>(baseline.Directories.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var d in baseline.Directories) oldMap[d.RelativePath] = d.Bytes;

        var newMap = new Dictionary<string, long>(current.Directories.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var d in current.Directories) newMap[d.RelativePath] = d.Bytes;

        var allKeys = new HashSet<string>(oldMap.Keys, StringComparer.OrdinalIgnoreCase);
        allKeys.UnionWith(newMap.Keys);
        allKeys.Remove(""); // Root total is shown in header summary, not as a row.

        var rawDeltas = new Dictionary<string, (long Prev, long Curr, long Delta, bool IsNew, bool IsRemoved)>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in allKeys)
        {
            var hasOld = oldMap.TryGetValue(rel, out var prev);
            var hasNew = newMap.TryGetValue(rel, out var curr);
            var delta = curr - prev;
            if (Math.Abs(delta) < minDeltaBytes) continue;
            rawDeltas[rel] = (prev, curr, delta, !hasOld && curr > 0, !hasNew && prev > 0);
        }

        IEnumerable<string> selectedKeys = rawDeltas.Keys;
        if (hotspotsOnly && rawDeltas.Count > 0)
        {
            // Group direct children by parent relative path to suppress ancestor double-counting.
            var childDeltaSums = new Dictionary<string, (long PosSum, long NegSum)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (rel, info) in rawDeltas)
            {
                var parent = ParentRelative(rel);
                if (parent.Length == 0 || !rawDeltas.ContainsKey(parent)) continue;
                childDeltaSums.TryGetValue(parent, out var sum);
                if (info.Delta > 0) sum.PosSum += info.Delta;
                else sum.NegSum += info.Delta;
                childDeltaSums[parent] = sum;
            }

            selectedKeys = rawDeltas.Keys.Where(rel =>
            {
                var info = rawDeltas[rel];
                if (!childDeltaSums.TryGetValue(rel, out var sum)) return true;
                if (info.Delta > 0) return sum.PosSum < info.Delta * 0.85;
                return sum.NegSum > info.Delta * 0.85;
            });
        }

        var rootBase = current.Root.EndsWith('\\') ? current.Root : current.Root + "\\";
        var candidates = selectedKeys
            .Select(rel => (Rel: rel, Info: rawDeltas[rel]))
            .ToList();

        // Include direct files placed in the scan root when both snapshots recorded DirectRootBytes.
        if (baseline.DirectRootBytes is { } prevDirect && current.DirectRootBytes is { } currDirect)
        {
            var directDelta = currDirect - prevDirect;
            if (Math.Abs(directDelta) >= minDeltaBytes)
                candidates.Add((".", (prevDirect, currDirect, directDelta, prevDirect == 0 && currDirect > 0, currDirect == 0 && prevDirect > 0)));
        }

        var ordered = candidates
            .OrderByDescending(x => x.Info.Delta)
            .ThenByDescending(x => Math.Abs(x.Info.Delta))
            .Take(200)
            .ToArray();

        long maxAbs = ordered.Length > 0 ? ordered.Max(x => Math.Abs(x.Info.Delta)) : 1;
        if (maxAbs <= 0) maxAbs = 1;

        long grownTotal = 0, shrunkTotal = 0;
        foreach (var item in ordered)
        {
            if (item.Info.Delta > 0) grownTotal += item.Info.Delta;
            else shrunkTotal += -item.Info.Delta;
        }
        // If net growth exceeds leaf sum (e.g. legacy baselines without DirectRootBytes), use net as lower bound.
        var netDelta = current.TotalBytes - baseline.TotalBytes;
        if (netDelta > 0 && grownTotal < netDelta) grownTotal = netDelta;
        if (netDelta < 0 && shrunkTotal < -netDelta) shrunkTotal = -netDelta;

        var items = ordered.Select(x =>
        {
            var isRootDirect = x.Rel == ".";
            var full = isRootDirect ? current.Root : rootBase + x.Rel;
            var sep = x.Rel.LastIndexOf('\\');
            var name = isRootDirect ? "（根目录直接文件）" : sep >= 0 ? x.Rel[(sep + 1)..] : x.Rel;
            var parentRel = isRootDirect ? current.Root : sep > 0 ? x.Rel[..sep] : "";
            var share = Math.Clamp(100.0 * Math.Abs(x.Info.Delta) / maxAbs, 2, 100);
            return new SpaceGrowthItem(
                RelativePath: x.Rel,
                FullPath: full,
                Name: name,
                ParentRelativePath: parentRel,
                PreviousBytes: x.Info.Prev,
                CurrentBytes: x.Info.Curr,
                DeltaBytes: x.Info.Delta,
                IsNew: x.Info.IsNew,
                IsRemoved: x.Info.IsRemoved,
                SharePercent: share);
        }).ToArray();

        var warnings = new List<string>();
        if (baseline.LogicalSize != current.LogicalSize)
            warnings.Add("基线与当前使用的统计口径不同（逻辑大小 / 磁盘占用），差值仅供参考。");
        if (baseline.IsPartial != current.IsPartial || !string.Equals(baseline.ScanMethod, current.ScanMethod, StringComparison.OrdinalIgnoreCase))
            warnings.Add($"基线扫描方式为「{baseline.ScanMethod}」{(baseline.IsPartial ? "（部分结果）" : "")}，当前为「{current.ScanMethod}」{(current.IsPartial ? "（部分结果）" : "")}，权限差异可能影响增量。");

        return new(
            Baseline: ToSummary(baseline),
            ComparedAt: current.CapturedAt,
            CurrentTotalBytes: current.TotalBytes,
            NetDeltaBytes: netDelta,
            TotalGrownBytes: grownTotal,
            TotalShrunkBytes: shrunkTotal,
            ScopeWarning: string.Join(" ", warnings),
            HotspotsOnly: hotspotsOnly,
            Items: items);
    }

    public static SpaceBaselineSummary ToSummary(SpaceBaselineSnapshot snapshot) => new(
        snapshot.Id, snapshot.Root, snapshot.CapturedAt, snapshot.Label, snapshot.Pinned,
        snapshot.LogicalSize, snapshot.ScanMethod, snapshot.IsPartial,
        snapshot.TotalBytes, snapshot.Files, snapshot.Folders);

    private static string ParentRelative(string rel)
    {
        var idx = rel.LastIndexOf('\\');
        return idx > 0 ? rel[..idx] : "";
    }
}
