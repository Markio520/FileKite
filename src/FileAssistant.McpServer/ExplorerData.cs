using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Indexing;
using FileAssistant.Infrastructure.FileSystem;
using Microsoft.Data.Sqlite;

namespace FileAssistant.McpServer;

public sealed record ExplorerVolume(string Path, string Label, long? TotalBytes, long? UsedBytes, long? FreeBytes,
    bool Indexed, long EntryCount, DateTimeOffset? Updated)
{
    public bool NameIndexed { get; init; }
    public bool SpaceIndexed => Indexed;
    public IReadOnlyList<IndexedSpaceCategory>? Categories { get; init; }
    public string? CategoryScope => Categories == null ? null : "children";
}
public sealed record VolumeList(IReadOnlyList<ExplorerVolume> Volumes, string? Notice);
public sealed record Breadcrumb(string Name, string Path);
public sealed record ExplorerEntry(string Path, string Name, bool IsDirectory, long? SizeBytes, long? LogicalBytes,
    DateTimeOffset? Modified, bool Partial, string? Snippet = null);
public sealed record ExplorerPage(string Path, IReadOnlyList<Breadcrumb> Breadcrumbs, IReadOnlyList<ExplorerEntry> Entries,
    long? AttributedBytes, long Total, int Offset, int Limit, string Source, string? Notice)
{
    public bool HasMore => (long)Offset + Entries.Count < Total;
    public string? Kind { get; init; }
    public IReadOnlyList<IndexedSpaceCategory>? Categories { get; init; }
    public string? CategoryScope => Categories == null ? null : "children";
}

public sealed class ExplorerData(string profile)
{
    private readonly IndexCatalog catalog = new(Path.Combine(profile, "Indexes"));
    private readonly HashSet<string> recycled = new(StringComparer.Ordinal);
    private const string BuildNotice = "Open FileKite Settings → Search & index to build the shared volume index.";
    private const string NamesOnlyNotice = "Only the name index is available. Finish the space index in FileKite Settings → Search & index.";

    public void Invalidate(IEnumerable<string> paths)
    {
        lock (recycled)
            foreach (var path in paths) recycled.Add(Normalize(path));
    }

    private string[] MissingPaths()
    {
        lock (recycled)
        {
            // Undo in Explorer or recreation at the same path must immediately become visible.
            recycled.RemoveWhere(Path.Exists);
            return [.. recycled];
        }
    }

    internal static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length is < 3 or > 32767 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('/' or '\\') || path.AsSpan(2).Contains(':'))
            throw new ArgumentException("Expected an absolute local drive path.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static List<Breadcrumb> Trail(string path)
    {
        var all = new List<Breadcrumb>();
        for (string? current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            string name = Path.GetFileName(current);
            all.Add(new(name.Length == 0 ? current : name, current));
        }
        all.Reverse();
        return all;
    }

    private IReadOnlyList<IndexInfo> Catalog(out string? notice)
    {
        string? firstIssue = null;
        var locations = catalog.List(issue => firstIssue ??= issue);
        notice = firstIssue == null ? null : "An index could not be read: " + firstIssue;
        return locations;
    }

    public VolumeList ListVolumes(CancellationToken token = default, bool includeCategories = true)
    {
        var indexes = Catalog(out var notice);
        var missing = MissingPaths();
        var volumes = new List<ExplorerVolume>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram))
        {
            token.ThrowIfCancellationRequested();
            var info = indexes.FirstOrDefault(i => string.Equals(i.Root, drive.Name, StringComparison.OrdinalIgnoreCase));
            string label = "";
            SpaceVolume? capacity = null;
            try
            {
                if (drive.IsReady)
                {
                    capacity = SpaceVolume.ReadLocalRoot(drive.Name) ?? new(drive.Name, drive.TotalSize, drive.TotalFreeSpace);
                    label = drive.VolumeLabel;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* A removable drive can go offline. */ }
            IReadOnlyList<IndexedSpaceCategory>? categories = null;
            if (includeCategories && info is { HasFullSnapshot: true })
            {
                try
                {
                    var store = catalog.ForRoot(info.Root);
                    categories = missing.Any(path => IndexStore.Within(path, info.Root))
                        ? store.BrowsePage(info, info.Root, false, 0, 1, missing, token, includeCategories: true).Categories
                        : store.ReadRootCategories(info, token);
                }
                catch (Exception error) when (error is IndexGenerationChangedException or SqliteException or IOException or UnauthorizedAccessException)
                {
                    // A concurrent index commit or an offline volume can make the optional summary unavailable.
                }
            }
            volumes.Add(new(drive.Name, label, capacity?.TotalBytes, capacity?.UsedBytes, capacity?.FreeBytes,
                info?.HasFullSnapshot == true, info == null ? 0 : (long)info.Files + info.Folders, info?.Updated)
            { NameIndexed = info != null, Categories = categories });
        }
        return new(volumes, notice);
    }

    public ExplorerPage Browse(string path, bool large, int offset, int limit, CancellationToken token = default, string? kind = null)
    {
        path = Normalize(path);
        ValidatePage(offset, limit);
        kind = kind?.Trim().ToLowerInvariant();
        kind = kind switch
        {
            null or "all" => null,
            "other" => "files",
            "folders" or "media" or "documents" or "files" => kind,
            _ => throw new ArgumentException("Unknown FileKite space category.", nameof(kind))
        };
        var trail = Trail(path);
        var missing = MissingPaths();
        if (missing.Any(p => IndexStore.Within(path, p))) throw new DirectoryNotFoundException(path);
        string? notice;
        string indexNotice = BuildNotice;
        for (int attempt = 0; ; attempt++)
        {
            var info = Covering(Catalog(out notice), path);
            if (info is not { HasFullSnapshot: true })
            {
                if (info != null) indexNotice = NamesOnlyNotice;
                break;
            }
            try
            {
                var page = catalog.ForRoot(info.Root).BrowsePage(info, path, large, offset, limit, missing, token, kind, includeCategories: true);
                var entries = page.Rows.Select(r => new ExplorerEntry(r.Path, r.Entry.Name, r.Entry.IsDirectory,
                    r.Entry.UnknownAllocation ? null : r.Entry.AllocatedBytes, r.Entry.LogicalBytes < 0 ? null : r.Entry.LogicalBytes,
                    r.Entry.Modified, r.Entry.IsPartial)).ToArray();
                return new(path, trail, entries, page.AttributedBytes, page.Total, offset, limit, "index", notice)
                { Kind = kind, Categories = page.Categories };
            }
            catch (IndexGenerationChangedException) when (attempt == 0) { }
            catch (DirectoryNotFoundException) { break; } // The desktop's watcher may not have indexed a new folder yet.
        }
        if (large)
            return new(path, trail, [], null, 0, offset, limit, "needsIndex", JoinNotice(notice, indexNotice)) { Kind = kind };

        // Never start a recursive disk scan for an unindexed location. Only the selected
        // directory is enumerated. Missing directory aggregates stay unknown.
        var order = Comparer<ListedSpaceFile>.Create((a, b) =>
        {
            int size = ListedBytes(b).CompareTo(ListedBytes(a));
            return size != 0 ? size : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });
        var first = new SortedSet<ListedSpaceFile>(order);
        var categoriesByKind = new Dictionary<string, (long Bytes, int Count, int Unknown)>(StringComparer.Ordinal);
        var countedFiles = new HashSet<SpaceIdentity>();
        long keep = (long)offset + limit;
        long total = 0;
        foreach (var child in IndexEntryReader.Names(path))
        {
            token.ThrowIfCancellationRequested();
            var metadata = child.Restricted(0);
            var category = IndexStore.BrowseCategory(SpaceKinds.Of(metadata));
            long? knownBytes = metadata.UnknownAllocation ? null : metadata.CountedBytes;
            if (knownBytes > 0 && metadata.Stamp.Identity.IsKnown && !countedFiles.Add(metadata.Stamp.Identity)) knownBytes = 0;
            categoriesByKind.TryGetValue(category, out var subtotal);
            categoriesByKind[category] = (subtotal.Bytes + (knownBytes ?? 0),
                subtotal.Count + 1, subtotal.Unknown + (knownBytes == null ? 1 : 0));
            if (kind != null && kind != category) continue;
            total++;
            if (first.Count == keep && order.Compare(child, first.Max) >= 0) continue;
            first.Add(child);
            if (first.Count > keep) first.Remove(first.Max);
        }
        var visible = first.Skip(offset).Select(child =>
        {
            bool folder = child.Attributes.HasFlag(FileAttributes.Directory);
            long bytes = ListedBytes(child);
            return new ExplorerEntry(Path.Join(path, child.Name), child.Name, folder,
                bytes < 0 ? null : bytes, folder ? null : child.Length,
                child.Modified is > 0 and <= 2650467743999999999 ? DateTimeOffset.FromFileTime(child.Modified) : null,
                bytes < 0);
        }).ToArray();
        var categories = categoriesByKind.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new IndexedSpaceCategory(pair.Key, pair.Value.Bytes, pair.Value.Count, pair.Value.Unknown)).ToArray();
        return new(path, trail, visible, null, total, offset, limit, "directory", JoinNotice(notice, indexNotice))
        { Kind = kind, Categories = categories };

        static long ListedBytes(ListedSpaceFile file) => file.Attributes.HasFlag(FileAttributes.Directory) ? -1 : Math.Max(-1, file.Allocation);
    }

    public ExplorerPage Search(string query, string? path, string? type, int offset, int limit, CancellationToken token = default)
    {
        ValidatePage(offset, limit);
        if (query.Length > 2048) throw new ArgumentException("Search text is limited to 2048 characters.");
        var kind = SearchKind.All;
        if (type != null && (!Enum.TryParse(type, true, out kind) || !Enum.IsDefined(kind) || !char.IsAsciiLetter(type.FirstOrDefault())))
            throw new ArgumentException("Unknown FileKite search type.");
        path = string.IsNullOrWhiteSpace(path) ? "" : Normalize(path);
        var trail = Trail(path);
        var missing = MissingPaths();
        var indexes = Catalog(out var notice).Where(i => Directory.Exists(i.Root) && !missing.Any(p => IndexStore.Within(i.Root, p))).ToArray();
        var parent = path.Length == 0 ? null : Covering(indexes, path);
        bool scoped = parent != null;
        // Older folder snapshots can coexist with a volume-wide index. Query each physical
        // location only once, even when paging across multiple stores.
        var sources = parent == null ? Outermost(indexes.Where(i => path.Length == 0 || IndexStore.Within(i.Root, path))) : [parent];
        if (sources.Count == 0 || path.Length != 0 && missing.Any(p => IndexStore.Within(path, p)))
            return new(path, trail, [], null, 0, offset, limit, "needsIndex", JoinNotice(notice, BuildNotice));
        var request = new SearchRequest
        {
            Text = query, Scope = scoped ? SearchScope.Folder : SearchScope.Everything, Folder = path, Kind = kind,
            Offset = offset, PageSize = limit, ContentLimitMB = SearchRules.MayContainContentFilter(query) ? WorkbenchProfile.Resolve(profile).ContentLimit() : null,
            PinyinSearch = true, IncludeDirectoryUsage = true
        };
        SearchPage page;
        try { page = IndexedFileSearch.Query(sources.Select(i => catalog.ForRoot(i.Root)), request, token, null, missing); }
        catch (DirectoryNotFoundException)
        {
            return new(path, trail, [], null, 0, offset, limit, "needsIndex", JoinNotice(notice, BuildNotice));
        }
        var content = ContentPreviewQuery.FromRequest(request);
        var rows = page.Items.Select(f => new ExplorerEntry(f.FullPath, f.Name, f.IsFolder,
            f.IsFolder ? f.DirectoryUsage?.Bytes : f.Size, f.Size, f.Modified, f.DirectoryUsage?.Partial == true,
            content?.Terms.Select(term => LocalSearchFiles.TryExtractSnippet(f.FullPath, term, content.LimitMB, token))
                .FirstOrDefault(snippet => snippet is not null))).ToArray();
        bool partial = page.IsPartialIndex || sources.Any(i => !i.HasFullSnapshot) || !scoped && (path.Length != 0 ||
            DriveInfo.GetDrives().Any(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady &&
                !sources.Any(i => string.Equals(i.Root, d.Name, StringComparison.OrdinalIgnoreCase))));
        return new(path, trail, rows, null, page.Total, offset, limit, partial ? "partialIndex" : "index",
            partial ? JoinNotice(notice, "Showing available indexed locations. " + BuildNotice) : notice);
    }

    private static IndexInfo? Covering(IEnumerable<IndexInfo> indexes, string path) => indexes.Where(i => IndexStore.Within(path, i.Root))
        .OrderByDescending(i => i.HasFullSnapshot).ThenByDescending(i => i.Root.Length).FirstOrDefault();

    private static List<IndexInfo> Outermost(IEnumerable<IndexInfo> indexes)
    {
        var selected = new List<IndexInfo>();
        foreach (var info in indexes.OrderBy(i => i.Root.Length))
            if (!selected.Any(parent => IndexStore.Within(info.Root, parent.Root))) selected.Add(info);
        return selected;
    }

    private static string JoinNotice(string? issue, string message) => issue == null ? message : issue + " " + message;

    private static void ValidatePage(int offset, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit), "Page size must be between 1 and 100.");
    }
}
