using System.Text;
using System.Text.RegularExpressions;
using SQLitePCL;
using System.Text.Json;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

/// <summary>Each online volume contributes one ordered cursor. Memory depends on the volume and page counts.</summary>
public static partial class IndexedFileSearch
{
    public static SearchPage Query(IEnumerable<IndexStore> stores, SearchRequest request, CancellationToken token, string? notice = null)
        => Query(stores, request, token, notice, null);

    public static SearchPage Query(IEnumerable<IndexStore> stores, SearchRequest request, CancellationToken token, string? notice,
        IReadOnlyList<string>? unavailablePaths) => Query(stores, request, token, notice, unavailablePaths, null);

    public static SearchPage Query(IEnumerable<IndexStore> stores, SearchRequest request, CancellationToken token, string? notice,
        IReadOnlyList<string>? unavailablePaths, IProgress<SearchProgress>? progress)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(request.Offset);
        ArgumentOutOfRangeException.ThrowIfNegative(request.PageSize);
        var expression = SearchRules.Compile(request);
        bool hasContent = expression.Filters.Concat(expression.Groups.SelectMany(group => group))
            .Any(term => term.Condition.Field is SearchField.Content or SearchField.NameOrContent);
        var scan = hasContent && progress is not null ? new ContentScan(request, progress) : null;
        var sources = stores.DistinctBy(s => s.DatabasePath, StringComparer.OrdinalIgnoreCase).OrderBy(s => s.DatabasePath, StringComparer.Ordinal).ToArray();
        var readers = new List<SearchCursor>();
        try
        {
            var order = new FileOrder(request);
            bool seek = sources.Length > 0 && (long)request.Offset + request.PageSize > 4096 && request.PageSize <= 1024 &&
                request.Sort == SearchSort.Name && !request.Descending && request.Scope != SearchScope.Folder;
            foreach (var store in sources)
            {
                token.ThrowIfCancellationRequested();
                readers.Add(new(store, expression, request, sources.Length == 1 ? request.Offset : 0, token, unavailablePaths, seek, scan));
            }
            if (seek && readers.All(reader => reader.CanSeek))
                return Describe(ReadRankedPage(readers, request, order, token), readers.Sum(CountWithRoot));

            long total = 0;
            var heap = new PriorityQueue<SearchCursor?, SearchFile>(order);
            for (int i = 0; i < readers.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var c = readers[i];
                if (c.CanSeek)
                {
                    // A mixed set can contain a legacy reader without rank access.
                    var ordinary = new SearchCursor(sources[i], expression, request, 0, token, unavailablePaths);
                    c.Dispose();
                    readers[i] = c = ordinary;
                }
                total += c.Total;
                if (c.RootItem is { } root)
                {
                    heap.Enqueue(null, root);
                    total++;
                }

                if (c.Next())
                    heap.Enqueue(c, c.Current);
            }

            var page = new List<SearchFile>(Math.Min(request.PageSize, 512));
            int skip = sources.Length == 1 && readers[0].RootItem is null ? 0 : request.Offset;
            while (page.Count < request.PageSize && heap.TryDequeue(out var c, out var item))
            {
                token.ThrowIfCancellationRequested();
                if (skip > 0)
                    skip--;
                else
                {
                    if (request.IncludeDirectoryUsage && item.IsFolder)
                    {
                        var owner = c ?? readers.First(r => r.RootItem == item);
                        item = item with { DirectoryUsage = owner.Usage(item.FullPath) };
                    }
                    page.Add(item);
                }
                if (c is not null && c.Next())
                    heap.Enqueue(c, c.Current);
            }

            return Describe(page, total);
        }
        catch (SqliteException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        finally
        {
            foreach (var c in readers)
                c.Dispose();
        }

        SearchPage Describe(IReadOnlyList<SearchFile> page, long total)
        {
            var label = request.Scope == SearchScope.Folder ? "目录 · 自建共享索引" : $"自建索引 · {sources.Length} 个位置";
            bool partial = readers.Any(reader => reader.IsBuildingNames);
            if (partial) label += " · " + IndexStore.PartialNameNotice;
            return new(page, total, label + (string.IsNullOrEmpty(notice) ? "" : " · " + notice), readers.Sum(r => r.AccessErrors))
            {
                IndexGeneration = string.Join("/", readers.Select(r => r.Generation)), IsPartialIndex = partial,
                IndexedItems = readers.Sum(r => r.IndexedItems)
            };
        }
    }

    public static IComparer<SearchFile> Order(SearchRequest request) => new FileOrder(request);
    private sealed class FileOrder(SearchRequest request) : IComparer<SearchFile>
    {
        public int Compare(SearchFile? x, SearchFile? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var names = StringComparer.OrdinalIgnoreCase;
            int value = request.Sort switch
            {
                SearchSort.Path => x.CompareDirectoryTo(y),
                SearchSort.Size => Nullable.Compare(x.Size, y.Size),
                SearchSort.Modified => Nullable.Compare(x.Modified, y.Modified),
                _ => x.CompareNameTo(y)};
            if (value != 0)
                return request.Descending ? -Math.Sign(value) : value;
            value = names.Compare(x.FullPath, y.FullPath);
            return value != 0 ? value : StringComparer.Ordinal.Compare(x.FullPath, y.FullPath);
        }
    }

    private sealed class SearchCursor : IDisposable
    {
        private readonly SqliteConnection db;
        private readonly SqliteTransaction tx;
        private readonly IndexStore.SqliteInterruptScope stop;
        private SqliteCommand? query;
        private SqliteCommand? usageQuery;
        private readonly bool namesOnly;
        private SqliteDataReader? reader;
        private IEnumerator<SearchFile>? fastRows;
        private Func<int, int, IReadOnlyList<SearchFile>>? findRanks;
        public bool CanSeek => findRanks != null;
        public IReadOnlyList<SearchFile> ReadRanks(long offset, int count) => offset >= Total ? [] : findRanks!(checked((int)offset), count);
        public SearchFile? RootItem { get; }
        public long Total { get; }
        public string Generation { get; }
        public int AccessErrors { get; }
        public bool IsBuildingNames { get; }
        public long IndexedItems { get; }
        public SearchFile Current { get; private set; } = null!;

        public SearchCursor(IndexStore store, CompiledSearch match, SearchRequest request, int offset, CancellationToken token,
            IReadOnlyList<string>? unavailablePaths, bool seek = false, ContentScan? scan = null)
        {
            db = IndexStore.Open(store.DatabasePath, false);
            stop = IndexStore.InterruptOnCancel(db, token);
            try
            {
                // Use the OS page cache for local read-only index pages, without retaining a
                // private copy per cursor. SQLite still checks the WAL in the same transaction.
                if (Environment.Is64BitProcess && !store.DatabasePath.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    using var mapping = db.CreateCommand();
                    mapping.CommandText = "PRAGMA mmap_size=1073741824";
                    mapping.ExecuteNonQuery();
                }
                tx = db.BeginTransaction(deferred: true);
                var header = IndexStore.ReadSearchHeader(db, tx) ?? throw new InvalidDataException("索引未完成。");
                Generation = header.Generation;
                IsBuildingNames = header.IsBuildingNames;
                IndexedItems = (long)header.Files + header.Folders;
                AccessErrors = header.AccessErrors;
                namesOnly = header.Method == IndexStore.NameIndexMethod;
                bool liveDirectories = IndexStore.PrepareDirectoryLookup(db, tx, header.Root);
                bool omitMissing = IndexStore.PrepareMissingRows(db, tx, header.Root, unavailablePaths);
                var visibility = store.Visibility(db, tx, request, Generation, token);
                if (visibility != null) db.CreateFunction<int, bool>("SEARCH_VISIBLE", visibility.Allows, isDeterministic: true);
                bool rootVisible = visibility?.Allows(0) != false;
                if (request.Scope != SearchScope.Folder && rootVisible)
                    using (var root = db.CreateCommand())
                    {
                        root.Transaction = tx;
                        root.CommandText = "SELECT modified,attrs FROM entries WHERE id=0";
                        using var row = root.ExecuteReader();
                        row.Read();
                        var stamp = row.GetInt64(0);
                        var attributes = (FileAttributes)row.GetInt32(1);
                        var file = SearchFile.FromAttributes(header.Root, attributes, null,
                            stamp is > 0 and <= 2650467743999999999 ? new DateTimeOffset(DateTime.FromFileTimeUtc(stamp)) : null);
                        if (match.Matches(file))
                        {
                            RootItem = file;
                            offset = 0;
                        }
                    }

                int? folder = null;
                if (request.Scope == SearchScope.Folder)
                {
                    using var location = db.CreateCommand();
                    location.Transaction = tx;
                    location.CommandText = "SELECT id FROM live_dirs WHERE path=$path COLLATE WINORD AND (own_flags&2)=0 ORDER BY path=$path COLLATE BINARY DESC LIMIT 1";
                    location.Parameters.AddWithValue("$path", request.Folder);
                    if (location.ExecuteScalar() is not long id)
                        throw new DirectoryNotFoundException(request.Folder);
                    if (id != 0 || !request.IncludeSubfolders)
                        folder = checked((int)id);
                }

                int take = (int)Math.Min(int.MaxValue, (long)request.Offset - offset + request.PageSize);
                string? term = match.Filters.Count == 0 && match.Groups.Count == 1 ? match.Groups[0] switch
                {
                    [] => "",
                    [{ Condition: { Field: SearchField.Name, Operation: "contains", Negated: false, Value: string text } }] => text,
                    _ => null
                } : null;
                string? extension = null;
                if (term == null && !namesOnly && match.Groups.Count == 1)
                {
                    var conditions = match.Groups[0].Concat(match.Filters).ToArray();
                    if (conditions is [{ Condition: { Field: SearchField.Extension, Negated: false, Value: string[] { Length: 1 } extensions } }]
                        && extensions[0].Length <= 8 && IndexStore.HasPackedNames(db, tx))
                        extension = extensions[0].ToUpperInvariant();
                }
                long visibleTotal = (long)header.Files + header.Folders - (visibility?.Count ?? 0) - (rootVisible ? 1 : 0);
                if (seek && liveDirectories && !omitMissing && !namesOnly && (term != null || extension != null) &&
                    visibleTotal <= int.MaxValue && IndexStore.HasPackedNames(db, tx))
                {
                    bool pinyin = term != null && request.PinyinSearch && SearchPinyin.IsQuery(term);
                    Total = term == "" ? visibleTotal : store.LiveNames(db, tx, term ?? "", 0, 0, token, visibility, pinyin,
                        Generation, null, extension).Total;
                    findRanks = (start, count) => store.LiveNames(db, tx, term ?? "", start, count, token, visibility, pinyin,
                        Generation, checked((int)Total), extension).Rows;
                    return;
                }
                if (liveDirectories && !omitMissing && !folder.HasValue && request.Sort == SearchSort.Name && !request.Descending && (term != null || extension != null) &&
                    take <= 4096 && (!namesOnly || (long)take + offset <= 4096 || IndexStore.HasBootstrapPages(db, tx)))
                {
                    var pinyin = term != null && request.PinyinSearch && SearchPinyin.IsQuery(term);
                    if (!namesOnly)
                    {
                        var fast = store.LiveNames(db, tx, term ?? "", offset, take, token, visibility, pinyin, Generation,
                            term == "" ? checked((int)visibleTotal) : null, extension);
                        Total = fast.Total;
                        fastRows = fast.Rows.GetEnumerator();
                        return;
                    }
                    Total = visibleTotal;
                    var ids = term!.Length == 0 ? store.LookupFor(Generation)?.FirstPage(offset, take, Total, visibility) : null;
                    if (ids is null)
                    {
                        ids = IndexStore.SelectBootstrapNames(db, tx, term, offset, take, visibility, pinyin, token, out int count, checked((int)visibleTotal));
                        Total = count;
                    }
                    if (ids.Count == 0) return;
                    query = db.CreateCommand();
                    query.Transaction = tx;
                    query.CommandText = "SELECT d.prefix||e.name,e.attrs," + SqlFilter.Size + "," + SqlFilter.Time +
                        " FROM json_each($ids) i JOIN entries e ON e.id=i.value JOIN live_dirs d ON d.id=e.parent ORDER BY i.key";
                    query.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids, FileAssistant.Core.Settings.SpaceDataJsonContext.Default.IReadOnlyListInt32));
                    reader = query.ExecuteReader();
                    return;
                }

                query = db.CreateCommand();
                query.Transaction = tx;
                var filter = new SqlFilter(db, query, namesOnly, request, token);
                var where = filter.Build(match);
                if (omitMissing) where = "e.id NOT IN missing_rows AND " + where;
                if (folder is { } folderId)
                {
                    query.Parameters.AddWithValue("$folder", folderId);
                    var parents = request.IncludeSubfolders ? """
                        e.parent IN (WITH RECURSIVE dirs(id) AS
                            (SELECT $folder UNION ALL SELECT ch.id FROM entries ch JOIN dirs ON ch.parent=dirs.id WHERE ch.kind=1 AND (ch.flags&2)=0)
                            SELECT id FROM dirs)
                        """ : "e.parent=$folder";
                    where = parents + " AND " + where;
                }

                const string joined = " FROM entries e JOIN live_dirs d ON d.id=e.parent";
                bool unfiltered = where == "1";
                if (visibility != null) where = filter.ReadsContent ? "SEARCH_VISIBLE(e.id) AND " + where : where + " AND SEARCH_VISIBLE(e.id)";
                if (filter.ReadsContent)
                {
                    if (filter.UseParallelContentPrefilter)
                    {
                        PopulateParallelContentHits(db, tx, query, header.Root, request, joined, where, token, scan);
                    }
                    else
                    {
                        // Share the set between count and page reads. Never reread a file to produce the same result page.
                        query.CommandText = "CREATE TEMP TABLE content_hits(id INTEGER PRIMARY KEY); INSERT INTO content_hits SELECT e.id" + joined + " WHERE e.id>0 AND " + where;
                        query.ExecuteNonQuery();
                    }
                    where = "e.id IN (SELECT id FROM content_hits)";
                }
                if (filter.ReadsContent)
                {
                    query.CommandText = "SELECT count(*) FROM content_hits";
                    Total = (long)query.ExecuteScalar()!;
                }
                else if (unfiltered)
                    Total = (long)header.Files + header.Folders - (visibility?.Count ?? 0) - (rootVisible ? 1 : 0);
                else
                {
                    query.CommandText = "SELECT count(*)" + (filter.NeedsPath ? joined : " FROM entries e") + " WHERE e.id>0 AND " + where;
                    Total = (long)query.ExecuteScalar()!;
                }

                if (Total <= offset)
                    return;
                var order = request.Sort switch
                {
                    SearchSort.Path => "d.path COLLATE WINORD",
                    SearchSort.Size => SqlFilter.Size,
                    SearchSort.Modified => SqlFilter.Time,
                    _ => "e.name COLLATE WINORD"
                };
                query.CommandText = "SELECT d.prefix||e.name,e.attrs," + SqlFilter.Size + "," + SqlFilter.Time + joined + " WHERE e.id>0 AND " + where + " ORDER BY " + order + (request.Descending ? " DESC" : "") + ",(d.prefix||e.name) COLLATE WINORD,(d.prefix||e.name) COLLATE BINARY LIMIT $limit OFFSET $skip";
                query.Parameters.AddWithValue("$limit", (long)request.Offset - offset + request.PageSize);
                query.Parameters.AddWithValue("$skip", offset);
                reader = query.ExecuteReader();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public SearchDirectoryUsage Usage(string path)
        {
            if (SpaceVolume.ReadLocalRoot(path) is { } disk) return new(disk.UsedBytes, Volume: true);
            if (namesOnly) return new(null);
            if (usageQuery is null)
            {
                usageQuery = db.CreateCommand();
                usageQuery.Transaction = tx;
                usageQuery.CommandText = "SELECT e.allocated,e.flags FROM live_dirs d JOIN entries e ON e.id=d.id WHERE d.path=$path COLLATE WINORD ORDER BY d.path=$path COLLATE BINARY DESC LIMIT 1";
                usageQuery.Parameters.Add("$path", SqliteType.Text);
                usageQuery.Prepare();
            }
            usageQuery.Parameters[0].Value = path;
            using var row = usageQuery.ExecuteReader();
            if (!row.Read()) return new(null);
            long bytes = row.GetInt64(0);
            bool partial = ((SpaceEntryFlags)row.GetInt32(1) & SpaceEntryFlags.Partial) != 0;
            return new(bytes < 0 || partial && bytes == 0 ? null : bytes, partial);
        }

        public bool Next()
        {
            if (fastRows is not null)
            {
                if (!fastRows.MoveNext())
                    return false;
                Current = fastRows.Current;
                return true;
            }

            if (reader is null || !reader.Read())
                return false;
            var attr = (FileAttributes)reader.GetInt32(1);
            Current = SearchFile.FromAttributes(reader.GetString(0), attr, reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : new DateTimeOffset(DateTime.FromFileTimeUtc(reader.GetInt64(3))));
            return true;
        }

        public void Dispose()
        {
            usageQuery?.Dispose();
            fastRows?.Dispose();
            reader?.Dispose();
            query?.Dispose();
            tx?.Dispose();
            stop.Dispose();
            db.Dispose();
        }

        private static void PopulateParallelContentHits(SqliteConnection db, SqliteTransaction tx, SqliteCommand candidateCmd,
            string storeRoot, SearchRequest request, string joined, string prefilterWhere, CancellationToken token, ContentScan? scan)
        {
            using var insert = db.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = "CREATE TEMP TABLE content_hits(id INTEGER PRIMARY KEY)";
            insert.ExecuteNonQuery();
            insert.CommandText = "INSERT INTO content_hits(id) VALUES($id)";
            var idParameter = insert.Parameters.Add("$id", SqliteType.Integer);
            insert.Prepare();

            candidateCmd.CommandText = "SELECT e.id,d.prefix||e.name,e.attrs," + SqlFilter.Size + "," + SqlFilter.Time +
                joined + " WHERE e.id>0 AND " + prefilterWhere;

            bool filterGlobalNoise = request.Scope == SearchScope.Everything && !request.MatchPath;
            var withoutContentEvaluator = filterGlobalNoise
                ? SearchRules.Compile(request, contentMatcher: static (_, _) => false)
                : null;
            const int batchSize = 128;
            var candidates = new List<(int Id, SearchFile File)>(batchSize);
            var hits = new bool[batchSize];
            var evaluator = SearchRules.Compile(request, contentMatcher: LocalSearchFiles.ContentMatcher(request, token));
            var parallel = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 4),
                CancellationToken = token
            };

            void RecordHit(int id, SearchFile file)
            {
                idParameter.Value = id;
                insert.ExecuteNonQuery();
                scan?.Match(file);
            }

            void EvaluateBatch()
            {
                if (candidates.Count == 0) return;
                Parallel.For(0, candidates.Count, parallel, i => hits[i] = evaluator.Matches(candidates[i].File));
                for (int i = 0; i < candidates.Count; i++)
                    if (hits[i]) RecordHit(candidates[i].Id, candidates[i].File);
                scan?.Report(storeRoot, candidates.Count);
                candidates.Clear();
            }

            using (var rows = candidateCmd.ExecuteReader())
            {
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    int id = rows.GetInt32(0);
                    string fullPath = rows.GetString(1);
                    var attr = (FileAttributes)rows.GetInt32(2);
                    long? size = rows.IsDBNull(3) ? null : rows.GetInt64(3);
                    DateTimeOffset? modified = rows.IsDBNull(4) ? null : new DateTimeOffset(DateTime.FromFileTimeUtc(rows.GetInt64(4)));
                    var file = SearchFile.FromAttributes(fullPath, attr, size, modified);
                    if (withoutContentEvaluator is not null && !file.IsFolder && LocalSearchFiles.IsGlobalContentNoisePath(storeRoot, fullPath))
                    {
                        if (withoutContentEvaluator.Matches(file))
                            RecordHit(id, file);
                        continue;
                    }
                    candidates.Add((id, file));
                    if (candidates.Count == (scan is { NeedsEarlyBatch: true } ? 24 : batchSize)) EvaluateBatch();
                }
            }
            EvaluateBatch();
        }
    }

    private sealed class ContentScan(SearchRequest request, IProgress<SearchProgress> progress)
    {
        private readonly int previewLimit = request.Offset == 0 ? Math.Min(request.PageSize, 50) : 0;
        private readonly List<SearchFile> preview = [];
        private int examined, found, reportedPreview;
        private long lastReport;
        public bool NeedsEarlyBatch => examined < 96 && found == 0;

        public void Match(SearchFile file)
        {
            found++;
            if (preview.Count < previewLimit) preview.Add(file);
        }

        public void Report(string root, int count)
        {
            examined += count;
            long now = Environment.TickCount64;
            if (now - lastReport < 300 && (reportedPreview != 0 || preview.Count == 0)) return;
            lastReport = now;
            IReadOnlyList<SearchFile>? items = preview.Count != reportedPreview ? preview.Order(Order(request)).ToArray() : null;
            reportedPreview = preview.Count;
            progress.Report(new(examined, root) { ContentMatchesFound = found, ContentPreview = items });
        }
    }

    private sealed class SqlFilter(SqliteConnection db, SqliteCommand cmd, bool namesOnly, SearchRequest request, CancellationToken token)
    {
        public const string Size = "(CASE WHEN e.kind<>1 AND e.logical>=0 THEN e.logical END)";
        public const string Time = "(CASE WHEN e.modified BETWEEN 1 AND 2650467743999999999 THEN e.modified END)";
        public bool NeedsPath { get; private set; }
        public bool ReadsContent { get; private set; }
        public bool HasNegatedContent { get; private set; }
        public bool UseParallelContentPrefilter => ReadsContent && !HasNegatedContent;
        private string? cachedContentEligibleSql;

        private string Bind(object value)
        {
            var p = "$v" + cmd.Parameters.Count;
            cmd.Parameters.AddWithValue(p, value);
            return p;
        }

        public string Build(CompiledSearch match)
        {
            HasNegatedContent = match.Filters.Concat(match.Groups.SelectMany(g => g))
                .Any(t => t.Condition.Field is SearchField.Content or SearchField.NameOrContent && t.Condition.Negated);
            var clauses = match.Filters.Select(t => Term(t.Condition)).ToList();
            if (match.Groups.Any(g => g.Count > 0))
                clauses.Add("(" + string.Join(" OR ", match.Groups.Select(g => "(" + string.Join(" AND ", g.Select(t => Term(t.Condition))) + ")")) + ")");
            return clauses.Count == 0 ? "1" : string.Join(" AND ", clauses);
        }

        private string ContentEligibleSql()
        {
            if (cachedContentEligibleSql is not null) return cachedContentEligibleSql;
            var exts = LocalSearchFiles.GetSupportedContentExtensionsUpper();
            var extPredicate = namesOnly
                ? string.Join(" OR ", exts.GroupBy(x => x.Length).Select(g =>
                    $"substr(e.name_key,-{g.Key + 1}) IN ({string.Join(",", g.Select(x => Bind("." + x)))})"))
                : $"WINEXT(e.name_key) IN ({string.Join(",", exts.Select(Bind))})";
            string limitClause = request.ContentLimitMB is > 0
                ? $" AND e.logical<>0 AND e.logical<={Bind((long)request.ContentLimitMB.Value * 1024 * 1024)}"
                : " AND e.logical<>0";
            cachedContentEligibleSql = $"(e.kind<>1 AND (e.attrs&1024)=0{limitClause} AND ({extPredicate}))";
            return cachedContentEligibleSql;
        }

        private string NameMatchSql(string term)
        {
            var result = "instr(e.name_key," + Bind(term.ToUpperInvariant()) + ")>0";
            if (request.PinyinSearch && SearchPinyin.IsQuery(term))
            {
                var name = "pinyin" + functions++;
                db.CreateFunction<string, bool>(name, value => SearchPinyin.Matches(value, term), isDeterministic: true);
                result = "(" + result + " OR (length(CAST(e.name AS BLOB))<>length(e.name) AND " + name + "(e.name)))";
            }
            return result;
        }

        private enum PathComparison { Contains, StartsWith, EndsWith }

        private string PathTest(string column, string text, PathComparison comparison)
        {
            var name = "pathmatch" + functions++;
            SqliteException.ThrowExceptionForRC(raw.sqlite3_create_function(db.Handle, name, 1,
                raw.SQLITE_DETERMINISTIC, null, (context, _, args) =>
                {
                    var bytes = raw.sqlite3_value_blob(args[0]);
                    Span<char> buffer = bytes.Length <= 512 ? stackalloc char[bytes.Length] : new char[bytes.Length];
                    ReadOnlySpan<char> value = buffer[..Encoding.UTF8.GetChars(bytes, buffer)];
                    var match = comparison switch
                    {
                        PathComparison.StartsWith => value.StartsWith(text, StringComparison.OrdinalIgnoreCase),
                        PathComparison.EndsWith => value.EndsWith(text, StringComparison.OrdinalIgnoreCase),
                        _ => value.Contains(text, StringComparison.OrdinalIgnoreCase)
                    };
                    raw.sqlite3_result_int(context, match ? 1 : 0);
                }), db.Handle);
            return name + "(" + column + ")";
        }

        private int functions;
        private string Term(SearchCondition c)
        {
            string result;
            switch (c.Field)
            {
                case SearchField.Content:
                    NeedsPath = ReadsContent = true;
                    if (!HasNegatedContent)
                    {
                        result = ContentEligibleSql();
                    }
                    else
                    {
                        var content = "contentmatch" + functions++;
                        db.CreateFunction<string, bool>(content, path => LocalSearchFiles.ContainsText(path, (string)c.Value, request.ContentLimitMB, token));
                        result = "(" + ContentEligibleSql() + " AND " + content + "(d.prefix||e.name))";
                    }
                    break;
                case SearchField.NameOrContent:
                    NeedsPath = ReadsContent = true;
                    var nameExpr = NameMatchSql((string)c.Value);
                    if (!HasNegatedContent)
                    {
                        result = "(" + nameExpr + " OR " + ContentEligibleSql() + ")";
                    }
                    else
                    {
                        var content = "contentmatch" + functions++;
                        db.CreateFunction<string, bool>(content, path => LocalSearchFiles.ContainsText(path, (string)c.Value, request.ContentLimitMB, token));
                        result = "(" + nameExpr + " OR (" + ContentEligibleSql() + " AND " + content + "(d.prefix||e.name)))";
                    }
                    break;
                case SearchField.Folder:
                    result = (bool)c.Value ? "e.kind=1" : "e.kind<>1";
                    break;
                case SearchField.Extension:
                    var extensions = ((string[])c.Value).Select(x => x.ToUpperInvariant());
                    // The parser accepts only ASCII alphanumerics in an extension.
                    // A literal dot and fixed-length suffix give the same answer before the full expression index exists.
                    var predicate = namesOnly
                        ? string.Join(" OR ", extensions.GroupBy(x => x.Length).Select(g =>
                            $"substr(e.name_key,-{g.Key + 1}) IN ({string.Join(",", g.Select(x => Bind("." + x)))})"))
                        : $"WINEXT(e.name_key) IN ({string.Join(",", extensions.Select(Bind))})";
                    result = $"(e.kind<>1 AND ({predicate}))";
                    return c.Negated ? "NOT "+result : result;
                case SearchField.Size:
                    result = Size + c.Operation + Bind(c.Value);
                    break;
                case SearchField.Modified:
                    var from = FileTime((DateTimeOffset)c.Value);
                    result = c.Operation == "range" ? Time + ">=" + Bind(from) + " AND " + Time + "<" + Bind(FileTime((DateTimeOffset)c.Upper!)) : Time + c.Operation + Bind(from);
                    break;
                default:
                    var path = c.Field == SearchField.Path;
                    NeedsPath |= path;
                    var column = path ? "(d.prefix||e.name)" : "e.name";
                    if (c.Value is Regex regex)
                    {
                        var name = "wild" + functions++;
                        db.CreateFunction<string, bool>(name, regex.IsMatch, isDeterministic: true);
                        result = name + "(" + column + ")";
                    }
                    else if (path)
                    {
                        var text = (string)c.Value;
                        var split = text.LastIndexOf('\\') + 1;
                        if (split == 0)
                            result = PathTest(column, text, PathComparison.Contains);
                        else
                        {
                            // A Windows leaf name cannot contain '\'. A literal path
                            // either lies in the parent prefix or straddles its last
                            // separator. Evaluate the parent tests once per directory.
                            var contained = PathTest("prefix", text, PathComparison.Contains);
                            result = $"e.parent IN (SELECT id FROM live_dirs WHERE {contained})";
                            if (split < text.Length)
                            {
                                var suffix = PathTest("prefix", text[..split], PathComparison.EndsWith);
                                var leaf = PathTest("e.name", text[split..], PathComparison.StartsWith);
                                result = $"({result} OR (e.parent IN (SELECT id FROM live_dirs WHERE {suffix}) AND {leaf}))";
                            }
                        }
                    }
                    else
                    {
                        var term = (string)c.Value;
                        result = "instr(e.name_key," + Bind(term.ToUpperInvariant()) + ")>0";
                        if (request.PinyinSearch && SearchPinyin.IsQuery(term))
                        {
                            var name = "pinyin" + functions++;
                            db.CreateFunction<string, bool>(name, value => SearchPinyin.Matches(value, term), isDeterministic: true);
                            result = "(" + result + " OR (length(CAST(e.name AS BLOB))<>length(e.name) AND " + name + "(e.name)))";
                        }
                    }
                    break;
            }

            // The managed predicate returns false for missing dates and sizes, before negation.
            return (c.Negated ? "NOT " : "") + "coalesce((" + result + "),0)";
        }

        private static long FileTime(DateTimeOffset date) => date.UtcTicks - DateTime.FromFileTimeUtc(0).Ticks;
    }
}
