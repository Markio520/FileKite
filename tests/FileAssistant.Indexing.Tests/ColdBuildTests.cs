using System.Diagnostics;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.FileSystem.Ntfs;

namespace FileAssistant.Indexing.Tests;

public sealed class ColdBuildTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("FileKite-stream-").FullName;
    private string Root => Path.Join(temp, "volume");
    private string Cache => Path.Join(temp, "indexes");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstCommittedBatchFindsACommonFileWhileTheVolumeIsStillBeingBuilt(bool explicitFastRequest)
    {
        var documents = Directory.CreateDirectory(Path.Join(Root, "Documents")).FullName;
        var bulk = Directory.CreateDirectory(Path.Join(Root, "ZZ_archive")).FullName;
        var marker = Path.Join(documents, "合同报告.txt");
        File.WriteAllText(marker, "common document");
        for (int i = 0; i < 1600; i++) File.WriteAllText(Path.Join(bulk, $"archive-{i:D4}.txt"), "abc");

        await using var engine = new SharedIndexEngine(Cache, "", () => [Root], new NoJournal(), TimeSpan.FromHours(1));
        Assert.False(engine.HasSavedVolumeIndex());
        Assert.False(Directory.Exists(Cache));
        using var resume = new ManualResetEventSlim();
        var preview = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Changed += _ =>
        {
            if (preview.TrySetResult() && !resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var all = explicitFastRequest ? engine.RebuildFastAsync(stop.Token) : engine.EnsureReadyAsync(null, stop.Token);
        var clock = Stopwatch.StartNew();
        var request = new SearchRequest { Text = "htbg", PinyinSearch = true, AllowPartialIndex = true };
        try
        {
            await preview.Task.WaitAsync(stop.Token);
            var early = await engine.SearchAsync(request, [], null, stop.Token);
            Assert.False(all.IsCompleted);
            Assert.True(engine.IsUpdating);
            Assert.False(engine.HasSavedVolumeIndex());
            Assert.True(early.IsPartialIndex);
            Assert.Equal(marker, Assert.Single(early.Items).FullPath);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"Cold first hit took {clock.Elapsed}.");
            Assert.Empty((await engine.SearchAsync(request with { ExcludedDirectories = ["Documents"] }, [], null, stop.Token)).Items);
        }
        finally { resume.Set(); }

        await all;
        Assert.False(engine.IsUpdating);
        Assert.True(engine.HasSavedVolumeIndex());
        var late = await engine.SearchAsync(request with { Text = "archive-", Offset = 1390, PageSize = 5 }, [], null, stop.Token);
        Assert.False(late.IsPartialIndex);
        Assert.Equal(1600, late.Total);
        Assert.Equal("archive-1390.txt", late.Items[0].Name);
        using var exact = new SpaceScanner().Scan(Root, null, default);
        using var indexed = await engine.ReadCurrentAsync(Root, null, default);
        Assert.Equal(exact.Entries.Count, indexed.Entries.Count);
        foreach (int i in Enumerable.Range(0, exact.Entries.Count))
        {
            var actual = indexed.Entries[indexed.Find(exact.FileOf(i).FullPath)!.Value];
            Assert.Equal(exact.Entries[i] with { Parent = actual.Parent }, actual);
        }
    }

    [Fact]
    public void InterruptedPagesStaySearchableAcrossProcessesAndAReplacementDropsOldNames()
    {
        Directory.CreateDirectory(Root);
        var catalog = new IndexCatalog(Cache);
        var store = catalog.ForRoot(Root);
        var root = new SpaceEntry("volume", -1, new(default, 0, 0, FileAttributes.Directory, 1), 0, 0, 0);
        int publications = 0;
        using (var build = store.BeginColdBuild(default, () => publications++)!)
        {
            build.Observe(root, Root);
            for (int i = 0; i < 8704; i++)
                build.Observe(new($"old-{i:D5}.txt", 0, new(default, 0, 0, FileAttributes.Normal, 1), i, 0, 0), Root);
        }
        Assert.True(publications >= 3);
        var reopened = catalog.ForRoot(Root);
        var query = new SearchRequest { Text = "old-", Offset = 6000, PageSize = 2 };
        var page = IndexedFileSearch.Query([reopened], query, default);
        Assert.True(page.IsPartialIndex);
        Assert.InRange(page.Total, 6002, 8704);
        Assert.Equal("old-06000.txt", page.Items[0].Name);
        Assert.Equal(6000, page.Items[0].Size);
        Assert.Null(reopened.GetLiveState());

        var child = Path.Join(Root, "new-document.txt");
        File.WriteAllText(child, "example");
        using var replacement = reopened.BeginColdBuild(default, () => { })!;
        var meta = new SpaceScanner(Cache).ScanToIndex(Root, null, default, new HashSet<string>(), replacement.Observe, replacement.SetDirectoryTotals);
        var cursor = new JournalCursor(42, 17);
        var final = replacement.Finish(meta, cursor, Cache);
        Assert.NotEqual(page.IndexGeneration, final.Generation);
        Assert.Equal(cursor, reopened.GetLiveState()!.Cursor);
        Assert.Equal(0, IndexedFileSearch.Query([reopened], query, default).Total);
        Assert.Equal(child, Assert.Single(IndexedFileSearch.Query([reopened], query with { Text = "document", Offset = 0 }, default).Items).FullPath);
    }

    [Fact]
    public async Task MissingMftHelperHandsTheIndexBackToItsStreamingDirectoryReader()
    {
        string disk = Path.GetPathRoot(temp)!;
        var scanner = new FastSpaceScanner(Path.Join(temp, "missing-helper.exe"));
        // The directory fallback is replaced by a sentinel. This exercises the real helper
        // selection and failure path without scanning the host volume or requesting elevation.
        var fallback = await scanner.ScanToAsync(disk, null, default,
            (meta, count, rows) => throw new InvalidOperationException("No helper supplied data."),
            (requested, reason) => (requested, reason));
        Assert.Equal(disk, fallback.requested);
        if (FastSpaceScanner.IsNtfsRoot(disk)) Assert.Contains("快速扫描不可用", fallback.reason);
        Assert.False(scanner.PermissionDeclined);
    }

    [Fact]
    public async Task CorruptSqliteDatabaseIsAutomaticallyQuarantinedAndRebuiltWithoutStartupCrash()
    {
        Directory.CreateDirectory(Root);
        var marker = Path.Join(Root, "恢复自愈验证.txt");
        File.WriteAllText(marker, "self-heal");

        var catalog = new IndexCatalog(Cache);
        var store = catalog.ForRoot(Root);
        Directory.CreateDirectory(Cache);
        File.WriteAllBytes(store.DatabasePath, "NOT-A-VALID-SQLITE-3-FILE-HEADER-CRASH-SIM"u8.ToArray());
        File.WriteAllBytes(store.DatabasePath + "-wal", [1, 2, 3, 4, 5]);
        File.WriteAllBytes(store.DatabasePath + "-shm", [6, 7, 8, 9, 0]);

        await using var engine = new SharedIndexEngine(Cache, "", () => [Root], new NoJournal(), TimeSpan.FromHours(1));
        Assert.False(engine.HasSavedVolumeIndex());
        _ = engine.GetStatus();

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await engine.EnsureReadyAsync(null, stop.Token);
        Assert.True(engine.HasSavedVolumeIndex());

        var found = await engine.SearchAsync(new SearchRequest { Text = "恢复自愈验证" }, [], null, stop.Token);
        Assert.Equal(marker, Assert.Single(found.Items).FullPath);
    }

    [Fact]
    public async Task ConcurrentQueryCancellationRacesNeverFaultSqliteInterruptScope()
    {
        Directory.CreateDirectory(Root);
        for (int i = 0; i < 600; i++)
            File.WriteAllText(Path.Join(Root, $"race-item-{i:D4}.txt"), "x");

        var catalog = new IndexCatalog(Cache);
        var store = catalog.ForRoot(Root);
        using (var build = store.BeginColdBuild(default, () => { })!)
        {
            var meta = new SpaceScanner(Cache).ScanToIndex(Root, null, default, new HashSet<string>(), build.Observe, build.SetDirectoryTotals);
            build.Finish(meta, null, Cache);
        }

        var tasks = Enumerable.Range(0, 8).Select(async worker =>
        {
            for (int iter = 0; iter < 25; iter++)
            {
                using var cts = new CancellationTokenSource();
                var cancelTask = Task.Run(async () =>
                {
                    await Task.Yield();
                    cts.Cancel();
                });
                try
                {
                    _ = IndexedFileSearch.Query([store], new SearchRequest { Text = "race-item-" }, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Expected clean cancellation
                }
                await cancelTask;
            }
        });

        await Task.WhenAll(tasks);
    }

    private sealed class NoJournal : IVolumeJournal
    {
        public JournalHead? Head(string root) => null;
        public JournalBatch Read(string root, JournalCursor cursor, long through, CancellationToken token) => throw new InvalidOperationException();
    }

    public void Dispose() => Directory.Delete(temp, true);
}
