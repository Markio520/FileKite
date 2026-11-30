using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.SpaceAnalysis;

using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Indexing.Windows;

namespace FileAssistant.Indexing.Tests;

public sealed class DuplicateCandidateTests
{
    private sealed class TestJournal(bool available) : IVolumeJournal
    {
        public JournalHead? Head(string root) => available ? new(1, 0, 10) : null;
        public JournalBatch Read(string root, JournalCursor cursor, long through, CancellationToken token) =>
            new(new(cursor.JournalId, through), []);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnmonitoredScopeReusesOnlyAContinuousJournal(bool journalAvailable)
    {
        var fixture = Directory.CreateTempSubdirectory("FileKite-UntrackedVolume-");
        try
        {
            string root = Directory.CreateDirectory(Path.Join(fixture.FullName, "volume")).FullName;
            string indexes = Path.Join(fixture.FullName, "indexes");
            File.WriteAllText(Path.Join(root, "first"), "copy");
            File.WriteAllText(Path.Join(root, "second"), "copy");
            await using var engine = new SharedIndexEngine(indexes, "unused", () => [root], journal: new TestJournal(journalAvailable),
                settings: () => new() { IndexedVolumes = [] });
            var store = new IndexCatalog(indexes).ForRoot(root);
            Assert.Equal(2, (await engine.FindDuplicateCandidatesAsync(root, DuplicateMode.Exact, null, default)).Count);
            var first = store.GetLiveState()!.Info.Generation;
            if (!journalAvailable) File.WriteAllText(Path.Join(root, "third"), "copy");
            Assert.Equal(journalAvailable ? 2 : 3,
                (await engine.FindDuplicateCandidatesAsync(root, DuplicateMode.Exact, null, default)).Count);
            if (journalAvailable) Assert.Equal(first, store.GetLiveState()!.Info.Generation);
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public async Task ExplicitDirectoryDoesNotBootstrapAnUninitializedParent()
    {
        var fixture=Directory.CreateTempSubdirectory("FileKite-ScopedCopies-");
        try
        {
            string parent=Directory.CreateDirectory(Path.Join(fixture.FullName,"parent")).FullName;
            string dir=Directory.CreateDirectory(Path.Join(parent,"only-this")).FullName;
            File.WriteAllText(Path.Join(dir,"one"),"same");
            File.WriteAllText(Path.Join(dir,"two"),"same");
            File.WriteAllText(Path.Join(parent,"outside"),"same");
            string db=Path.Join(fixture.FullName,"index");
            await using var engine=new SharedIndexEngine(db,"no-test-helper",()=>[parent]);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>engine.RefreshPathsAsync(parent,[],null,new(true)));
            var files=await engine.FindDuplicateCandidatesAsync(dir,DuplicateMode.Exact,null,default);
            Assert.Equal(2,files.Count);
            var catalog=new IndexCatalog(db);
            Assert.Null(catalog.ForRoot(parent).GetLiveState());
            Assert.NotNull(catalog.ForRoot(dir).GetLiveState());
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public void VolumeQueryFiltersBeforeSizeGroupingAndKeepsSmallReferenceSearch()
    {
        var fixture = Directory.CreateTempSubdirectory("FileKite-VolumeGroups-");
        try
        {
            string root = Path.GetPathRoot(fixture.FullName)!;
            var entries = new List<SpaceEntry>();
            void Add(string name, int parent, bool dir, long size = 0)
            {
                var stamp = new SpaceStamp(new(7, (ulong)entries.Count + 1, 0), 0, 0, dir ? FileAttributes.Directory : FileAttributes.Normal, 1);
                entries.Add(new(name, parent, stamp, size, size, size));
            }
            Add(root, -1, true); Add("$Recycle.Bin", 0, true); Add("account", 1, true); Add("ordinary", 0, true);
            Add("a", 0, false, 102400); Add("b", 3, false, 102400);
            Add("little", 3, false, 7); Add("another", 0, false, 7);
            Add("lonely", 0, false, 200000); Add("discarded", 2, false, 200000);
            Add("$Recycle.Bin", 3, true); Add("user-file", 10, false, 102400);
            Add("Program Files", 0, true); Add("vendor", 12, true); Add("installation", 13, false, 200000);
            var store = new IndexCatalog(fixture.FullName).ForRoot(root);
            using var snapshot = new SpaceSnapshot(root, entries, 8, 7, null, new Dictionary<SpaceIssueKind,int>(), [], TimeSpan.Zero, false);
            store.ReplaceLive(snapshot.Metadata, entries.Count, entries, default, null);
            Assert.Equal(5, store.DuplicateCandidates(root, DuplicateMode.Exact, null, default, CleanupReview.SmallLimit).Count);
            Assert.Equal(7, store.DuplicateCandidates(root, DuplicateMode.Exact, null, default).Count);
            Assert.Equal(2, store.DuplicateCandidates(root, DuplicateMode.Exact, 7, default, CleanupReview.SmallLimit).Count);
            Assert.Empty(store.DuplicateCandidates(Path.Join(root, "$Recycle.Bin", "account"), DuplicateMode.Exact, null, default));

            string protectedPath = Path.Join(root, "Program Files");
            var userDuplicates = store.DuplicateCandidates(root, DuplicateMode.Exact, null, default, CleanupReview.SmallLimit, [protectedPath]);
            Assert.Equal(new[] { "a", "b" }, userDuplicates.Select(file => Path.GetFileName(file.Path)).Order().ToArray());
            Assert.Empty(store.DuplicateCandidates(Path.Join(protectedPath, "vendor"), DuplicateMode.Exact, 200000, default, 0, [protectedPath]));
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public void SystemAndInstalledBundleSubtreesDoNotCreateSizeMatches()
    {
        var fixture = Directory.CreateTempSubdirectory("FileKite-BundleGroups-");
        try
        {
            string root = Path.GetPathRoot(fixture.FullName)!;
            var entries = new List<SpaceEntry>();
            int Add(int parent, string name, FileAttributes attrs, long bytes = 0)
            {
                int id = entries.Count;
                var stamp = new SpaceStamp(new(3, (ulong)id + 1, 0), 0, 0, attrs, 1);
                entries.Add(new(name, parent, stamp, bytes, bytes, bytes));
                return id;
            }
            Add(-1, root, FileAttributes.Directory | FileAttributes.System);
            int photos = Add(0, "photos", FileAttributes.Directory);
            Add(photos, "one.PNG", FileAttributes.Normal, 100);
            Add(photos, "two.png", FileAttributes.Normal, 100);
            Add(photos, "alone.png", FileAttributes.Normal, 200);
            int install = Add(0, "registered-install", FileAttributes.Directory);
            Add(install, "installer-resource.png", FileAttributes.Normal, 200);
            int system = Add(0, "disk-internals", FileAttributes.Directory | FileAttributes.System);
            Add(system, "app-resource.png", FileAttributes.Normal, 100);
            int bundle = Add(0, "paper-kite-portable", FileAttributes.Directory);
            Add(bundle, "FileAssistant.App.exe", FileAttributes.Normal, 35);
            Add(bundle, "FileAssistant.App.dll", FileAttributes.Normal, 36);
            Add(bundle, "FileAssistant.App.deps.json", FileAttributes.Normal, 37);
            int assets = Add(bundle, "assets", FileAttributes.Directory);
            Add(assets, "packed-resource.png", FileAttributes.Normal, 100);
            int archive = Add(0, "backups", FileAttributes.Directory);
            Add(archive, "update.msi", FileAttributes.Normal, 300);
            Add(archive, "update-copy.msi", FileAttributes.Normal, 300);
            Add(archive, "FileAssistant.App.exe", FileAttributes.Normal, 35);
            Add(archive, "FileAssistant.App-copy.exe", FileAttributes.Normal, 35);

            var store = new IndexCatalog(fixture.FullName).ForRoot(root);
            using var snapshot = new SpaceSnapshot(root, entries, entries.Count(f => !f.IsDirectory),
                entries.Count(f => f.IsDirectory), null, new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
            store.ReplaceLive(snapshot.Metadata, entries.Count, entries, default, null);

            var exclusions = new[] { Path.Join(root, "registered-install") };
            var exact = store.DuplicateCandidates(root, DuplicateMode.Exact, null, default, 0,
                exclusions, DuplicatePathPolicy.FileKiteBundleNames);
            Assert.Equal(new[] { "FileAssistant.App-copy.exe", "FileAssistant.App.exe", "one.PNG", "two.png", "update-copy.msi", "update.msi" },
                exact.Select(f => Path.GetFileName(f.Path)).OrderBy(name => name, StringComparer.Ordinal).ToArray());
            var images = store.DuplicateCandidates(root, DuplicateMode.SimilarImages, null, default, 0,
                exclusions, DuplicatePathPolicy.FileKiteBundleNames);
            Assert.Equal(new[] { "alone.png", "one.PNG", "two.png" },
                images.Select(f => Path.GetFileName(f.Path)).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public async Task ExplicitScanInsideAFileKiteBundleDoesNotBuildAnIndex()
    {
        var fixture = Directory.CreateTempSubdirectory("FileKite-ScopedBundle-");
        try
        {
            var bundle = Directory.CreateDirectory(Path.Join(fixture.FullName, "portable")).FullName;
            foreach (var name in new[] { "FileAssistant.App.exe", "FileAssistant.App.dll", "FileAssistant.App.deps.json" })
                File.WriteAllText(Path.Join(bundle, name), "fixture");
            var resources = Directory.CreateDirectory(Path.Join(bundle, "assets")).FullName;
            File.WriteAllText(Path.Join(resources, "first"), "copy");
            File.WriteAllText(Path.Join(resources, "second"), "copy");
            var db = Path.Join(fixture.FullName, "index");
            await using var engine = new SharedIndexEngine(db, "no-test-helper", () => [resources]);
            Assert.Empty(await engine.FindDuplicateCandidatesAsync(resources, DuplicateMode.Exact, null, default));
            Assert.Null(new IndexCatalog(db).ForRoot(resources).GetLiveState());
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public void LogicalSizeBucketsAreScopedToDirectoryAndFullVolumeWithNoPersistentSideIndex()
    {
        var fixture = Directory.CreateTempSubdirectory("FileKite-Buckets-");
        try
        {
            var root = Path.Join(fixture.FullName, "volume");
            var store = new IndexCatalog(Path.Join(fixture.FullName, "db")).ForRoot(root);
            var entries = new List<SpaceEntry>();
            void Add(int parent, string name, bool directory, long size)
            {
                var stamp = new SpaceStamp(new(17, (ulong)(entries.Count + 1), 0), 0, 0, directory ? FileAttributes.Directory : FileAttributes.Normal, 1);
                entries.Add(new(name, parent, stamp, size, 4096, 4096));
            }
            Add(-1, root, true, 0); Add(0, "sub", true, 0); Add(0, "neighbor", true, 0);
            Add(1, "one.PNG", false, 7); Add(1, "two", false, 7); Add(1, "single", false, 11); Add(2, "outside", false, 11);
            Add(2, "clip.MP4", false, 19);
            using var snapshot = new SpaceSnapshot(root, entries, 5, 3, null, new Dictionary<SpaceIssueKind,int>(), [], TimeSpan.Zero, false);
            store.ReplaceLive(snapshot.Metadata, entries.Count, entries, default, null);
            Assert.Equal(4, store.DuplicateCandidates(root, DuplicateMode.Exact, null, default).Count);
            Assert.Equal(2, store.DuplicateCandidates(Path.Join(root,"sub"), DuplicateMode.Exact, null, default).Count);
            Assert.Single(store.DuplicateCandidates(Path.Join(root,"sub"), DuplicateMode.Exact, 11, default));
            Assert.EndsWith("one.PNG", Assert.Single(store.DuplicateCandidates(root, DuplicateMode.SimilarImages, null, default)).Path);
            Assert.EndsWith("clip.MP4", Assert.Single(store.DuplicateCandidates(root, DuplicateMode.SimilarVideos, null, default)).Path);
        }
        finally { fixture.Delete(true); }
    }
}
