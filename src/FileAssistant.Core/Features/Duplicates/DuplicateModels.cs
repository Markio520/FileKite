using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Core.Features.Duplicates;

public enum DuplicateMode { Exact, SimilarImages, SimilarVideos }
public enum KeepRule { LatestModified, EarliestCreated, ShortestPath, DirectoryPriority }
public sealed record DuplicateFile(string Path, long Size, long Allocated, SpaceStamp Stamp, DateTime CreatedUtc = default);
public sealed record DuplicateGroup(IReadOnlyList<DuplicateFile> Files)
{
    public int? Similarity { get; init; }
    public IReadOnlyDictionary<string,(uint Width,uint Height)>? ImageSizes { get; init; }
    public long Reclaimable => Files.Sum(f => Math.Max(0, f.Allocated)) - Files.Min(f => Math.Max(0, f.Allocated));
}

public static class DuplicateSelection
{
    public static DuplicateFile Keep(DuplicateGroup group, KeepRule rule, IReadOnlyList<string> directories)
    {
        int Priority(string file)
        {
            for (int i = 0; i < directories.Count; i++)
            {
                var directory = directories[i];
                var prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
                if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return int.MaxValue;
        }
        var ordered = rule switch
        {
            KeepRule.LatestModified => group.Files.OrderByDescending(f => f.Stamp.Modified),
            KeepRule.EarliestCreated => group.Files.OrderBy(f => f.CreatedUtc),
            KeepRule.DirectoryPriority => group.Files.OrderBy(f => Priority(f.Path)),
            _ => group.Files.OrderBy(f => f.Path.Length)
        };
        return ordered.ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal).First();
    }
}

public interface ISimilarVideoScanner
{
    Task<DuplicateReport> ScanAsync(IReadOnlyList<DuplicateFile> candidates, int similarity,
        IProgress<DuplicateProgress>? progress, CancellationToken token);
}

public sealed record DuplicateProgress(string Stage, int Done, int Total)
{
    public long GroupBytesRead { get; init; }
    public long GroupBytes { get; init; }
}
public sealed record DuplicateReport(IReadOnlyList<DuplicateGroup> Groups, int Candidates, int PartialReads, int FullReads,
    int Skipped, TimeSpan Elapsed)
{
    public long ContentBytesRead { get; init; }
    public long ThrottledBytes { get; init; }
    public int CacheHits { get; init; }
    public ExactScanMetrics? ExactMetrics { get; init; }
}

// Totals for stages executed by workers sum their elapsed time, including time spent waiting.
public sealed record ExactScanMetrics(
    int OpenedFiles, TimeSpan VerifyMetadata, int JournalReads, int ZeroJournalSequences, int UnavailableJournalSequences,
    TimeSpan VerifyJournal, long SampledBytes, TimeSpan SampleContent, long FullyReadBytes, TimeSpan FullHash,
    TimeSpan ReadBudgetWait, int LoadedFingerprints, int RetainedFingerprints, TimeSpan LoadArchive, TimeSpan SaveArchive);
