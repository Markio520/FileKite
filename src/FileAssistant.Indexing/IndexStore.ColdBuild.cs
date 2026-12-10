using System.Buffers;
using System.Text;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

public sealed partial class IndexStore
{
    // Partial generations contain exact per-file records, visible paths and compact UTF-8
    // name pages. Directory sizes and the live cursor become authoritative together at the end.
    public ColdBuild? BeginColdBuild(CancellationToken token, Action published)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db = Open(path, true);
        try
        {
            CheckVersion(db);
            using var setup = db.CreateCommand();
            setup.CommandText = BulkWriteSettings;
            setup.ExecuteNonQuery();
            var tx = db.BeginTransaction();
            if (CheckVersion(db, tx) != 0 && ReadInfo(db, tx) is { IsBuildingNames: false })
            {
                tx.Dispose();
                db.Dispose();
                return null;
            }
            Run(db, tx, BootstrapTables + "CREATE TABLE bootstrap_ranges(parent INTEGER,first INTEGER,last INTEGER,PRIMARY KEY(parent,first)) WITHOUT ROWID;");
            return new(this, db, tx, published, token);
        }
        catch { db.Dispose(); throw; }
    }

    // Defer random-order full filename B-trees (live_name_order) and size-sorted directory_items
    // until FinishSnapshot so bulk streaming inserts append sequentially with minimal WAL write amplification.
    private const string BootstrapSchema = BootstrapTables + "CREATE INDEX bootstrap_parent ON entries(parent);";

    private const string BootstrapTables = ResetSnapshot + DirectorySchema + """
        CREATE TABLE bootstrap_pages(first INTEGER PRIMARY KEY,keys BLOB NOT NULL);
        CREATE INDEX IF NOT EXISTS live_directory_children ON entries(parent) WHERE kind=1;
        CREATE INDEX IF NOT EXISTS bootstrap_dir_names ON entries(name COLLATE WINORD) WHERE kind=1;
        CREATE INDEX dir_paths ON live_dirs(path COLLATE WINORD);
        CREATE INDEX visibility_hidden ON entries(id) WHERE (attrs&6)<>0;
        CREATE INDEX visibility_denied ON live_dirs(id) WHERE (own_flags&32)<>0;
        """;

    internal static bool HasBootstrapPages(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = Command(db, tx, "SELECT 1 FROM sqlite_schema WHERE name='bootstrap_pages'");
        return cmd.ExecuteScalar() != null;
    }

    private static void AddBootstrapKey(ArrayBufferWriter<byte> page, string name)
    {
        Span<char> folded = name.Length <= 256 ? stackalloc char[name.Length] : default;
        int length = name.AsSpan().ToUpperInvariant(folded);
        ReadOnlySpan<char> upper = length < 0 ? name.ToUpperInvariant() : folded[..length];
        int n = Encoding.UTF8.GetBytes(upper, page.GetSpan(Encoding.UTF8.GetMaxByteCount(upper.Length) + 1));
        page.Advance(n);
        page.GetSpan(1)[0] = 0;
        page.Advance(1);
    }

    public sealed class ColdBuild : IDisposable
    {
        private readonly IndexStore store;
        private readonly SqliteConnection db;
        private SqliteTransaction tx;
        private readonly Action published;
        private readonly CancellationToken token;
        private readonly SqliteInterruptScope stop;
        private readonly List<SpaceEntry> rows = [];
        private readonly System.Collections.BitArray directoryIds = new(4096);
        private readonly List<(int Id, string Path, SpaceEntryFlags Flags)> directories = [];
        private readonly ArrayBufferWriter<byte> keys = new(32768);
        private readonly SpaceTypeTotal[] types = Enum.GetValues<SpaceKind>().Select(k => new SpaceTypeTotal(k, 0, 0, 0)).ToArray();
        private int count, folders;
        private bool wideIds;
        private long bytes, nextPublish;
        private SqliteCommand? directoryUpdate;

        internal ColdBuild(IndexStore store, SqliteConnection db, SqliteTransaction tx, Action published, CancellationToken token)
        {
            this.store = store;
            this.db = db;
            this.tx = tx;
            this.published = published;
            this.token = token;
            stop = InterruptOnCancel(db, token);
            nextPublish = Environment.TickCount64 + 350;
        }

        public void Observe(SpaceEntry row, string parentPath)
        {
            int id = count + rows.Count;
            rows.Add(row);
            if (row.IsDirectory)
                directories.Add((id, id == 0 ? store.root : Path.Join(parentPath, row.Name), row.Flags));
            if (id != 0) AddBootstrapKey(keys, row.Name);
            int batchTarget = count == 0 ? 512 : count < 12_288 ? 4096 : 65_536;
            int minTimedRows = count == 0 ? 256 : count < 12_288 ? 2 : 1024;
            if (rows.Count >= batchTarget || keys.WrittenCount >= 2 * 1024 * 1024 ||
                rows.Count >= minTimedRows && Environment.TickCount64 >= nextPublish)
                Flush();
        }

        private void Flush()
        {
            if (rows.Count == 0) return;
            token.ThrowIfCancellationRequested();
            if (count + rows.Count > directoryIds.Length) directoryIds.Length = Math.Max(count + rows.Count, directoryIds.Length * 2);
            var summary = InsertEntries(db, rows, rows.Count, directories.Count, token, null, count, directoryIds);
            wideIds |= summary.WideIds;
            for (int i = 0; i < types.Length; i++)
            {
                var original = types[i];
                var added = summary.Types[i];
                types[i] = new(original.Kind, original.Count + added.Count, original.Bytes + added.Bytes, original.Unknown + added.Unknown);
            }
            using var dir = Command(db, tx, "INSERT INTO live_dirs(id,path,own_flags) VALUES($p0,$p1,$p2)", 0, "", 0);
            dir.Prepare();
            foreach (var (id, path, flags) in directories)
            {
                dir.Parameters[0].Value = id;
                dir.Parameters[1].Value = path;
                dir.Parameters[2].Value = (int)flags;
                dir.ExecuteNonQuery();
            }
            WriteParentRanges();
            if (keys.WrittenCount > 0)
                Run(db, tx, "INSERT INTO bootstrap_pages VALUES($p0,$p1)", Math.Max(1, count), keys.WrittenSpan.ToArray());
            count += rows.Count;
            folders += directories.Count;
            string generation = Guid.NewGuid().ToString("N");
            Run(db, tx, """
                INSERT OR REPLACE INTO scan VALUES(1,$p0,$p1,$p2,$p3,$p4,0,$p5,$p6,'null','{}','[]')
                """, store.root, generation, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), count - folders, folders, NameIndexMethod, PartialNameNotice);
            tx.Commit();
            tx.Dispose();
            rows.Clear();
            directories.Clear();
            keys.ResetWrittenCount();
            published();
            token.ThrowIfCancellationRequested();
            tx = db.BeginTransaction();
            if (ReadInfo(db, tx)?.Generation != generation) throw new IndexGenerationChangedException();
            nextPublish = Environment.TickCount64 + (count < 12_288 ? 750 : 4000);
        }

        private void WriteParentRanges()
        {
            // The directory walk emits siblings together. Record their row-ID ranges for
            // visibility queries without building and then discarding a per-file parent index.
            using var insert = Command(db, tx, "INSERT INTO bootstrap_ranges VALUES($p0,$p1,$p2)", 0, 0, 0);
            insert.Prepare();
            for (int start = count == 0 ? 1 : 0; start < rows.Count;)
            {
                int parent = rows[start].Parent;
                int end = start + 1;
                while (end < rows.Count && rows[end].Parent == parent) end++;
                insert.Parameters[0].Value = parent;
                insert.Parameters[1].Value = count + start;
                insert.Parameters[2].Value = count + end - 1;
                insert.ExecuteNonQuery();
                start = end;
            }
        }

        public void SetDirectoryTotals(int id, long logical, long counted, SpaceEntryFlags flags)
        {
            if (directoryUpdate == null)
            {
                Flush();
                directoryUpdate = Command(db, tx, """
                    UPDATE entries SET logical=$p0,allocated=allocated+$p1-counted,counted=$p1,flags=$p2 WHERE id=$p3 AND kind=1
                    """, 0L, 0L, 0, 0);
                directoryUpdate.Prepare();
            }
            token.ThrowIfCancellationRequested();
            if (id == 0) bytes = counted;
            directoryUpdate.Parameters[0].Value = logical;
            directoryUpdate.Parameters[1].Value = counted;
            directoryUpdate.Parameters[2].Value = (int)flags;
            directoryUpdate.Parameters[3].Value = id;
            if (directoryUpdate.ExecuteNonQuery() != 1) throw new InvalidDataException("索引目录记录不完整。");
        }

        public IndexInfo Finish(SpaceScanMetadata scan, JournalCursor? cursor, string excludedDirectory)
        {
            token.ThrowIfCancellationRequested();
            if (directoryUpdate == null || scan.Files != count - folders || scan.Folders != folders || scan.Cancelled)
                throw new InvalidDataException("扫描记录数不一致。");
            directoryUpdate.Dispose();
            directoryUpdate = null;
            // Paths and their index are already populated. Finalization only needs the settled directory flags.
            Run(db, tx, "DROP TABLE bootstrap_pages; DROP TABLE bootstrap_ranges; DROP INDEX IF EXISTS bootstrap_dir_names;");
            using var command = db.CreateCommand();
            command.Transaction = tx;
            return store.FinishSnapshot(db, tx, command, scan, bytes, types, wideIds, token, true, cursor, excludedDirectory, reuseDirectories: true);
        }

        public void Dispose()
        {
            directoryUpdate?.Dispose();
            stop.Dispose();
            tx.Dispose();
            db.Dispose();
        }
    }
}
