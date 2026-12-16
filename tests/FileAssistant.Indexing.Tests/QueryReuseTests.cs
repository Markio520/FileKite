using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Indexing.Tests;

public sealed class QueryReuseTests
{
    [Fact]
    public void RepeatedNamesRespectSnapshotVisibilityPageSizeAndPendingRemoval()
    {
        var temp = Directory.CreateTempSubdirectory("FileKite-QueryReuse-");
        try
        {
            var root = Path.Join(temp.FullName, "data");
            var store = new IndexCatalog(temp.FullName).ForRoot(root);
            void Replace(string suffix)
            {
                SpaceEntry[] entries = [
                    new(root, -1, new(new(42, 100, 0), 0, 0, FileAttributes.Directory, 1), 0, 0, 0),
                    new("item-" + suffix, 0, new(new(42, 101, 0), 1, 1, FileAttributes.Normal, 1), 1, 1, 0),
                    new("item-secret.txt", 0, new(new(42, 102, 0), 2, 2, FileAttributes.Hidden, 1), 2, 2, 0)
                ];
                using var snapshot = new SpaceSnapshot(root, entries, 2, 1, null,
                    new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
                store.ReplaceLive(snapshot.Metadata, entries.Length, entries, default, null);
            }

            Replace("a.txt");
            var request = new SearchRequest { Text = "item" };
            var first = IndexedFileSearch.Query([store], request, default);
            Assert.Equal(2, first.Total);
            Assert.Single(IndexedFileSearch.Query([store], request with { PageSize = 1 }, default).Items);
            Assert.Equal(first.Items, IndexedFileSearch.Query([store], request, default).Items);
            var pending = IndexedFileSearch.Query([store], request, default, null, [first.Items[0].FullPath]);
            Assert.Equal("item-secret.txt", Assert.Single(pending.Items).Name);
            Assert.Single(IndexedFileSearch.Query([store], request with { ShowHidden = false }, default).Items);
            Assert.Equal(2, IndexedFileSearch.Query([store], request, default).Total);
            Replace("b.txt");
            var changed = IndexedFileSearch.Query([store], request, default);
            Assert.NotEqual(first.IndexGeneration, changed.IndexGeneration);
            Assert.Equal("item-b.txt", changed.Items[0].Name);
            Assert.Equal("item-secret.txt", IndexedFileSearch.Query([store], request with { Offset = 1 }, default).Items.Single().Name);
        }
        finally { temp.Delete(true); }
    }
}
