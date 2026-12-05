using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Indexing;

namespace FileAssistant.Indexing.Tests;

public sealed class BrowseRangeTests
{
    [Fact]
    public void SubtreePagesRespectTheGenerationCategoryAndPendingRecycleExclusions()
    {
        var temp = Directory.CreateTempSubdirectory("FileKite-browse-range-");
        try
        {
            var root = Path.Combine(temp.FullName, "root");
            var selected = Path.Combine(root, "selected");
            var store = new IndexCatalog(Path.Combine(temp.FullName, "cache")).ForRoot(root);
            SpaceEntry[] entries =
            [
                Folder(root, -1, 1), Folder("selected", 0, 2), Folder("nested", 1, 3), Folder("SELECTED", 0, 8),
                File("outside.zip", 0, 4, 1000), File("largest.mp4", 2, 5, 100), File("second.txt", 1, 6, 50),
                File("case-neighbor.mp4", 3, 9, 500)
            ];
            IndexInfo Publish(SpaceEntry[] rows)
            {
                using var scan = new SpaceSnapshot(root, rows, rows.Length - 4, 4, null,
                    new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
                return store.ReplaceLive(scan.Metadata, rows.Length, rows, default, null);
            }
            var before = Publish(entries);
            var first = store.BrowsePage(before, selected, true, 0, 1, [], default);
            var second = store.BrowsePage(before, selected, true, 1, 1, [], default);
            Assert.Equal(2, first.Total);
            Assert.Equal("largest.mp4", Assert.Single(first.Rows).Entry.Name);
            Assert.Equal("second.txt", Assert.Single(second.Rows).Entry.Name);

            var filtered = store.BrowsePage(before, selected, true, 0, 5, [], default, "documents");
            Assert.Equal("second.txt", Assert.Single(filtered.Rows).Entry.Name);
            var largest = Path.Combine(selected, "nested", "largest.mp4");
            var withoutPending = store.BrowsePage(before, selected, true, 0, 5, [largest], default);
            Assert.Equal("second.txt", Assert.Single(withoutPending.Rows).Entry.Name);
            Assert.Equal("largest.mp4", Assert.Single(store.BrowsePage(before, selected, true, 0, 1, [], default).Rows).Entry.Name);

            var after = Publish([.. entries, File("updated.pdf", 2, 7, 110)]);
            Assert.Throws<IndexGenerationChangedException>(() => store.BrowsePage(before, selected, true, 0, 1, [], default));
            Assert.Equal("updated.pdf", Assert.Single(store.BrowsePage(after, selected, true, 0, 1, [], default).Rows).Entry.Name);
        }
        finally { temp.Delete(recursive: true); }
    }

    private static SpaceEntry Folder(string name, int parent, ulong id) =>
        new(name, parent, new(new(95, id, 0), 0, 0, FileAttributes.Directory, 1), 0, 0, 0);

    private static SpaceEntry File(string name, int parent, ulong id, long bytes) =>
        new(name, parent, new(new(95, id, 0), 0, 0, FileAttributes.Normal, 1), bytes, bytes, bytes);
}
