using System.Collections;
using System.Collections.Concurrent;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

public sealed partial class IndexStore
{
    /// <summary>The screen and any pending recycle operations see one coherent generation, including during a cross-directory move.</summary>
    public SpaceSnapshot OpenSpace(string requestedRoot, CancellationToken token, long indexCacheBytes = 0)
    {
        var db = Open(path, false);
        SqliteTransaction? tx = null;
        try
        {
            tx = db.BeginTransaction(deferred: true);
            using var stop = InterruptOnCancel(db, token);
            var info = ReadInfo(db, tx) ?? throw new InvalidDataException("索引尚未建立。");
            if (info.Method == NameIndexMethod) throw new InvalidOperationException("正在核对空间占用。");
            PrepareDirectoryLookup(db, tx, info.Root);
            var view = new SpaceDatabaseView(db, tx, info, requestedRoot, token, indexCacheBytes);
            _ = view[0];
            return view.Metadata.WithEntries(view);
        }
        catch
        {
            tx?.Dispose();
            db.Dispose();
            throw;
        }
    }

    private sealed class SpaceDatabaseView : IIndexedSpaceView
    {
        private readonly SqliteConnection db;
        private readonly SqliteTransaction tx;
        private readonly string root;
        private readonly bool whole;
        private readonly int dbRoot;
        private readonly int firstId;
        private readonly int rootRank;
        // A snapshot uses dense public ordinals. Nearly contiguous scopes need
        // only their missing IDs; a sparse subtree stores its actual members.
        private readonly int[]? mappedIds;
        private readonly bool mapsGaps;
        private readonly object sync = new();
        private readonly ConcurrentDictionary<int, (SpaceEntry Entry, string Path)> cache = new();
        private readonly Queue<int> recent = [];
        private SqliteCommand? rowCmd;
        private SqliteCommand? hasFoldersCmd;
        private SqliteCommand? childrenCmd;
        private SqliteCommand? findCmd;
        private volatile bool disposed;
        public SpaceScanMetadata Metadata { get; }
        public string Generation { get; }
        public int Count { get; }

        public SpaceDatabaseView(SqliteConnection db, SqliteTransaction tx, IndexInfo info, string requested, CancellationToken token, long indexCacheBytes)
        {
            this.db = db;
            this.tx = tx;
            Generation = info.Generation;
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(requested));
            using (var cmd = Cmd("SELECT id FROM live_dirs WHERE path=$p0 COLLATE WINORD ORDER BY path=$p0 COLLATE BINARY DESC LIMIT 1", root))
                dbRoot = cmd.ExecuteScalar() is long id ? checked((int)id) : throw new DirectoryNotFoundException(root);
            whole = dbRoot == 0;
            int folders = info.Folders, files = info.Files;
            if (!whole)
            {
                Run(db, tx, """
                    CREATE TEMP TABLE members(id INTEGER PRIMARY KEY);
                    WITH RECURSIVE subtree(id) AS (SELECT $p0 UNION ALL SELECT e.id FROM entries e JOIN subtree s ON e.parent=s.id)
                    INSERT INTO members SELECT id FROM subtree;
                    """, dbRoot);
                using var cmd = Cmd("SELECT count(*),sum(kind=1) FROM entries e WHERE e.id IN members");
                using var r = cmd.ExecuteReader();
                r.Read();
                folders = r.GetInt32(1);
                files = r.GetInt32(0) - folders;
            }

            Count = checked(files + folders);
            string table = whole ? "entries" : "members";
            firstId = dbRoot;
            if (!whole)
            {
                using var minimum = Cmd("SELECT min(id) FROM members");
                firstId = checked((int)(long)minimum.ExecuteScalar()!);
            }
            using var maximum = Cmd("SELECT max(id) FROM " + table);
            int last = checked((int)(long)maximum.ExecuteScalar()!);
            long holes = (long)last - firstId + 1 - Count;
            if (holes < 0) throw new InvalidDataException("目录记录数和索引代次不符。");
            if (holes > 0 && holes < Count / 2)
            {
                mapsGaps = true;
                mappedIds = ReadGaps(table, firstId, last, (int)holes, token);
            }
            else if (holes != 0)
            {
                mappedIds = new int[Count];
                using var cmd = Cmd("SELECT id FROM " + table + " ORDER BY id");
                using var r = cmd.ExecuteReader();
                int i = 0;
                while (r.Read())
                {
                    token.ThrowIfCancellationRequested();
                    mappedIds[i++] = r.GetInt32(0);
                }

                if (i != Count)
                    throw new InvalidDataException("目录记录数和索引代次不符。");
            }

            // A directory moved beneath a newer parent can have a lower database ID.
            // Keep the requested root at public ordinal zero in that case as well.
            rootRank = dbRoot == firstId ? 0 : SortedOrdinal(dbRoot);
            var issues = whole ? info.Issues : info.Issues.Where(x => Within(x.Path, root)).ToArray();
            var counts = whole ? info.IssueCounts : issues.GroupBy(x => x.Kind).ToDictionary(g => g.Key, g => g.Count());
            var volume = info.Volume;
            if (volume is not null && SpaceVolume.ReadLocalRoot(volume.Root) is { } liveVolume)
                volume = liveVolume with { IndexCacheBytes = indexCacheBytes, NtfsAttributeBytes = volume.NtfsAttributeBytes <= liveVolume.UsedBytes ? volume.NtfsAttributeBytes : 0 };
            var notice = info.Notice;
            Metadata = new(root, files, folders, volume, counts, issues, TimeSpan.Zero, false, "自建共享索引 · " + info.Method, notice);
        }

        private SqliteCommand Cmd(string sql, params object? [] args) => Command(db, tx, sql, args);
        private int[] ReadGaps(string table, int first, int last, int holes, CancellationToken token)
        {
            var gaps = new int[holes];
            const int block = 8192;
            string range = " FROM " + table + " WHERE id BETWEEN $p0 AND $p1";
            using var count = Cmd("SELECT count(*)" + range, first, last);
            using var ids = Cmd("SELECT id" + range + " ORDER BY id", first, last);
            int written = 0;
            for (long lo = first; lo <= last && written < holes; lo += block)
            {
                token.ThrowIfCancellationRequested();
                long hi = Math.Min(last, lo + block - 1);
                count.Parameters[0].Value = lo;
                count.Parameters[1].Value = hi;
                if ((long)count.ExecuteScalar()! == hi - lo + 1) continue;
                ids.Parameters[0].Value = lo;
                ids.Parameters[1].Value = hi;
                using var rows = ids.ExecuteReader();
                long next = lo;
                while (rows.Read())
                {
                    int present = rows.GetInt32(0);
                    while (next < present) gaps[written++] = (int)next++;
                    next++;
                }
                while (next <= hi) gaps[written++] = (int)next++;
            }
            if (written != holes) throw new InvalidDataException("目录编号与索引代次不符。");
            return gaps;
        }

        private int SortedOrdinal(int id)
        {
            if (id < firstId) return -1;
            int ordinal = id - firstId;
            if (mappedIds is not null)
            {
                int position = Array.BinarySearch(mappedIds, id);
                if (!mapsGaps) return position >= 0 ? position : -1;
                if (position >= 0) return -1;
                ordinal -= ~position;
            }
            return (uint)ordinal < (uint)Count ? ordinal : -1;
        }
        private int External(int id)
        {
            if (id == dbRoot) return 0;
            int ordinal = SortedOrdinal(id);
            return ordinal >= 0 && ordinal < rootRank ? ordinal + 1 : ordinal;
        }
        private int Internal(int id)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(id);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(id, Count);
            if (id == 0) return dbRoot;
            if (id <= rootRank) id--;
            if (mappedIds is null) return firstId + id;
            if (!mapsGaps) return mappedIds[id];
            // Gap i starts at logical position gap[i] - first - i; adjacent
            // gaps share that position and must all be skipped.
            int lo = 0, hi = mappedIds.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (mappedIds[mid] - firstId - mid <= id) lo = mid + 1;
                else hi = mid;
            }
            return firstId + id + lo;
        }

        private T Read<T>(Func<T> action, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            lock (sync)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                using var stop = InterruptOnCancel(db, token);
                try
                {
                    return action();
                }
                catch (SqliteException) when (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(token);
                }
            }
        }

        private (SpaceEntry Entry, string Path) Row(int id)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (cache.TryGetValue(id, out var found)) return found;
            return Read(() =>
            {
                if (cache.TryGetValue(id, out var saved)) return saved;
                if (rowCmd is null)
                {
                    rowCmd = Cmd("SELECT " + Columns + ",(SELECT prefix FROM live_dirs WHERE live_dirs.id=entries.parent) FROM entries WHERE id=$p0", 0);
                    rowCmd.Prepare();
                }
                rowCmd.Parameters[0].Value = Internal(id);
                using var r = rowCmd.ExecuteReader();
                if (!r.Read()) throw new InvalidDataException("文件记录不存在。");
                var entry = GetEntry(r);
                var value = (entry with { Parent = id == 0 ? -1 : External(entry.Parent) }, id == 0 ? root : r.GetString(14) + entry.Name);
                if (id != 0)
                {
                    if (recent.Count >= 511) cache.TryRemove(recent.Dequeue(), out _);
                    recent.Enqueue(id);
                }
                cache.TryAdd(id, value);
                return value;
            });
        }
        public SpaceEntry this[int id] => Row(id).Entry;
        public string PathOf(int id) => Row(id).Path;
        public bool HasFolders(int id) => Read(() =>
        {
            if (hasFoldersCmd is null)
            {
                hasFoldersCmd = Cmd("SELECT 1 FROM entries WHERE parent=$p0 AND kind=1 LIMIT 1", 0);
                hasFoldersCmd.Prepare();
            }
            hasFoldersCmd.Parameters[0].Value = Internal(id);
            return hasFoldersCmd.ExecuteScalar() != null;
        });
        public int[] Children(int id) => Read(() =>
        {
            if (childrenCmd is null)
            {
                childrenCmd = Cmd("SELECT id FROM entries WHERE parent=$p0 ORDER BY id", 0);
                childrenCmd.Prepare();
            }
            childrenCmd.Parameters[0].Value = Internal(id);
            using var r = childrenCmd.ExecuteReader();
            var found = new List<int>();
            while (r.Read())
                found.Add(External(r.GetInt32(0)));
            return found.ToArray();
        });
        public int[]? Descendants(int id) => Read<int[]?>(() =>
        {
            int rootId = Internal(id);
            using var c = Cmd("""
                WITH RECURSIVE dirs(id) AS (
                    SELECT $p0
                    UNION ALL
                    SELECT e.id FROM entries e JOIN dirs d ON e.parent=d.id WHERE e.kind=1
                )
                SELECT e.id,e.parent,e.kind FROM dirs d JOIN entries e ON e.parent=d.id ORDER BY e.parent,e.id
                """, rootId);
            using var r = c.ExecuteReader();
            var byParent = new Dictionary<int, List<(int Id, bool IsDir)>>();
            int totalCount = 0;
            while (r.Read())
            {
                int childDbId = r.GetInt32(0);
                int parentDbId = r.GetInt32(1);
                bool isDir = r.GetInt32(2) == 1;
                if (!byParent.TryGetValue(parentDbId, out var list))
                    byParent[parentDbId] = list = [];
                list.Add((childDbId, isDir));
                totalCount++;
            }
            if (totalCount == 0) return [];
            var result = new List<int>(totalCount);
            var stack = new Stack<(int Id, bool IsDir)>();
            if (byParent.TryGetValue(rootId, out var rootChildren))
                for (int i = rootChildren.Count - 1; i >= 0; i--)
                    stack.Push(rootChildren[i]);
            while (stack.TryPop(out var current))
            {
                result.Add(External(current.Id));
                if (current.IsDir && byParent.TryGetValue(current.Id, out var grandChildren))
                    for (int i = grandChildren.Count - 1; i >= 0; i--)
                        stack.Push(grandChildren[i]);
            }
            return result.ToArray();
        });
        public SpaceFolderPage Folders(int parent, int offset, int limit, CancellationToken token, bool logical = false) => Read(() =>
        {
            int id = Internal(parent);
            using var count = Cmd("SELECT count(*) FROM entries WHERE parent=$p0 AND kind=1", id);
            var total = Convert.ToInt32(count.ExecuteScalar());
            var rows = new List<SpaceFolderItem>(Math.Min(limit, Math.Max(0, total - offset)));
            var order = logical ? "max(logical,0)" : "counted";
            using var cmd = Cmd($"""
                SELECT {Columns},EXISTS(SELECT 1 FROM entries child WHERE child.parent=e.id AND child.kind=1)
                FROM entries e WHERE e.parent=$p0 AND e.kind=1
                ORDER BY {order} DESC,e.name COLLATE WINORD,e.id LIMIT $p1 OFFSET $p2
                """, id, limit, offset);
            using (var reader = cmd.ExecuteReader())
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add(new(External(reader.GetInt32(0)), GetEntry(reader) with { Parent = parent }, reader.GetBoolean(14)));
                }
            return new SpaceFolderPage(rows.ToArray(), total, this[parent].TotalBytes(logical));
        }, token);
        public int? Find(string path) => Read<int?>(() =>
        {
            if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
                return 0;
            if (!Within(path, root))
                return null;
            if (findCmd is null)
            {
                findCmd = Cmd("""
                    SELECT e.id FROM live_dirs d JOIN entries e ON e.parent=d.id WHERE d.path=$p0 COLLATE WINORD
                        AND e.name=$p1 COLLATE WINORD ORDER BY d.path=$p0 COLLATE BINARY DESC,e.name=$p1 COLLATE BINARY DESC LIMIT 1
                    """, "", "");
                findCmd.Prepare();
            }
            findCmd.Parameters[0].Value = (object?)Path.GetDirectoryName(path) ?? DBNull.Value;
            findCmd.Parameters[1].Value = Path.GetFileName(path);
            if (findCmd.ExecuteScalar() is not long v)
                return null;
            int id = External((int)v);
            return id >= 0 ? id : null;
        });
        public SpaceMapData Map(int id, CancellationToken token, bool logical = false) => Read(() =>
        {
            var summary = ReadMap(db, tx, Internal(id), logical);
            return new SpaceMapData(id, summary.Largest.Select(x => (External(x.Id), x.Bytes)).ToArray(), summary.Count, summary.Bytes);
        }, token);
        public IReadOnlyList<SpaceTypeTotal> Types(CancellationToken token, bool logical = false) => Read(() =>
        {
            var bytes = logical ? "max(logical,0)" : "counted";
            var size = logical ? "logical" : "allocated";
            using var c = Cmd(whole && !logical ? "SELECT kind,count,bytes,unknown FROM types ORDER BY bytes DESC,kind"
                : $"SELECT kind,count(*),sum({bytes}) AS total,sum({size}<0) FROM entries WHERE {(whole ? "" : "id IN members AND ")}kind<>1 GROUP BY kind ORDER BY total DESC,kind");
            using var r = c.ExecuteReader();
            var totals = new List<SpaceTypeTotal>();
            while (r.Read())
                totals.Add(new((SpaceKind)r.GetInt32(0), r.GetInt32(1), r.GetInt64(2), r.GetInt32(3)));
            return totals;
        }, token);
        public SpaceQueryResult List(int folder, SpaceView view, SpaceFilter filter, SpaceSort sort, bool descending, CancellationToken token, bool logical = false) => Read(() =>
        {
            bool directory = view == SpaceView.Directory;
            var size = logical ? "logical" : "allocated";
            using var c = db.CreateCommand();
            c.Transaction = tx;
            var where = new List<string>();
            void Add(string condition, object value)
            {
                var name = "$v" + c.Parameters.Count;
                c.Parameters.AddWithValue(name, value);
                where.Add(condition + name);
            }

            if (directory)
                Add("parent=", Internal(folder));
            else
            {
                where.Add("kind<>1");
                if (!whole)
                    where.Add("id IN members");
                if (filter.Kind != SpaceKind.All)
                    Add("kind=", (int)filter.Kind);
                if (filter.Minimum is { } min)
                    Add(size + ">=", min);
                if (filter.Maximum is { } max)
                {
                    where.Add(size + ">=0");
                    Add(size + "<=", max);
                }

                if (filter.ModifiedFrom.HasValue || filter.ModifiedBefore.HasValue)
                    where.Add("modified BETWEEN 1 AND 2650467743999999999");
                if (filter.ModifiedFrom is { } from)
                    Add("modified>=", from.UtcTicks - DateTime.FromFileTimeUtc(0).Ticks);
                if (filter.ModifiedBefore is { } to)
                    Add("modified<", to.UtcTicks - DateTime.FromFileTimeUtc(0).Ticks);
            }

            var key = sort switch
            {
                SpaceSort.Modified => "(CASE WHEN modified=0 THEN -1 ELSE modified END)",
                SpaceSort.Logical => "logical",
                SpaceSort.Allocated => "allocated",
                _ => "name COLLATE WINORD"
            };
            var order = (sort == SpaceSort.Name ? "" : "(" + key + "<0),") + key + (descending ? " DESC" : "") + ",name COLLATE WINORD,id";
            c.CommandText = $"SELECT id,{size},counted,flags,volume,file_low,file_high,links,kind FROM entries WHERE " + string.Join(" AND ", where) + " ORDER BY " + order;
            using var r = c.ExecuteReader();
            bool allFiles = !directory && filter is { Kind: SpaceKind.All, Minimum: null, Maximum: null, ModifiedFrom: null, ModifiedBefore: null };
            int[]? allIds = allFiles ? new int[Metadata.Files] : null;
            List<int>? selected = allFiles ? null : [];
            int index = 0;
            var shared = new HashSet<SpaceIdentity>();
            int unknown = 0;
            long bytes = 0;
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                int id = External(r.GetInt32(0));
                if (allIds is null) selected!.Add(id);
                else allIds[index++] = id;
                var allocation = r.GetInt64(1);
                var flags = (SpaceEntryFlags)r.GetInt32(3);
                if (allocation < 0 || (flags & SpaceEntryFlags.Partial) != 0 && (!logical || r.GetInt32(8) == (int)SpaceKind.Folder))
                    unknown++;
                if (logical) bytes += Math.Max(0, allocation);
                else if (directory)
                    bytes += r.GetInt64(2);
                else if (allocation >= 0 && ((flags & SpaceEntryFlags.Shared) == 0 && (r.GetInt64(7) != 0 || r.GetInt64(5) == 0 && r.GetInt64(6) == 0) || shared.Add(new((ulong)r.GetInt64(4), (ulong)r.GetInt64(5), (ulong)r.GetInt64(6)))))
                    bytes += allocation;
            }

            if (allIds is not null && index != allIds.Length)
                throw new InvalidDataException("文件总数与索引代次不符。");
            return new SpaceQueryResult(allIds ?? selected!.ToArray(), bytes, unknown);
        }, token);
        public IEnumerator<SpaceEntry> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public void Dispose()
        {
            lock (sync)
            {
                if (disposed)
                    return;
                disposed = true;
                rowCmd?.Dispose();
                hasFoldersCmd?.Dispose();
                childrenCmd?.Dispose();
                findCmd?.Dispose();
                cache.Clear();
                recent.Clear();
                tx.Dispose();
                db.Dispose();
            }
        }
    }
}
