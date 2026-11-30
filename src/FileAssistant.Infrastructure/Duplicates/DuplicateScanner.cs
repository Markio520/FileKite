using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Engines;
using FileAssistant.Infrastructure.FileSystem;
using ImageMagick;

namespace FileAssistant.Infrastructure.Duplicates;

public sealed class DuplicateScanner(ISimilarVideoScanner? videos = null, string? exactCachePath = null)
{
    private const int ImageCacheCapacity = 16_384;
    private Dictionary<string, CachedImage>? imageCache;

    private readonly record struct CachedImage(SpaceStamp Stamp, DateTime CreatedUtc, long Size, ImageFingerprint Key)
    {
        public bool Matches(DuplicateFile file) => Stamp == file.Stamp && CreatedUtc == file.CreatedUtc && Size == file.Size;
    }

    public Task<DuplicateReport> ScanAsync(IReadOnlyList<DuplicateFile> indexed, DuplicateMode mode, int similarity,
        string? reference, IProgress<DuplicateProgress>? progress, CancellationToken token) =>
        ScanAsync(indexed, mode, similarity, reference, progress, token, adaptiveReads: false);

    public async Task<DuplicateReport> ScanAsync(IReadOnlyList<DuplicateFile> indexed, DuplicateMode mode, int similarity,
        string? reference, IProgress<DuplicateProgress>? progress, CancellationToken token, bool adaptiveReads)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(similarity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(similarity, 100);
        token.ThrowIfCancellationRequested();
        if (mode == DuplicateMode.SimilarVideos)
        {
            if (videos is null) throw new NotSupportedException("未安装相似视频查重组件。");
            return await videos.ScanAsync(indexed, similarity, progress, token).ConfigureAwait(false);
        }
        if (mode == DuplicateMode.Exact)
            return await Task.Run(() => Exact.Scan(indexed, reference, progress, token, adaptiveReads), token).ConfigureAwait(false);
        return await ScanImagesAsync(indexed, similarity, progress, token).ConfigureAwait(false);
    }

    private async Task<DuplicateReport> ScanImagesAsync(IReadOnlyList<DuplicateFile> indexed, int similarity,
        IProgress<DuplicateProgress>? progress, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        int skipped = 0, full = 0, hits = 0, done = 0;
        var files = indexed.DistinctBy(f => f.Path, StringComparer.Ordinal).ToArray();
        Array.Sort(files, static (a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        var images = new (ImageFingerprint Key, bool Reusable)?[files.Length];
        var previous = Volatile.Read(ref imageCache);
        var volumes = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token };
        Report("图片指纹", 0, files.Length);
        await Parallel.ForAsync(0, files.Length, options, (i, ct) =>
        {
            try
            {
                var file = files[i];
                var root = Path.GetPathRoot(file.Path);
                bool local = root is { Length: 3 } && volumes.GetOrAdd(root, static path => LocalNtfsRoot(path) is not null);
                using var stream = OpenVerified(file, FileOptions.SequentialScan, out var live, local, bufferSize: 4096);
                // Reuse a fingerprint only after confirming the live revision on the opened NTFS handle.
                bool reusable = local && live.Stamp.Changed > 0 && live.CreatedUtc != default;
                ImageFingerprint key;
                if (reusable && previous?.TryGetValue(live.Path, out var cached) == true && cached.Matches(live))
                {
                    key = cached.Key;
                    Interlocked.Increment(ref hits);
                }
                else
                {
                    Interlocked.Increment(ref full);
                    key = ImageFingerprint.Read(live.Path, stream, ct);
                }
                ct.ThrowIfCancellationRequested();
                files[i] = live;
                images[i] = (key, reusable);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or MagickException or FileProcessingException)
            { Interlocked.Increment(ref skipped); }
            Report("图片指纹", Interlocked.Increment(ref done), files.Length);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        var clusters = new List<List<(DuplicateFile File, ImageFingerprint Key)>>();
        var scores = new Dictionary<List<(DuplicateFile File, ImageFingerprint Key)>, int>();
        Dictionary<string, CachedImage>? next = null;
        int valid = files.Length - skipped;
        done = 0;
        Report("比较图片", 0, valid);
        for (int i = 0; i < files.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (images[i] is not { } decoded) continue;
            var file = files[i];
            if (decoded.Reusable && (next?.Count ?? 0) < ImageCacheCapacity)
            {
                next ??= new(Math.Min(valid, ImageCacheCapacity), StringComparer.Ordinal);
                next.Add(file.Path, new(file.Stamp, file.CreatedUtc, file.Size, decoded.Key));
            }
            List<(DuplicateFile, ImageFingerprint)>? match = null;
            foreach (var cluster in clusters)
            {
                token.ThrowIfCancellationRequested();
                int score = 100;
                foreach (var member in cluster)
                {
                    score = Math.Min(score, member.Key.Similarity(decoded.Key));
                    if (score < similarity) break;
                }
                if (score < similarity) continue;
                scores[cluster] = Math.Min(scores.GetValueOrDefault(cluster, 100), score);
                match = cluster;
                break;
            }
            if (match is null) clusters.Add([(file, decoded.Key)]); else match.Add((file, decoded.Key));
            Report("比较图片", ++done, valid);
        }
        var groups = clusters.Where(g => g.Count > 1).Select(g => new DuplicateGroup(g.Select(x => x.File).ToArray())
        {
            Similarity = scores[g],
            ImageSizes = g.ToDictionary(x => x.File.Path, x => (x.Key.Width, x.Key.Height), StringComparer.Ordinal)
        }).OrderByDescending(g => g.Reclaimable).ThenBy(g => g.Files[0].Path, StringComparer.Ordinal).ToArray();
        token.ThrowIfCancellationRequested();
        Volatile.Write(ref imageCache, next);
        return new(groups, files.Length, 0, full, skipped, clock.Elapsed) { CacheHits = hits };

        void Report(string stage, int done, int total)
        {
            if (done == total || done % Math.Max(1, total / 100) == 0) progress?.Report(new(stage, done, total));
        }
    }

    private ExactDuplicateScan Exact { get; } = new(exactCachePath);
    public void TrimDriveCache()
    {
        Exact.TrimDriveCache();
        Volatile.Write(ref imageCache, null);
    }

    internal static string? LocalNtfsRoot(string path)
    {
        var root = Path.GetPathRoot(path);
        if (root is not { Length: 3 } || root[1] != ':' || root[2] != '\\') return null;
        try
        {
            var drive = new DriveInfo(root);
            return drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS" ? root : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static FileStream OpenVerified(DuplicateFile file, FileOptions options, out DuplicateFile live, bool local = false, int bufferSize = 1)
    {
        FileStream stream;
        if (local && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100))
        {
            var path = Path.GetFullPath(file.Path);
            var handle = SpaceFileMetadata.OpenLocalDuplicate(path, options == FileOptions.SequentialScan);
            try { stream = new FileStream(handle, FileAccess.Read, bufferSize); }
            catch { handle.Dispose(); throw; }
        }
        else
        {
            SpaceScanner.CheckAncestors(file.Path);
            stream = new FileStream(file.Path, new FileStreamOptions
            {
                Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, BufferSize = bufferSize, Options = options
            });
        }
        try
        {
            var actual = SpaceFileMetadata.ReadDuplicateFile(stream.SafeFileHandle, out var created);
            if (!actual.Stamp.Identity.IsKnown || actual.Stamp.IsDirectory || actual.Stamp.IsReparsePoint || actual.Cloud ||
                (actual.Stamp.Attributes & DuplicatePathPolicy.ExcludedAttributes) != 0 ||
                actual.Stamp.Links != 1 || actual.Length != file.Size ||
                file.Stamp.Identity.IsKnown && actual.Stamp.Identity != file.Stamp.Identity ||
                file.CreatedUtc != default && (actual.Stamp != file.Stamp || created != file.CreatedUtc))
                throw new IOException("文件身份、内容或链接状态已变化。");
            live = file.CreatedUtc == default
                ? file with { Stamp = actual.Stamp, Allocated = actual.Allocation, CreatedUtc = created }
                : file;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }
}
