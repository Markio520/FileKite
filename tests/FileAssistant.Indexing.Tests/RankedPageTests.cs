using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Indexing;

namespace FileAssistant.Indexing.Tests;

public sealed class RankedPageTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void DeepPagesMatchFullOrderingAcrossStoresWithTiesAndRoots(int sourceCount)
    {
        var temp = Directory.CreateTempSubdirectory("FileKite-ranked-page-");
        try
        {
            var catalog = new IndexCatalog(Path.Combine(temp.FullName, "cache"));
            var stores = new List<IndexStore>();
            var expected = new List<SearchFile>();
            for (int source = 0; source < sourceCount; source++)
            {
                var root = Path.Combine(temp.FullName, $"item-{2046 + source:D5}.txt");
                var rows = new List<SpaceEntry> { Entry(root, -1, 1, FileAttributes.Directory) };
                expected.Add(SearchFile.FromAttributes(root, FileAttributes.Directory, null, null));
                for (int entry = 0; entry < 2350; entry++)
                {
                    string name = $"{(source % 2 == 0 ? "item" : "ITEM")}-{entry:D5}.txt";
                    var attributes = entry % 31 == 0 ? FileAttributes.Hidden : FileAttributes.Normal;
                    rows.Add(Entry(name, 0, (ulong)entry + 2, attributes));
                    expected.Add(SearchFile.FromAttributes(Path.Combine(root, name), attributes, 0, null));
                }
                var store = catalog.ForRoot(root);
                using var snapshot = new SpaceSnapshot(root, rows, rows.Count - 1, 1, null,
                    new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
                store.ReplaceLive(snapshot.Metadata, rows.Count, rows, default, null);
                stores.Add(store);
            }
            foreach (var request in new[] { new SearchRequest(), new() { Text = "item", ShowHidden = false }, new() { Text = "ext:txt" } })
            {
                var match = SearchRules.Compile(request);
                var ordered = expected.Where(entry => (request.ShowHidden || !entry.IsHiddenOrSystem) && match.Matches(entry))
                    .Order(IndexedFileSearch.Order(request)).Select(entry => entry.FullPath).ToArray();
                foreach (int offset in new[] { 4095, 4096, ordered.Length - 9, ordered.Length, ordered.Length + 12 })
                {
                    var page = IndexedFileSearch.Query(stores, request with { Offset = offset, PageSize = 31 }, default);
                    Assert.Equal(ordered.LongLength, page.Total);
                    Assert.Equal(ordered.Skip(offset).Take(31), page.Items.Select(entry => entry.FullPath));
                }
            }
        }
        finally { temp.Delete(recursive: true); }
    }

    private static SpaceEntry Entry(string name, int parent, ulong id, FileAttributes attributes) =>
        new(name, parent, new(new(99, id, 0), 0, 0, attributes, 1), 0, 0, 0);
}
