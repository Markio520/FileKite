using System.Diagnostics;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Indexing;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static void MeasureSizeIndex()
    {
        const int count = 250_000;
        string root = Path.Join(profile, "synthetic-volume");
        var index = new IndexCatalog(Path.Join(profile, "size-benchmark")).ForRoot(root);
        var entries = new SpaceEntry[count + 1];
        entries[0] = new(root, -1, new(new(7, 1, 0), 0, 0, FileAttributes.Directory, 1), 0, 0, 0);
        for (int i = 1; i <= count; i++)
        {
            long size = i <= 10_000 ? (i - 1) / 2 : i;
            entries[i] = new($"sample-{i:D6}.bin", 0, new(new(7, (ulong)i + 1, 0), 0, 0, FileAttributes.Normal, 1), size, size, size);
        }
        using var snapshot = new SpaceSnapshot(root, entries, count, 1, null, new Dictionary<SpaceIssueKind,int>(), [], TimeSpan.Zero, false);
        index.ReplaceLive(snapshot.Metadata, entries.Length, entries, default, null);
        for (int round = 1; round <= 3; round++)
        {
            var timer = Stopwatch.StartNew();
            var matched = index.DuplicateCandidates(root, DuplicateMode.Exact, null, default);
            var ms = timer.Elapsed.TotalMilliseconds;
            Require(matched.Count == 10_000, "Size prefilter changed candidate count.");
            evidence.Add(new { benchmark = "LogicalSize", syntheticIndexRows = count, candidates = matched.Count, round, indexMs = ms });
        }
    }
}
