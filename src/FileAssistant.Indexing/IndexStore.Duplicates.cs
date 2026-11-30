using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.Search;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

public sealed partial class IndexStore
{
    public List<DuplicateFile> DuplicateCandidates(string directory, DuplicateMode mode, long? singleSize, CancellationToken token) =>
        DuplicateCandidates(directory, mode, singleSize, token, 0);

    public List<DuplicateFile> DuplicateCandidates(string directory, DuplicateMode mode, long? singleSize, CancellationToken token,
        long minimumSize) => DuplicateCandidates(directory, mode, singleSize, token, minimumSize, null);

    public List<DuplicateFile> DuplicateCandidates(string directory, DuplicateMode mode, long? singleSize, CancellationToken token,
        long minimumSize, IReadOnlyList<string>? excludedDirectories) =>
        DuplicateCandidates(directory, mode, singleSize, token, minimumSize, excludedDirectories, []);

    public List<DuplicateFile> DuplicateCandidates(string directory, DuplicateMode mode, long? singleSize, CancellationToken token,
        long minimumSize, IReadOnlyList<string>? excludedDirectories, IReadOnlyList<string> protectedBundleNames)
    {
        token.ThrowIfCancellationRequested();
        string recycleBin = Path.Join(Path.GetPathRoot(directory), "$Recycle.Bin");
        if (Within(directory, recycleBin)) return [];
        var excludedPaths = excludedDirectories?.Where(p => Path.IsPathFullyQualified(p)).ToArray() ?? [];
        if (excludedPaths.Any(path => Within(directory, path))) return [];
        using var db = Open(path, false);
        using var interrupt = InterruptOnCancel(db, token);
        try
        {
            using var tx = db.BeginTransaction(deferred: true);
            using var find = Command(db, tx, "SELECT id FROM live_dirs WHERE path=$p0 COLLATE WINORD ORDER BY path=$p0 COLLATE BINARY DESC LIMIT 1", directory);
            if (find.ExecuteScalar() is not long root) throw new DirectoryNotFoundException(directory);
            // Materialize only directory IDs for a subtree. Whole-volume scans need no path construction until sizes match.
            string scope = root == 0 ? "" : " AND e.parent IN dirs";
            // A whole-index exact scan filters by size. Walking the extension index here
            // would read its full tree and look up the table row for each file.
            string entries = root == 0 && mode == DuplicateMode.Exact ? "entries e NOT INDEXED" : "entries e";
            string common = "WITH RECURSIVE dirs(id) AS (SELECT $p0 UNION ALL SELECT e.id FROM entries e JOIN dirs ON e.parent=dirs.id WHERE e.kind=1)";
            // Already-recycled files cannot be cleanup targets or the surviving original.
            var filter = "e.kind<>1 AND e.links<=1 AND (e.flags & 6)=0 AND (e.attrs & 5136)=0 AND e.logical>=$min" + scope;
            using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.Parameters.AddWithValue("$p0", root);
            if (excludedDirectories is not null)
            {
                // Reject managed subtrees and hidden/system entries before grouping by logical size.
                var roots = excludedPaths.Where(p => Within(p, directory)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var names = excludedDirectories.Where(p => !Path.IsPathFullyQualified(p)).Append("$Recycle.Bin")
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var namesSql = AddParameters("$name", names);
                var seed = "SELECT id FROM entries INDEXED BY live_name_order WHERE kind=1 AND name COLLATE WINORD IN (" + namesSql + ")";
                if (roots.Length > 0)
                    seed += " UNION SELECT id FROM live_dirs WHERE path COLLATE WINORD IN (" + AddParameters("$root", roots) + ")";
                seed += " UNION SELECT id FROM entries INDEXED BY live_directory_children WHERE kind=1 AND id<>0 AND (attrs & 4)<>0";
                for (int i = 0; i < protectedBundleNames.Count; i++)
                {
                    var name = protectedBundleNames[i];
                    cmd.Parameters.AddWithValue("$exe" + i, name + ".exe");
                    cmd.Parameters.AddWithValue("$dll" + i, name + ".dll");
                    cmd.Parameters.AddWithValue("$deps" + i, name + ".deps.json");
                    // These lookups use the indexed names, so a bundle can be excluded without opening its files.
                    seed += $"""
                         UNION SELECT p.parent FROM entries p INDEXED BY live_name_order
                         WHERE p.kind<>1 AND p.parent<>0 AND p.name=$exe{i} COLLATE WINORD
                         AND EXISTS (SELECT 1 FROM entries f INDEXED BY live_name_order
                             WHERE f.kind<>1 AND f.name=$dll{i} COLLATE WINORD AND f.parent=p.parent)
                         AND EXISTS (SELECT 1 FROM entries f INDEXED BY live_name_order
                             WHERE f.kind<>1 AND f.name=$deps{i} COLLATE WINORD AND f.parent=p.parent)
                        """;
                }
                common += ", blocked(id) AS (" + seed +
                    " UNION SELECT e.id FROM blocked b JOIN entries e INDEXED BY live_directory_children ON e.parent=b.id AND e.kind=1)";
                filter += " AND (e.attrs & 6)=0 AND e.parent NOT IN blocked";
            }
            else if (Within(recycleBin, directory))
            {
                common += ", trash(id) AS (SELECT id FROM live_dirs WHERE path=$trash COLLATE WINORD" +
                    " UNION ALL SELECT e.id FROM entries e JOIN trash ON e.parent=trash.id WHERE e.kind=1)";
                filter += " AND e.parent NOT IN trash";
                cmd.Parameters.AddWithValue("$trash", recycleBin);
            }
            cmd.Parameters.AddWithValue("$min", singleSize.HasValue ? 0 : Math.Max(0, minimumSize));
            if (singleSize.HasValue)
            {
                filter += " AND e.logical=$size";
                cmd.Parameters.AddWithValue("$size", singleSize.Value);
            }
            else if (mode == DuplicateMode.Exact)
            {
                common += $", sizes(n) AS (SELECT e.logical FROM {entries} WHERE {filter} GROUP BY e.logical HAVING count(*)>1)";
                filter += " AND e.logical IN sizes";
            }
            else
            {
                var kind = mode == DuplicateMode.SimilarVideos ? SearchKind.Video : SearchKind.Images;
                var extensions = SearchRules.Extensions(kind).Split(';');
                filter += " AND WINEXT(e.name_key) IN (" + string.Join(',', extensions.Select((_, i) => "$ext" + i)) + ")";
                for (int i = 0; i < extensions.Length; i++) cmd.Parameters.AddWithValue("$ext" + i, extensions[i].ToUpperInvariant());
            }
            cmd.CommandText = common + " SELECT d.prefix || e.name,e.logical,e.allocated,e.volume,e.file_low,e.file_high,e.modified,e.changed,e.attrs,e.links" +
                $" FROM {entries} JOIN live_dirs d ON d.id=e.parent WHERE {filter}";
            var result = new List<DuplicateFile>();
            using var rows = cmd.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                result.Add(new(rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2),
                    new(new((ulong)rows.GetInt64(3), (ulong)rows.GetInt64(4), (ulong)rows.GetInt64(5)), rows.GetInt64(6),
                        rows.GetInt64(7), (FileAttributes)rows.GetInt32(8), (uint)rows.GetInt64(9))));
            }
            return result;

            string AddParameters(string prefix, string[] values) => string.Join(',', values.Select((value, index) =>
            {
                var key = prefix + index;
                cmd.Parameters.AddWithValue(key, value);
                return key;
            }));
        }
        catch (SqliteException) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
    }
}
