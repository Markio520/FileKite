using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

public sealed record IndexedSpacePage(IReadOnlyList<IndexRow> Rows, long Total, long? AttributedBytes)
{
    public IReadOnlyList<IndexedSpaceCategory>? Categories { get; init; }
}

public sealed partial class IndexStore
{
    private const int BrowseRangeSize = 128;
    private const int BrowseRangeCount = 12;
    private const int BrowseRangePathCharacters = 256 * 1024;
    private static readonly Lock BrowseRangesGate = new();
    private static readonly Dictionary<BrowseRangeKey, IndexedSpacePage> BrowseRanges = [];
    private readonly record struct BrowseRangeKey(string DatabasePath, string Generation, string Directory, string? Kind, bool Categories);

    // Older standalone snapshots have only parent IDs. Build their directory paths in the
    // reader's private TEMP database. Live, compact and bootstrap indexes already store them.
    internal static bool PrepareDirectoryLookup(SqliteConnection db, SqliteTransaction tx, string indexRoot)
    {
        using var check = Command(db, tx, "SELECT 1 FROM sqlite_schema WHERE name='live_dirs'");
        if (check.ExecuteScalar() != null) return true;
        Run(db, tx, """
            CREATE TEMP TABLE live_dirs(id INTEGER PRIMARY KEY,path TEXT,prefix TEXT,own_flags INTEGER);
            WITH RECURSIVE dirs(id,path,prefix,flags) AS (
                SELECT id,$p0,rtrim($p0,char(92))||char(92),flags FROM entries WHERE id=0
                UNION ALL SELECT e.id,d.prefix||e.name,d.prefix||e.name||char(92),e.flags
                FROM dirs d JOIN entries e ON e.parent=d.id WHERE e.kind=1)
            INSERT INTO live_dirs SELECT * FROM dirs;
            CREATE INDEX temp.directory_paths ON live_dirs(path COLLATE WINORD);
            """, indexRoot);
        return false;
    }

    // Successful recycle operations can precede the desktop writer's next journal batch.
    // Keep their exclusions inside this reader's transaction, including all descendants.
    internal static bool PrepareMissingRows(SqliteConnection db, SqliteTransaction tx, string indexRoot, IReadOnlyList<string>? paths)
    {
        if (paths == null || paths.Count == 0) return false;
        var relevant = paths.Where(p => Within(p, indexRoot)).ToArray();
        if (relevant.Length == 0) return false;
        Run(db, tx, "CREATE TEMP TABLE missing_roots(id INTEGER PRIMARY KEY)");
        foreach (string missing in relevant)
            Run(db, tx, """
                INSERT OR IGNORE INTO missing_roots SELECT e.id FROM live_dirs d JOIN entries e ON e.parent=d.id
                WHERE d.path=$p0 COLLATE WINORD AND e.name=$p1 COLLATE WINORD
                ORDER BY d.path=$p0 COLLATE BINARY DESC,e.name=$p1 COLLATE BINARY DESC LIMIT 1
                """, Path.GetDirectoryName(missing), Path.GetFileName(missing));
        using var check = Command(db, tx, "SELECT 1 FROM missing_roots LIMIT 1");
        if (check.ExecuteScalar() == null) return false;
        Run(db, tx, """
            CREATE TEMP TABLE missing_rows(id INTEGER PRIMARY KEY);
            WITH RECURSIVE gone(id) AS (SELECT id FROM missing_roots UNION
                SELECT e.id FROM gone JOIN entries e ON e.parent=gone.id)
            INSERT INTO missing_rows SELECT id FROM gone;
            """);
        return true;
    }

    public IndexedSpacePage BrowsePage(IndexInfo info, string directory, bool largeFiles, int offset, int limit,
        IReadOnlyList<string> unavailablePaths, CancellationToken token, string? kind = null, bool includeCategories = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        return Read(info, token, (db, tx) =>
        {
            // A read transaction checks the published generation before using a cached range.
            // Pending recycle exclusions are local to the caller and must never enter the shared cache.
            bool cacheRange = largeFiles && (long)offset + limit <= BrowseRangeSize && !string.Equals(directory, info.Root, StringComparison.OrdinalIgnoreCase) &&
                !unavailablePaths.Any(missing => Within(missing, info.Root));
            var key = new BrowseRangeKey(path, info.Generation, directory, kind, includeCategories);
            if (cacheRange)
            {
                lock (BrowseRangesGate)
                    if (BrowseRanges.TryGetValue(key, out var cached)) return SliceBrowseRange(cached, offset, limit);
            }
            PrepareDirectoryLookup(db, tx, info.Root);
            using var resolve = Command(db, tx, """
                SELECT id,prefix FROM live_dirs WHERE path=$p0 COLLATE WINORD ORDER BY path=$p0 COLLATE BINARY DESC LIMIT 1
                """, directory);
            long folder;
            string prefix;
            using (var directoryRow = resolve.ExecuteReader())
            {
                if (!directoryRow.Read()) throw new DirectoryNotFoundException(directory);
                folder = directoryRow.GetInt64(0);
                prefix = directoryRow.GetString(1);
            }
            bool omitMissing = PrepareMissingRows(db, tx, info.Root, unavailablePaths);
            string counted = "counted", allocated = "allocated", logical = "logical";
            if (omitMissing)
            {
                Run(db, tx, """
                    CREATE TEMP TABLE adjustments(id INTEGER PRIMARY KEY,bytes INTEGER,logical INTEGER);
                    WITH RECURSIVE ancestors(id,bytes,logical) AS (
                        SELECT e.parent,e.counted,max(e.logical,0) FROM entries e WHERE e.id IN missing_roots
                        AND e.parent NOT IN missing_rows
                        UNION ALL SELECT e.parent,a.bytes,a.logical FROM ancestors a JOIN entries e ON e.id=a.id WHERE e.parent>=0)
                    INSERT INTO adjustments SELECT id,sum(bytes),sum(logical) FROM ancestors GROUP BY id;
                    """);
                const string delta = "coalesce((SELECT bytes FROM adjustments WHERE id=entries.id),0)";
                counted += "-" + delta;
                allocated += "-" + delta;
                logical += "-coalesce((SELECT logical FROM adjustments WHERE id=entries.id),0)";
            }
            using var summary = Command(db, tx, $"SELECT CASE WHEN allocated<0 OR (allocated=0 AND (flags&1)<>0) THEN NULL ELSE {counted} END FROM entries WHERE id=$p0", folder);
            long? attributed = info.HasFullSnapshot && summary.ExecuteScalar() is long bytes ? bytes : null;
            string scope = largeFiles ? "kind<>1" : "parent=$p0";
            if (largeFiles && folder != 0)
            {
                // Seek the directory path index once. The binary prefix check keeps case-distinct siblings separate.
                Run(db, tx, """
                    CREATE TEMP TABLE browse_parents(id INTEGER PRIMARY KEY);
                    INSERT INTO browse_parents VALUES($p0);
                    INSERT INTO browse_parents SELECT id FROM live_dirs
                    WHERE path>=$p1 COLLATE WINORD AND path<$p2 COLLATE WINORD AND substr(path,1,length($p1))=$p1 COLLATE BINARY;
                    """, folder, prefix, prefix[..^1] + ']'); // ']' follows '\' in the index collation.
                scope += " AND parent IN (SELECT id FROM browse_parents)";
            }
            if (kind != null) scope += " AND " + BrowseCategoryPredicate(kind);
            if (omitMissing) scope += " AND id NOT IN missing_rows";
            using var cmd = Command(db, tx, "SELECT count(*) FROM entries WHERE " + scope, folder);
            long total = largeFiles && folder == 0 && kind == null && !omitMissing ? info.Files : (long)cmd.ExecuteScalar()!;
            // A folder page uses the pre-aggregated per-directory sizes. A whole-volume top
            // uses the allocated-size index. Only the requested rows need path construction.
            string columns = Columns.Replace("logical,allocated,counted", $"{logical},{allocated},{counted}", StringComparison.Ordinal);
            string order = largeFiles ? "allocated" : allocated;
            cmd.CommandText = "SELECT " + columns + ",(SELECT prefix FROM live_dirs WHERE id=entries.parent) FROM entries WHERE "
                + scope + " ORDER BY " + order + " DESC,id LIMIT $limit OFFSET $offset";
            cmd.Parameters.AddWithValue("$limit", cacheRange ? BrowseRangeSize : limit);
            cmd.Parameters.AddWithValue("$offset", cacheRange ? 0 : offset);
            var result = new List<IndexRow>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var entry = GetEntry(reader);
                    result.Add(new(reader.GetInt32(0), reader.GetString(14) + entry.Name, entry));
                }
            }
            var page = new IndexedSpacePage(result, total, attributed)
            { Categories = includeCategories ? BrowseCategories(db, tx, folder, omitMissing, counted, token) : null };
            if (!cacheRange) return page;
            token.ThrowIfCancellationRequested();
            if (result.Sum(row => (long)row.Path.Length + row.Entry.Name.Length) <= BrowseRangePathCharacters)
            {
                lock (BrowseRangesGate)
                {
                    if (BrowseRanges.Count >= BrowseRangeCount && !BrowseRanges.ContainsKey(key))
                        BrowseRanges.Remove(BrowseRanges.First().Key);
                    BrowseRanges[key] = page;
                }
            }
            return SliceBrowseRange(page, offset, limit);
        });
    }

    private static IndexedSpacePage SliceBrowseRange(IndexedSpacePage page, int offset, int limit) => page with
    {
        Rows = page.Rows.Skip(offset).Take(limit).ToArray(),
        Categories = page.Categories?.ToArray()
    };
}
