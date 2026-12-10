using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Core.Tests;

public sealed class SpaceGrowthTests
{
    private static SpaceSnapshot BuildSnapshot(string root, (string RelPath, bool IsDir, long Bytes)[] items, string method = "目录扫描", bool isPartial = false)
    {
        var entries = new List<SpaceEntry>
        {
            new(root, -1, new(new(1, 1, 0), 0, 0, FileAttributes.Directory, 1), 0, 0, 0)
        };
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [""] = 0 };
        ulong nextId = 2;
        foreach (var (rel, isDir, bytes) in items)
        {
            var sep = rel.LastIndexOf('\\');
            var parentRel = sep > 0 ? rel[..sep] : "";
            var name = sep >= 0 ? rel[(sep + 1)..] : rel;
            var parentId = ids[parentRel];
            var flags = isPartial && isDir && rel.Length == 0 ? SpaceEntryFlags.Partial : SpaceEntryFlags.None;
            var stamp = new SpaceStamp(new(1, nextId++, 0), 0, 0, isDir ? FileAttributes.Directory : FileAttributes.Normal, 1);
            var id = entries.Count;
            entries.Add(new(name, parentId, stamp, bytes, bytes, bytes, flags));
            if (isDir) ids[rel] = id;
        }
        // Compute root total as sum of top-level children.
        var rootTotal = entries.Where(e => e.Parent == 0).Sum(e => e.CountedBytes);
        entries[0] = entries[0] with { LogicalBytes = rootTotal, AllocatedBytes = rootTotal, CountedBytes = rootTotal, Flags = isPartial ? SpaceEntryFlags.Partial : SpaceEntryFlags.None };
        return new SpaceSnapshot(root, entries, items.Count(i => !i.IsDir), items.Count(i => i.IsDir) + 1, null,
            new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.FromMilliseconds(10), false)
        { ScanMethod = method };
    }

    [Fact]
    public void HotspotCompareSuppressesAncestorsExplainedByChildGrowthAndKeepsDirectGrowth()
    {
        const long MB = 1024 * 1024;
        var before = BuildSnapshot(@"C:\", [
            ("Users", true, 200 * MB),
            (@"Users\Me", true, 200 * MB),
            (@"Users\Me\Temp", true, 100 * MB),
            ("DirectFolder", true, 50 * MB)
        ]);
        var after = BuildSnapshot(@"C:\", [
            ("Users", true, 1200 * MB),
            (@"Users\Me", true, 1200 * MB),
            (@"Users\Me\Temp", true, 1100 * MB), // +1000 MB explains 100% of Users & Users\Me
            ("DirectFolder", true, 350 * MB)     // +300 MB directly in folder (no child folders)
        ]);

        var snapA = SpaceGrowthEngine.Capture(before, logical: false, "before", pinned: false);
        var snapB = SpaceGrowthEngine.Capture(after, logical: false, "after", pinned: false);

        var hotspots = SpaceGrowthEngine.Compare(snapA, snapB, hotspotsOnly: true);
        Assert.Equal(1300 * MB, hotspots.NetDeltaBytes);
        Assert.Equal(["Users\\Me\\Temp", "DirectFolder"], hotspots.Items.Select(i => i.RelativePath).ToArray());
        Assert.Equal(1000 * MB, hotspots.Items[0].DeltaBytes);
        Assert.Equal(300 * MB, hotspots.Items[1].DeltaBytes);

        var all = SpaceGrowthEngine.Compare(snapA, snapB, hotspotsOnly: false);
        Assert.Equal(4, all.Items.Count);
    }

    [Fact]
    public void CompareFlagsNewRemovedAndScopeMismatchWarnings()
    {
        const long MB = 1024 * 1024;
        var before = BuildSnapshot(@"D:\", [
            ("OldCache", true, 40 * MB)
        ], method: "目录扫描", isPartial: true);
        var after = BuildSnapshot(@"D:\", [
            ("NewGame", true, 200 * MB)
        ], method: "NTFS MFT", isPartial: false);

        var snapA = SpaceGrowthEngine.Capture(before, logical: false, "A", pinned: false);
        var snapB = SpaceGrowthEngine.Capture(after, logical: false, "B", pinned: false);
        var report = SpaceGrowthEngine.Compare(snapA, snapB, hotspotsOnly: true);

        Assert.NotEmpty(report.ScopeWarning);
        Assert.Equal(160 * MB, report.NetDeltaBytes);
        var added = Assert.Single(report.Items, i => i.RelativePath == "NewGame");
        Assert.True(added.IsNew);
        var removed = Assert.Single(report.Items, i => i.RelativePath == "OldCache");
        Assert.True(removed.IsRemoved);
        Assert.Equal(-40 * MB, removed.DeltaBytes);
    }

    [Fact]
    public void DirectRootFileDeltaAppearsAsSyntheticRowAndLegacyBaselinesAvoidFalsePositives()
    {
        const long MB = 1024 * 1024;
        var before = BuildSnapshot(@"D:\TestRoot", [
            ("Sub", true, 20 * MB),
            ("rootA.bin", false, 10 * MB)
        ]);
        var after = BuildSnapshot(@"D:\TestRoot", [
            ("Sub", true, 50 * MB),
            ("rootA.bin", false, 10 * MB),
            ("rootB.bin", false, 6 * MB)
        ]);

        var snapA = SpaceGrowthEngine.Capture(before, logical: false, "A", pinned: false);
        var snapB = SpaceGrowthEngine.Capture(after, logical: false, "B", pinned: false);
        Assert.Equal(10 * MB, snapA.DirectRootBytes);
        Assert.Equal(16 * MB, snapB.DirectRootBytes);

        var report = SpaceGrowthEngine.Compare(snapA, snapB, hotspotsOnly: true);
        Assert.Equal(36 * MB, report.NetDeltaBytes);
        Assert.Equal(2, report.Items.Count);
        var rootRow = Assert.Single(report.Items, i => i.RelativePath == ".");
        Assert.Equal("（根目录直接文件）", rootRow.Name);
        Assert.Equal(6 * MB, rootRow.DeltaBytes);
        Assert.Equal(report.NetDeltaBytes, report.Items.Sum(i => i.DeltaBytes));

        // Legacy snapshot (DirectRootBytes == null) must NOT emit a false +16 MB root row.
        var legacyBaseline = snapA with { DirectRootBytes = null };
        var legacyReport = SpaceGrowthEngine.Compare(legacyBaseline, snapB, hotspotsOnly: true);
        Assert.DoesNotContain(legacyReport.Items, i => i.RelativePath == ".");
    }
}
