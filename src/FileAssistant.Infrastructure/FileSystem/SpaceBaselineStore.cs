using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileAssistant.Core;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.FileSystem;

public sealed class SpaceBaselineStore(string? rootDirectory = null) : ISpaceBaselineStore
{
    private const int MaxAutoSnapshots = 10;
    private const int MaxPinnedSnapshots = 20;
    private static readonly TimeSpan MinAutoCaptureGap = TimeSpan.FromMinutes(30);
    private readonly object gate = new();

    private string BaseDirectory => rootDirectory ?? Path.Combine(AppProfile.Directory, "SpaceSnapshots");

    public IReadOnlyList<SpaceBaselineSummary> List(string root)
    {
        lock (gate)
        {
            return ReadIndex(ScopeDirectory(root))
                .OrderByDescending(s => s.CapturedAt)
                .ToArray();
        }
    }

    public SpaceBaselineSnapshot? Load(string root, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (gate)
        {
            var path = SnapshotPath(ScopeDirectory(root), id);
            if (!File.Exists(path)) return null;
            try
            {
                using var file = File.OpenRead(path);
                using var gz = new GZipStream(file, CompressionMode.Decompress);
                return JsonSerializer.Deserialize(gz, SpaceDataJsonContext.Default.SpaceBaselineSnapshot);
            }
            catch { return null; }
        }
    }

    public SpaceBaselineSummary Save(SpaceBaselineSnapshot snapshot, bool autoCapture)
    {
        lock (gate)
        {
            var dir = ScopeDirectory(snapshot.Root);
            Directory.CreateDirectory(dir);
            using var writer = new Persistence.ProfileWriteLock(dir);
            var index = ReadIndex(dir);

            if (autoCapture)
            {
                var latestAuto = index.Where(s => !s.Pinned).OrderByDescending(s => s.CapturedAt).FirstOrDefault();
                if (latestAuto is not null &&
                    (snapshot.CapturedAt - latestAuto.CapturedAt) < MinAutoCaptureGap &&
                    Math.Abs(snapshot.TotalBytes - latestAuto.TotalBytes) < 1024 * 1024 &&
                    latestAuto.LogicalSize == snapshot.LogicalSize)
                {
                    return latestAuto;
                }
            }

            var path = SnapshotPath(dir, snapshot.Id);
            var temp = path + ".tmp";
            try
            {
                using (var file = File.Create(temp))
                using (var gz = new GZipStream(file, CompressionLevel.Fastest))
                    JsonSerializer.Serialize(gz, snapshot, SpaceDataJsonContext.Default.SpaceBaselineSnapshot);
                File.Move(temp, path, overwrite: true);
            }
            finally { if (File.Exists(temp)) try { File.Delete(temp); } catch { } }

            var summary = SpaceGrowthEngine.ToSummary(snapshot);
            index.RemoveAll(s => string.Equals(s.Id, summary.Id, StringComparison.OrdinalIgnoreCase));
            index.Add(summary);

            Prune(dir, index, pinned: false, MaxAutoSnapshots);
            Prune(dir, index, pinned: true, MaxPinnedSnapshots);
            WriteIndex(dir, index);
            return summary;
        }
    }

    public bool Delete(string root, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (gate)
        {
            var dir = ScopeDirectory(root);
            using var writer = new Persistence.ProfileWriteLock(dir);
            var index = ReadIndex(dir);
            var removed = index.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            var path = SnapshotPath(dir, id);
            if (File.Exists(path)) try { File.Delete(path); } catch { }
            if (removed) WriteIndex(dir, index);
            return removed;
        }
    }

    private string ScopeDirectory(string root)
    {
        var norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)))[..16];
        return Path.Combine(BaseDirectory, hash);
    }

    private static string SnapshotPath(string dir, string id) => Path.Combine(dir, SanitizeId(id) + ".json.gz");

    private static string SanitizeId(string id) =>
        new(id.Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_').ToArray());

    private static List<SpaceBaselineSummary> ReadIndex(string dir)
    {
        var indexPath = Path.Combine(dir, "index.json");
        if (!File.Exists(indexPath)) return [];
        try
        {
            var list = JsonSerializer.Deserialize(File.ReadAllText(indexPath), SpaceDataJsonContext.Default.ListSpaceBaselineSummary) ?? [];
            return list.Where(s => File.Exists(SnapshotPath(dir, s.Id))).ToList();
        }
        catch { return []; }
    }

    private static void WriteIndex(string dir, List<SpaceBaselineSummary> list)
    {
        var indexPath = Path.Combine(dir, "index.json");
        var temp = indexPath + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(list.OrderByDescending(s => s.CapturedAt).ToArray(), SpaceDataJsonContext.Default.SpaceBaselineSummaryArray));
            File.Move(temp, indexPath, overwrite: true);
        }
        finally { if (File.Exists(temp)) try { File.Delete(temp); } catch { } }
    }

    private static void Prune(string dir, List<SpaceBaselineSummary> list, bool pinned, int maxCount)
    {
        var excess = list.Where(s => s.Pinned == pinned).OrderByDescending(s => s.CapturedAt).Skip(maxCount).ToArray();
        foreach (var item in excess)
        {
            list.Remove(item);
            var path = SnapshotPath(dir, item.Id);
            if (File.Exists(path)) try { File.Delete(path); } catch { }
        }
    }
}
