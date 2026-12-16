using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using FileAssistant.Core.Features.Search;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

public sealed partial class IndexStore
{
    // A derived, disposable accelerator. The canonical records (including all names and identities)
    // stay in entries. A query scans contiguous UTF-8 in bounded pages, including for one or two Chinese characters.
    private const int NamesPerPage = 512;

    private static void BuildNamePages(SqliteConnection db, SqliteTransaction tx, CancellationToken token,
        bool live = false, bool freshLive = false)
    {
        if (CheckVersion(db, tx) >= 3)
        {
            using var writer = new CompactNameWriter(db, tx, live, token);
            if (live)
            {
                StreamLiveNamePages(db, tx, writer, token);
                writer.Finish();
                return;
            }
            using var command = OrderedNameKeys(db, tx, live: false, freshLive: false);
            using var entries = command.ExecuteReader();
            while (entries.Read())
            {
                var name = SQLitePCL.raw.sqlite3_column_blob(entries.Handle, 1);
                writer.Add(entries.GetInt32(0), name);
            }
            writer.Finish();
            return;
        }
        // An older snapshot may receive a journal batch while the schema upgrade is pending.
        using var read = OrderedNameKeys(db, tx, live, freshLive);
        using var insert = db.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = "INSERT INTO name_pages(page,keys,ids) VALUES($page,$keys,$ids)";
        var number = insert.Parameters.Add("$page", SqliteType.Integer);
        var keys = insert.Parameters.Add("$keys", SqliteType.Blob);
        var values = insert.Parameters.Add("$ids", SqliteType.Blob);
        insert.Prepare();
        var utf8 = new ArrayBufferWriter<byte>(16 * 1024);
        var ids = new byte[NamesPerPage * sizeof(int)];
        int page = 0, count = 0;
        using var rows = read.ExecuteReader();
        while (rows.Read())
        {
            var name = SQLitePCL.raw.sqlite3_column_blob(rows.Handle, 1);
            if (freshLive)
                AppendUpperName(utf8, name);
            else
                utf8.Write(name);
            utf8.GetSpan(1)[0] = 0; // NUL cannot occur in a Windows filename.
            utf8.Advance(1);
            BinaryPrimitives.WriteInt32LittleEndian(ids.AsSpan(count * sizeof(int)), rows.GetInt32(0));
            if (++count == NamesPerPage) Flush();
        }
        if (count > 0) Flush();

        void Flush()
        {
            token.ThrowIfCancellationRequested();
            number.Value = page++;
            keys.Value = utf8.WrittenSpan.ToArray();
            values.Value = count == NamesPerPage ? ids : ids.AsSpan(0, count * sizeof(int)).ToArray();
            insert.ExecuteNonQuery();
            utf8.ResetWrittenCount();
            count = 0;
        }
    }

    private static void StreamLiveNamePages(SqliteConnection db, SqliteTransaction tx, CompactNameWriter writer, CancellationToken token)
    {
        // Stream directly in live_name_order index order (zero SQLite external sorter).
        // Only tie groups sharing an equal WINORD filename resolve live_dirs.prefix to break ties.
        using var command = Command(db, tx, """
            SELECT e.id,CAST(e.name AS BLOB),e.parent FROM entries e INDEXED BY live_name_order
            ORDER BY e.name COLLATE WINORD
            """);
        using var entries = command.ExecuteReader();
        var folded = new ArrayBufferWriter<byte>(256);
        var prevName = new ArrayBufferWriter<byte>(256);
        int prevId = -1, prevParent = -1;
        const int maxInMemoryTies = 512;
        List<(int Id, byte[] Name, byte[] FullPath)>? ties = null;
        Dictionary<int, byte[]>? dirPrefixes = null;
        int prefixBytes = 0;
        bool tiesWritten = false;
        SqliteCommand? prefixCmd = null;
        SqliteCommand? tiedNames = null;

        void Emit(int id, ReadOnlySpan<byte> rawName)
        {
            folded.ResetWrittenCount();
            AppendUpperName(folded, rawName);
            writer.Add(id, folded.WrittenSpan);
        }

        byte[] GetPrefix(int parent)
        {
            dirPrefixes ??= [];
            if (dirPrefixes.TryGetValue(parent, out var cached)) return cached;
            if (prefixCmd is null)
            {
                prefixCmd = db.CreateCommand();
                prefixCmd.Transaction = tx;
                prefixCmd.CommandText = "SELECT CAST(prefix AS BLOB) FROM live_dirs WHERE id=$id";
                prefixCmd.Parameters.Add("$id", SqliteType.Integer);
                prefixCmd.Prepare();
            }
            prefixCmd.Parameters[0].Value = parent;
            var resolved = prefixCmd.ExecuteScalar() as byte[] ?? [];
            if (dirPrefixes.Count >= 8192 || prefixBytes + resolved.Length > 2 * 1024 * 1024)
            {
                dirPrefixes.Clear();
                prefixBytes = 0;
            }
            dirPrefixes[parent] = resolved;
            prefixBytes += resolved.Length;
            return resolved;
        }

        static byte[] JoinUtf8(byte[] prefix, ReadOnlySpan<byte> name)
        {
            var full = new byte[prefix.Length + name.Length];
            prefix.CopyTo(full, 0);
            name.CopyTo(full.AsSpan(prefix.Length));
            return full;
        }

        void FlushTies()
        {
            ties!.Sort(static (a, b) =>
            {
                int c = CompareNames(a.FullPath, b.FullPath);
                if (c != 0) return c;
                c = a.FullPath.AsSpan().SequenceCompareTo(b.FullPath);
                return c != 0 ? c : a.Id.CompareTo(b.Id);
            });
            foreach (var item in ties)
                Emit(item.Id, item.Name);
            ties.Clear();
        }

        void WriteLargeTieGroup()
        {
            tiedNames ??= Command(db, tx, """
                SELECT e.id,CAST(e.name AS BLOB) FROM entries e INDEXED BY live_name_order
                JOIN live_dirs d ON d.id=e.parent
                WHERE e.name=CAST($p0 AS TEXT) COLLATE WINORD AND e.id>0
                ORDER BY (d.prefix||e.name) COLLATE WINORD,(d.prefix||e.name) COLLATE BINARY,e.id
                """, Array.Empty<byte>());
            tiedNames.Parameters[0].Value = prevName.WrittenSpan.ToArray();
            using var rows = tiedNames.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                Emit(rows.GetInt32(0), SQLitePCL.raw.sqlite3_column_blob(rows.Handle, 1));
            }
        }

        try
        {
            while (entries.Read())
            {
                token.ThrowIfCancellationRequested();
                int id = entries.GetInt32(0);
                if (id <= 0) continue;
                var name = SQLitePCL.raw.sqlite3_column_blob(entries.Handle, 1);
                int parent = entries.GetInt32(2);
                if (prevId < 0)
                {
                    prevId = id;
                    prevParent = parent;
                    prevName.Write(name);
                    continue;
                }
                if (CompareNames(prevName.WrittenSpan, name) == 0)
                {
                    if (tiesWritten) continue;
                    ties ??= [];
                    if (ties.Count == maxInMemoryTies)
                    {
                        // Bound memory for repeated names such as desktop.ini across an entire volume.
                        ties.Clear();
                        WriteLargeTieGroup();
                        tiesWritten = true;
                        continue;
                    }
                    if (ties.Count == 0)
                    {
                        var firstBytes = prevName.WrittenSpan.ToArray();
                        ties.Add((prevId, firstBytes, JoinUtf8(GetPrefix(prevParent), firstBytes)));
                    }
                    var nextBytes = name.ToArray();
                    ties.Add((id, nextBytes, JoinUtf8(GetPrefix(parent), nextBytes)));
                }
                else
                {
                    if (ties is { Count: > 0 }) FlushTies();
                    else if (!tiesWritten) Emit(prevId, prevName.WrittenSpan);
                    tiesWritten = false;
                    prevId = id;
                    prevParent = parent;
                    prevName.ResetWrittenCount();
                    prevName.Write(name);
                }
            }
            if (prevId >= 0)
            {
                if (ties is { Count: > 0 }) FlushTies();
                else if (!tiesWritten) Emit(prevId, prevName.WrittenSpan);
            }
        }
        finally
        {
            prefixCmd?.Dispose();
            tiedNames?.Dispose();
        }
    }

    private static SqliteCommand OrderedNameKeys(SqliteConnection db, SqliteTransaction tx, bool live, bool freshLive)
        => Command(db, tx, live ? $"""
            SELECT e.id,CAST(e.{(freshLive ? "name" : "name_key")} AS BLOB) FROM entries e INDEXED BY live_name_order
            JOIN live_dirs d ON d.id=e.parent ORDER BY e.name COLLATE WINORD,(d.prefix||e.name) COLLATE WINORD,(d.prefix||e.name) COLLATE BINARY,e.id
            """ : "SELECT id,CAST(name_key AS BLOB) FROM entries INDEXED BY names WHERE id>0 ORDER BY name_key,id");

    private static void CompactNamePages(SqliteConnection db, SqliteTransaction tx, CancellationToken token)
    {
        Run(db, tx, """
            ALTER TABLE name_pages RENAME TO previous_name_pages;
            CREATE TABLE name_pages(page INTEGER PRIMARY KEY,keys BLOB NOT NULL,ids BLOB NOT NULL);
            """);
        using var writer = new CompactNameWriter(db, tx, IsLive(db, tx), token);
        using (var command = Command(db, tx, "SELECT keys,ids FROM previous_name_pages ORDER BY page"))
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                var keys = SQLitePCL.raw.sqlite3_column_blob(rows.Handle, 0);
                var ids = SQLitePCL.raw.sqlite3_column_blob(rows.Handle, 1);
                while (!ids.IsEmpty)
                {
                    int end = keys.IndexOf((byte)0);
                    if (end < 0 || ids.Length < sizeof(int)) throw IncompleteNames();
                    writer.Add(BinaryPrimitives.ReadInt32LittleEndian(ids), keys[..end]);
                    keys = keys[(end + 1)..];
                    ids = ids[sizeof(int)..];
                }
                if (!keys.IsEmpty) throw IncompleteNames();
            }
        }
        writer.Finish();
        Run(db, tx, "DROP TABLE previous_name_pages");
    }

    private static InvalidDataException IncompleteNames() => new("名称索引不完整，请重新扫描。");

    private static void AppendUpperName(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> name)
    {
        if (Ascii.ToUpper(name, output.GetSpan(name.Length), out int written) != OperationStatus.Done)
        {
            // Fold ordinary mixed-script filenames without constructing decoded and uppercased strings per row.
            // UTF-16 needs at most one code unit per input byte, including replacement characters.
            Span<char> decoded = name.Length <= 768 ? stackalloc char[name.Length] : default;
            Span<char> folded = stackalloc char[decoded.Length];
            int length = decoded.IsEmpty ? -1 : decoded[..Encoding.UTF8.GetChars(name, decoded)].ToUpperInvariant(folded);
            ReadOnlySpan<char> upper = length >= 0 ? folded[..length] : Encoding.UTF8.GetString(name).ToUpperInvariant();
            written = Encoding.UTF8.GetBytes(upper, output.GetSpan(Encoding.UTF8.GetByteCount(upper)));
        }
        output.Advance(written);
    }

    internal static (List<int> Found, int Total) FindNames(SqliteConnection db, SqliteTransaction tx,
        string text, int offset, CancellationToken token, int take = PageSize, HashSet<int>? ignore = null,
        SearchVisibility? visibility = null, bool pinyin = false)
    {
        if (HasPackedNames(db, tx))
        {
            using var search = new CompactNameSearch(db, tx, text, offset, take, token, ignore, visibility, null);
            return search.Read(pinyin, false, null, null);
        }
        var found = new List<int>(Math.Min(take, PageSize));
        if (text.Contains('\0')) return (found, 0);
        var needle = Encoding.UTF8.GetBytes(text.ToUpperInvariant());
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT keys,ids FROM name_pages ORDER BY page";
        using var rows = cmd.ExecuteReader();
        int total = 0;
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            // SQLite owns these spans until the next step of this statement.
            var names = SQLitePCL.raw.sqlite3_column_blob(rows.Handle, 0);
            int hit = names.IndexOf(needle);
            bool hasHan = pinyin && names.IndexOfAnyInRange((byte)0xe3, (byte)0xf3) >= 0;
            if (hit < 0 && !hasHan) continue;
            var ids = SQLitePCL.raw.sqlite3_column_blob(rows.Handle, 1);
            int count = ids.Length / sizeof(int);
            if (ids.Length % sizeof(int) != 0 || names.IsEmpty || names[^1] != 0 || names.Count((byte)0) != count)
                throw new InvalidDataException("名称索引不完整，请重新扫描。");
            if (needle.Length == 0)
            {
                for (int i = 0; i < count; i++)
                    Match(BinaryPrimitives.ReadInt32LittleEndian(ids[(i * sizeof(int))..]));
                continue;
            }
            if (hasHan)
            {
                for (int i = 0; i < count; i++)
                {
                    int end = names.IndexOf((byte)0);
                    var key = names[..end];
                    int id = BinaryPrimitives.ReadInt32LittleEndian(ids[(i * sizeof(int))..]);
                    if (visibility?.Allows(id) != false && (key.IndexOf(needle) >= 0 || key.IndexOfAnyInRange((byte)0xe3, (byte)0xf3) >= 0 &&
                        Core.Features.Search.SearchPinyin.Matches(Encoding.UTF8.GetString(key), text))) Match(id);
                    names = names[(end + 1)..];
                }
                continue;
            }
            int index = 0;
            do
            {
                index += names[..hit].Count((byte)0);
                Match(BinaryPrimitives.ReadInt32LittleEndian(ids[(index * sizeof(int))..]));
                // NUL cannot be part of the term, so the next hit is in a new
                // name once we skip the rest of this one.
                var suffix = names[(hit + needle.Length)..];
                names = suffix[(suffix.IndexOf((byte)0) + 1)..];
                index++;
                hit = names.IndexOf(needle);
            } while (hit >= 0);
        }
        return (found, total);

        void Match(int id)
        {
            if (ignore?.Contains(id) == true || visibility?.Allows(id) == false) return;
            if (total >= offset && found.Count < take) found.Add(id);
            total++;
        }
    }

    private sealed record DirtyNames(string Generation, HashSet<int> Ids);
    private DirtyNames? lastDirtyNames;

    private HashSet<int> DirtyNameIds(SqliteConnection db, SqliteTransaction tx, string generation, CancellationToken token)
    {
        var cached = Volatile.Read(ref lastDirtyNames);
        if (cached?.Generation == generation) return cached.Ids;
        var ids = new HashSet<int>();
        using var query = Command(db, tx, "SELECT id FROM live_dirty");
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            ids.Add(rows.GetInt32(0));
        }
        // The read transaction sees the same commit for both the generation and its IDs.
        // Readers keep their own snapshot even when another reader publishes a newer one.
        Volatile.Write(ref lastDirtyNames, new(generation, ids));
        return ids;
    }

    // Only ordinary first pages reach this cache. The cursor has already checked the
    // committed generation in its read transaction. Never mix visibility maps or keep
    // an old one alive when the user changes exclusions.
    private sealed record NamePage(string Generation, SearchVisibility? Visibility, string Term, string? Extension,
        bool Pinyin, int Take, IReadOnlyList<SearchFile> Rows, int Total);
    private readonly List<NamePage> recentNames = [];

    // Query readers hold their own immutable snapshot. Dropping these references
    // cannot invalidate an active page, selection or transaction.
    public void ReleaseQueryCaches()
    {
        lock (recentNames) recentNames.Clear();
        Volatile.Write(ref lastDirtyNames, null);
        Volatile.Write(ref lastVisibility, null);
        Volatile.Write(ref nameRankVisibility, null);
    }

    internal (IReadOnlyList<SearchFile> Rows, int Total) LiveNames(SqliteConnection db,
        SqliteTransaction tx, string term, int offset, int take, CancellationToken token, SearchVisibility? visibility, bool pinyin,
        string generation, int? knownTotal, string? extension)
    {
        token.ThrowIfCancellationRequested();
        bool remember = offset == 0 && take is > 0 and <= 256 && term.Length <= 256;
        if (remember)
        {
            lock (recentNames)
            {
                foreach (var page in recentNames)
                    if (page.Generation == generation && page.Visibility == visibility && page.Term == term &&
                        page.Extension == extension && page.Pinyin == pinyin && page.Take == take)
                        return (page.Rows, page.Total);
            }
        }
        var result = ReadLiveNames(db, tx, term, offset, take, token, visibility, pinyin, generation, knownTotal, extension);
        if (remember && result.Rows.Sum(row => row.FullPath.Length) <= 32768)
        {
            token.ThrowIfCancellationRequested();
            lock (recentNames)
            {
                if (recentNames.Count > 0 && (recentNames[0].Generation != generation || recentNames[0].Visibility != visibility))
                    recentNames.Clear();
                if (recentNames.Count == 4) recentNames.RemoveAt(0);
                recentNames.Add(new(generation, visibility, term, extension, pinyin, take, result.Rows, result.Total));
            }
        }
        return result;
    }

    private (IReadOnlyList<SearchFile> Rows, int Total) ReadLiveNames(SqliteConnection db,
        SqliteTransaction tx, string term, int offset, int take, CancellationToken token, SearchVisibility? visibility, bool pinyin,
        string generation, int? knownTotal, string? extension)
    {
        const string fields = "d.prefix||e.name,e.attrs,e.logical,e.modified";
        if (term.Length == 0 && extension is null && knownTotal is { } visible && HasPackedNames(db, tx))
        {
            // For an unfiltered page the canonical live_name_order B-tree
            // already interleaves all inserts/deletes. Only equal-name groups
            // need sorting by full path, even with a long journal backlog.
            using var prefix = Command(db, tx, "SELECT " + fields + """
                  FROM entries e INDEXED BY live_name_order CROSS JOIN live_dirs d ON d.id=e.parent
                  WHERE e.id>0
                """ + (visibility is null ? "" : " AND SEARCH_VISIBLE(e.id)") + """
                  ORDER BY e.name COLLATE WINORD,(d.prefix||e.name) COLLATE WINORD,(d.prefix||e.name) COLLATE BINARY
                  LIMIT $p0 OFFSET $p1
                """, take, offset);
            var first = new List<SearchFile>(Math.Min(take, Math.Max(0, visible - offset)));
            using var prefixRows = prefix.ExecuteReader();
            while (prefixRows.Read())
            {
                token.ThrowIfCancellationRequested();
                first.Add(ReadFile(prefixRows));
            }
            return (first, visible);
        }

        var dirty = DirtyNameIds(db, tx, generation, token);
        var key = extension ?? term.ToUpperInvariant();
        string changed = " WHERE e.id IN (SELECT id FROM live_dirty)" + (visibility == null ? "" : " AND SEARCH_VISIBLE(e.id)") + " AND ";
        if (extension != null)
            changed += "e.kind<>1 AND WINEXT(e.name_key)=$p0";
        else if (pinyin && dirty.Count != 0)
        {
            db.CreateFunction<string, bool>("DIRTY_PINYIN", name => SearchPinyin.Matches(name, term), isDeterministic: true);
            changed += "(instr(e.name_key,$p0)>0 OR (length(CAST(e.name AS BLOB))<>length(e.name) AND DIRTY_PINYIN(e.name)))";
        }
        else changed += "instr(e.name_key,$p0)>0";

        var matches = new List<int>();
        if (dirty.Count != 0)
        {
            // Read each dirty candidate once. The same IDs supply the exact
            // count and the merge, including potentially costly pinyin matches.
            using var delta = Command(db, tx, "SELECT e.id FROM entries e" + changed, key);
            using var deltaRows = delta.ExecuteReader();
            while (deltaRows.Read())
            {
                token.ThrowIfCancellationRequested();
                matches.Add(deltaRows.GetInt32(0));
            }
        }
        int deltaCount = matches.Count;
        // Only matching changes can precede unchanged rows. Drop the base prefix
        // that must be before this page, then create result objects for the page alone.
        int baseOffset = Math.Max(0, offset - deltaCount);
        int mergeSkip = offset - baseOffset;
        int needed = checked(mergeSkip + take);
        List<int> ids;
        int total;
        if (HasPackedNames(db, tx))
        {
            using var search = new CompactNameSearch(db, tx, term, baseOffset, needed, token,
                dirty.Count == 0 ? null : dirty, visibility, RankVisibility(generation, visibility, dirty.Count != 0));
            (ids, total) = search.Read(pinyin, true, extension == null ? null : ExtensionToken(Encoding.ASCII.GetBytes("." + extension)), knownTotal);
        }
        else (ids, total) = FindNames(db, tx, term, baseOffset, token, needed, dirty, visibility, pinyin);
        total = knownTotal ?? checked(total + deltaCount);
        if (take == 0 || offset >= total) return ([], total);

        ids.AddRange(matches);
        var serialized = JsonSerializer.Serialize(ids, FileAssistant.Core.Settings.SpaceDataJsonContext.Default.IReadOnlyListInt32);
        using var query = deltaCount == 0
            ? Command(db, tx, "SELECT " + fields + """
                  FROM json_each($p0) i CROSS JOIN entries e ON e.id=i.value
                  CROSS JOIN live_dirs d ON d.id=e.parent ORDER BY i.key
                 """, serialized)
            : Command(db, tx, "SELECT " + fields + """
                   FROM json_each($p0) i CROSS JOIN entries e ON e.id=i.value CROSS JOIN live_dirs d ON d.id=e.parent
                   ORDER BY e.name COLLATE WINORD,(d.prefix||e.name) COLLATE WINORD,(d.prefix||e.name) COLLATE BINARY
                   LIMIT $p1 OFFSET $p2
                  """, serialized, take, mergeSkip);
        var result = new List<SearchFile>(Math.Min(take, total - offset));
        using var rows = query.ExecuteReader();
        while (rows.Read())
        {
            token.ThrowIfCancellationRequested();
            result.Add(ReadFile(rows));
        }
        return (result, total);

        static SearchFile ReadFile(SqliteDataReader row)
        {
            var attributes = (FileAttributes)row.GetInt32(1);
            long size = row.GetInt64(2), time = row.GetInt64(3);
            return SearchFile.FromAttributes(row.GetString(0), attributes, size < 0 ? null : size,
                time is > 0 and <= 2650467743999999999 ? new DateTimeOffset(DateTime.FromFileTimeUtc(time)) : null);
        }
    }

    private static List<IndexRow> ReadSelected(SqliteConnection db, SqliteTransaction tx, PagePaths paths,
        List<int> ids, CancellationToken token)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT " + Columns + " FROM entries WHERE id=$id";
        var key = cmd.Parameters.Add("$id", SqliteType.Integer);
        cmd.Prepare();
        var rows = new List<IndexRow>(ids.Count);
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            key.Value = id;
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidDataException("名称和文件记录不一致，请重新扫描。");
            var entry = GetEntry(r);
            rows.Add(new(id, Path.Join(paths.Location(entry.Parent).Path, entry.Name), entry));
        }
        return rows;
    }
}
