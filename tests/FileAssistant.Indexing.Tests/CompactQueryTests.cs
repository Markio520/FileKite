using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.FileSystem;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing.Tests;

public sealed class CompactQueryTests : IDisposable
{
    private readonly string temporary = Directory.CreateTempSubdirectory("FileKite-CompactQueries-").FullName;

    [Fact]
    public void CountsAndRanksMatchAcrossPackedPrefixesPostingsVisibilityAndReopen()
    {
        var root = Path.Join(temporary, "数据");
        var catalog = new IndexCatalog(Path.Join(temporary, "索引"));
        var entries = new List<SpaceEntry>();
        var paths = new List<SearchFile>();
        void Add(int parent, string name, FileAttributes attributes)
        {
            int id = entries.Count;
            var stamp = new SpaceStamp(new(17, (ulong)(1024 + id), 0), 0, 0, attributes, 1);
            var full = parent < 0 ? root : Path.Join(paths[parent].FullPath, name);
            bool folder = (attributes & FileAttributes.Directory) != 0;
            paths.Add(new(full, folder, folder ? null : 0, null));
            entries.Add(new(name, parent, stamp, 0, 0, 0));
        }
        Add(-1, root, FileAttributes.Directory);
        foreach (var name in new[] { "A", "a", "隐藏", "node_modules", "alias.txt", "别处", "跨页" })
            Add(0, name, FileAttributes.Directory | (name == "隐藏" ? FileAttributes.Hidden : 0));
        const int groups = 600;
        const int folders = groups + 8;
        for (int i = 0; i < groups; i++)
            Add(7, $"group-{i:D3}", FileAttributes.Directory);
        for (int i = 0; i < 2600; i++)
        {
            string suffix = (i % 13) switch { 0 => "重庆", 1 => "ASCII绿", 2 => "报价", 3 => "A📁ü", _ => "ordinal" };
            Add(8 + i % groups, $"Common-Prefix-{i % 127:D3}-{suffix}-{i / groups:D2}.TxT",
                i % 29 == 0 ? FileAttributes.Hidden : FileAttributes.Normal);
        }
        for (int i = 1; i < folders; i++) Add(i, i % 2 == 0 ? "NODE.txt" : "Node.txt", FileAttributes.Normal);
        Add(1, ".TXT", FileAttributes.Normal);
        Add(3, "hidden-doc.txt", FileAttributes.Normal);
        Add(4, "excluded-doc.txt", FileAttributes.Normal);
        Add(5, "file.longextension", FileAttributes.Normal);
        using var snapshot = new SpaceSnapshot(root, entries, entries.Count - folders, folders,
            null, new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
        var store = catalog.ForRoot(root);
        store.ReplaceLive(snapshot.Metadata, entries.Count, entries, default, null);
        var mode = new SearchRequest { PinyinSearch = true, ShowHidden = false, ExcludedDirectories = ["NoDe_MoDuLeS"] };
        var excludes = new SearchDirectoryFilter(["node_modules", paths[3].FullPath]);
        var visible = paths.Where((file, id) => !excludes.Excludes(file.IsFolder ? file.FullPath : file.Directory)
                && (entries[id].Stamp.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).ToList();
        // Build and another IndexStore instance exercise separate read transactions and visibility caches.
        foreach (var reader in new[] { store, catalog.ForRoot(root) })
        {
            foreach (string term in new[] { "", "n", "no", "node", "mon-pre", "x-00", "ordinal", ".txt", "ext:txt",
                         "ext:longextension", "跨页", "baojia", "chongqing", "lv", "lü", "无此文件abc" })
            {
                var request = mode with { Text = term };
                var match = SearchRules.Compile(request);
                var expected = visible.Where(match.Matches).Order(IndexedFileSearch.Order(request)).Select(f => f.FullPath).ToArray();
                foreach (int offset in new[] { 0, 61, 509, 1017 })
                {
                    var actual = IndexedFileSearch.Query([reader], request with { Offset = offset, PageSize = 67 }, default);
                    Assert.Equal(expected.Length, actual.Total);
                    Assert.Equal(expected.Skip(offset).Take(67), actual.Items.Select(f => f.FullPath));
                }
            }
        }
        Assert.Equal(paths.Count(f => !f.IsFolder && f.Extension == "txt"),
            IndexedFileSearch.Query([store], new() { Text = "ext:txt" }, default).Total);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => IndexedFileSearch.Query([store], mode with { Text = "no" }, cancelled.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhoneticMasksMatchTheLiveIcuPredicateIncludingContextsAndVersionFallback(bool differentVersion)
    {
        string root = Path.Join(temporary, "kites");
        string[] names = ["A重庆B", "重庆银行", "重-庆", "A女V", "女绿率", "x绿1", "123女abc", "行长-v", "（二）重庆.txt",
            "报告_履历", "A📁重庆Z", "xx-银行-xx", "ü女", "É京", "Σ庆", "文件📁.txt", "index.VB", "𠀀-县", "没有扩展名"];
        var dir = new SpaceStamp(new(71, 48, 0), 0, 0, FileAttributes.Directory, 1);
        var entries = new List<SpaceEntry> { new(root, -1, dir, 0, 0, 0) };
        for (int i = 0; i < names.Length; i++)
            entries.Add(new(names[i], 0, dir with { Attributes = FileAttributes.Normal, Identity = new(71, (ulong)i + 49, 0) }, 0, 0, 0));
        using var snapshot = new SpaceSnapshot(root, entries, names.Length, 1, null, new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
        var store = new IndexCatalog(temporary).ForRoot(root);
        store.ReplaceLive(snapshot.Metadata, entries.Count, entries, default, null);
        if (differentVersion)
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString());
            db.Open();
            using var update = db.CreateCommand();
            update.CommandText = "UPDATE name_page_grams SET mask=0 WHERE section=-1";
            Assert.Equal(1, update.ExecuteNonQuery());
        }
        string[] terms = ["n", "v", "ü", "u", "nv", "nü", "lv", "lü", "qn", "an", "bg", "xl", "a1", "1n", "zg", "vz", "uq",
            "cq", "zh", "cqyh", "chongqing", "chongqingb", "yinhan", "zhong", "hangzhang", "lvli", "报告", "文件", "123", "winxyz"];
        foreach (var term in terms)
        {
            var request = new SearchRequest { Scope = SearchScope.Folder, Folder = root, Text = term, PinyinSearch = true };
            var expected = names.Where(n => n.ToUpperInvariant().Contains(term.ToUpperInvariant(), StringComparison.Ordinal)
                || SearchPinyin.Matches(n, term)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            var actual = IndexedFileSearch.Query([store], request, default);
            Assert.Equal(expected, actual.Items.Select(f => f.Name));
            Assert.Equal(expected.Length, actual.Total);
        }
    }

    [Fact]
    public void DeepNamePagesMergeTheDirtyRowsAndKeepTheirExactRank()
    {
        var root = Path.Join(temporary, "deep-page");
        const int files = 6500;
        var stamp = new SpaceStamp(new(17, 1, 0), 0, 0, FileAttributes.Directory, 1);
        var entries = new SpaceEntry[files + 1];
        entries[0] = new(root, -1, stamp, 0, 0, 0);
        for (int i = 1; i <= files; i++)
            entries[i] = new($"node-{i:D5}.txt", 0, stamp with { Identity = new(17, (ulong)i + 1, 0), Attributes = FileAttributes.Normal }, 0, 0, 0);
        using var snapshot = new SpaceSnapshot(root, entries, files, 1, null, new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
        var store = new IndexCatalog(Path.Join(temporary, "deep-cache")).ForRoot(root);
        store.ReplaceLive(snapshot.Metadata, entries.Length, entries, default, null);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = store.DatabasePath, Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO live_dirty SELECT id FROM entries WHERE id>0 AND id%37=0";
            Assert.True(cmd.ExecuteNonQuery() > 0);
        }
        foreach (var term in new[] { "", "node", "ext:txt" })
        foreach (int offset in new[] { 151, 4455, 6440, 6800 })
        {
            var found = IndexedFileSearch.Query([store], new SearchRequest
            {
                Scope = SearchScope.Folder, IncludeSubfolders = true, Folder = root, Text = term, Offset = offset, PageSize = 77
            }, default);
            Assert.Equal(files, found.Total);
            Assert.Equal(entries.Skip(1 + offset).Take(77).Select(file => file.Name), found.Items.Select(file => file.Name));
        }
    }

    [Fact]
    public void IndexedResultsPreserveHiddenAndSystemFlagsAcrossSortingAndRootRows()
    {
        string root = Path.Join(temporary, "attribute-root");
        var stamp = new SpaceStamp(new(17, 1024, 0), 0, 0, FileAttributes.Directory | FileAttributes.Hidden, 1);
        SpaceEntry[] entries =
        [
            new(root, -1, stamp, 0, 0, 0),
            new("attribute-hidden.txt", 0, stamp with { Identity = new(17, 1025, 0), Attributes = FileAttributes.Hidden }, 0, 0, 0),
            new("attribute-system.txt", 0, stamp with { Identity = new(17, 1026, 0), Attributes = FileAttributes.System }, 0, 0, 0),
            new("attribute-visible.txt", 0, stamp with { Identity = new(17, 1027, 0), Attributes = FileAttributes.Normal }, 0, 0, 0)
        ];
        using var snapshot = new SpaceSnapshot(root, entries, 3, 1, null, new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
        var store = new IndexCatalog(Path.Join(temporary, "cache")).ForRoot(root);
        store.ReplaceLive(snapshot.Metadata, entries.Length, entries, default, null);

        foreach (var sort in new[] { SearchSort.Name, SearchSort.Size })
        {
            var request = new SearchRequest { Text = "attribute", ShowHidden = true, Sort = sort };
            var page = IndexedFileSearch.Query([store], request, default);
            Assert.Equal(4, page.Total);
            Assert.All(page.Items, file => Assert.Equal(file.Name != "attribute-visible.txt", file.IsHiddenOrSystem));
        }
    }

    [Fact]
    public void CachedShortTermsMergeReplacedAndNewRowsAfterJournalChangesAndReopen()
    {
        string root = Directory.CreateDirectory(Path.Join(temporary, "source")).FullName;
        string a = Directory.CreateDirectory(Path.Join(root, "A")).FullName;
        string b = Directory.CreateDirectory(Path.Join(root, "B")).FullName;
        string old = Path.Join(a, "node.txt"), other = Path.Join(b, "node.txt");
        string first = Path.Join(b, "Node-0.txt"), last = Path.Join(b, "node-Z.txt");
        File.WriteAllText(old, "");
        File.WriteAllText(other, "");
        File.WriteAllText(first, "");
        File.WriteAllText(last, "");
        var catalog = new IndexCatalog(Path.Join(temporary, "cache"));
        var store = catalog.ForRoot(root);
        using var initial = new SpaceScanner().Scan(root, null, default);
        var info = store.ReplaceLive(initial.Metadata, initial.Entries.Count, initial.Entries, default, null);
        var options = new SearchRequest { ShowHidden = false, PinyinSearch = true };
        Assert.Equal(4, IndexedFileSearch.Query([store], options with { Text = "no" }, default).Total);
        string moved = Path.Join(a, "成本.txt"), added = Path.Join(a, "Node-A.txt");
        File.Move(old, moved);
        File.WriteAllText(added, "");
        File.SetAttributes(other, File.GetAttributes(other) | FileAttributes.Hidden);
        var updated = store.ApplyChanges(info, [], [old, moved, added, other], null, Path.Join(temporary, "cache"), new LocalFiles(), default);
        Assert.NotEqual(info.Generation, updated.Generation);
        foreach (var reader in new[] { store, catalog.ForRoot(root) })
        {
            foreach (string term in new[] { "n", "no", "cb", "成本", "ext:txt" })
            {
                var request = options with { Text = term };
                var matches = SearchRules.Compile(request);
                var expected = new[] { first, added, last, moved }.Select(p => new SearchFile(p, false, 0, null))
                    .Where(matches.Matches).Order(IndexedFileSearch.Order(request)).Select(f => f.FullPath).ToArray();
                foreach (var (offset, size) in new[] { (0, 200), (0, 0), (0, 1), (1, 1), (3, 1) })
                {
                    var result = IndexedFileSearch.Query([reader], request with { Offset = offset, PageSize = size }, default);
                    Assert.Equal(expected.Length, result.Total);
                    Assert.Equal(expected.Skip(offset).Take(size), result.Items.Select(f => f.FullPath));
                }
            }
            Assert.Equal(4, IndexedFileSearch.Query([reader], options with { Text = "no", ShowHidden = true }, default).Total);
        }
    }

    private sealed class LocalFiles : IIndexFileSystem
    {
        public SpaceEntry? Read(string path) => IndexEntryReader.Read(path);
        public IEnumerable<ListedSpaceFile> Names(string directory) => IndexEntryReader.Names(directory);
        public IEnumerable<string> HardLinks(string path) => [];
    }

    public void Dispose() => Directory.Delete(temporary, recursive: true);
}
