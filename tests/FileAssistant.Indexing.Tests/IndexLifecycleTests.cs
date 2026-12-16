using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Indexing.Tests;

public sealed class IndexLifecycleTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("FileKite-lifecycle-").FullName;
    private string Root => Directory.CreateDirectory(Path.Join(temp, "root")).FullName;
    private string Cache => Path.Join(temp, "db");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstSearchBeforeMonitorTickSeesHiddenWindowChanges(bool stayInTray)
    {
        var root = Root;
        var journal = new Journal();
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], journal, TimeSpan.FromHours(1))
            { IsInBackground = true };
        await engine.EnsureReadyAsync(null, default);
        var added = Path.Join(root, "before-tick.log");
        File.WriteAllText(added, "new");
        journal.Add(added);
        engine.IsInBackground = stayInTray;
        var result = await engine.SearchAsync(new() { Text = "before-tick", ShowHidden = true }, [], null, default);
        Assert.Equal(added, Assert.Single(result.Items).FullPath);
    }

    [Fact]
    public async Task DisabledVolumesDoNotPreventBackgroundDeferral()
    {
        var root = Root;
        var second = Directory.CreateDirectory(Path.Join(temp, "disabled")).FullName;
        var settings = new AppSettings { IndexedVolumes = [root, second] };
        var journal = new Journal();
        await using var engine = new SharedIndexEngine(Cache, "", () => [root, second], journal,
            TimeSpan.FromMilliseconds(60), () => settings) { IsInBackground = true };
        await engine.EnsureReadyAsync(null, default);
        settings = settings with { IndexedVolumes = [root] };
        await engine.ApplyVolumeSettingsAsync();
        int checks = journal.Checks;
        await Task.Delay(350);
        Assert.Equal(checks, journal.Checks);
    }

    [Fact]
    public async Task BackgroundJournalBatchesTicksAndCatchesUpBeforeLauncherSearch()
    {
        var root = Root;
        var journal = new Journal();
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], journal, TimeSpan.FromMilliseconds(50))
            { IsInBackground = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await engine.EnsureReadyAsync(null, timeout.Token);
        var checks = journal.Checks;
        var added = Path.Join(root, "first-while-hidden.log");
        File.WriteAllText(added, "online");
        journal.Add(added);
        await Task.Delay(350, timeout.Token);
        Assert.Equal(checks, journal.Checks);
        var search = await engine.SearchAsync(new() { Text = "first-while-hidden", ShowHidden = true }, [], null, timeout.Token);
        Assert.Equal(added, Assert.Single(search.Items).FullPath);
        engine.IsInBackground = false;
        var second = Path.Join(root, "resumed.log");
        File.WriteAllText(second, "online");
        journal.Add(second);
        var store = new IndexCatalog(Cache).ForRoot(root);
        while (store.GetLiveState()?.Info.Files != 2) await Task.Delay(50, timeout.Token);
    }

    [Fact]
    public async Task HiddenWindowDoesNotDeferWatcherOrExplicitRefresh()
    {
        var root = Root;
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], new Journal(false), TimeSpan.FromMilliseconds(60))
            { IsInBackground = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await engine.EnsureReadyAsync(null, timeout.Token);
        var added = Path.Join(root, "observed.log");
        File.WriteAllText(added, "new");
        var store = new IndexCatalog(Cache).ForRoot(root);
        while (store.GetLiveState()?.Info.Files != 1) await Task.Delay(50, timeout.Token);
        File.Delete(added);
        await engine.SynchronizeAsync(timeout.Token);
        Assert.Equal(0, store.GetLiveState()!.Info.Files);
    }

    [Fact]
    public async Task PropagatedSizesMatchFullScanAcrossNestedChangesAndMoves()
    {
        var root = Root;
        var left = Directory.CreateDirectory(Path.Join(root, "both", "left")).FullName;
        var right = Directory.CreateDirectory(Path.Join(root, "both", "right")).FullName;
        var moving = Path.Join(left, "moving.data");
        var growing = Path.Join(right, "growing.txt");
        var removed = Path.Join(left, "removed.txt");
        var target = Path.Join(right, "moved.data");
        File.WriteAllBytes(moving, new byte[34000]);
        File.WriteAllBytes(growing, new byte[7300]);
        File.WriteAllBytes(removed, new byte[12500]);
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], new Journal(), TimeSpan.FromHours(1));
        await engine.EnsureReadyAsync(null, default);
        File.Move(moving, target);
        File.WriteAllBytes(growing, new byte[60000]);
        File.Delete(removed);
        using var snapshot = await engine.RefreshPathsAsync(root, [moving, target, growing, removed], null, default);
        using var truth = new SpaceScanner().Scan(root, null, default);
        foreach (var path in new[] { root, Path.Join(root, "both"), left, right, target, growing })
        {
            var expected = truth.Entries[truth.Find(path)!.Value];
            var actual = snapshot.Entries[snapshot.Find(path)!.Value];
            Assert.Equal((expected.LogicalBytes, expected.AllocatedBytes, expected.CountedBytes, expected.Flags),
                (actual.LogicalBytes, actual.AllocatedBytes, actual.CountedBytes, actual.Flags));
        }
        Assert.Equal(SpaceQueries.Types(truth, default), SpaceQueries.Types(snapshot, default));
    }

    [Fact]
    public async Task PathFilterMatchesNestedParentAndLeafBoundaryWithOrdinalCaseFolding()
    {
        var root = Root;
        var first = Path.Join(Directory.CreateDirectory(Path.Join(root, "资料ABC")).FullName, "项目01.TXT");
        var deep = Path.Join(Directory.CreateDirectory(Path.Join(root, "资料ABC", "项目02")).FullName, "a.txt");
        File.WriteAllText(first, "1");
        File.WriteAllText(deep, "2");
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], new Journal(), TimeSpan.FromHours(1));
        await engine.EnsureReadyAsync(null, default);
        foreach (var text in new[] { @"资料abc\项目0", @"abc\项目01", @"资料ABC\", @"项目02\a", @"\项目02\", "abc" })
        {
            var page = await engine.SearchAsync(new() { ShowHidden = true, MatchPath = true, Text = text }, [], null, default);
            Assert.Equal(new[] { first, deep }.Where(path => path.Contains(text, StringComparison.OrdinalIgnoreCase)).Order(),
                page.Items.Where(row => !row.IsFolder).Select(row => row.FullPath).Order());
        }
    }

    [Fact]
    public async Task QuietSynchronizationReadsOneHeadWithoutRewritingTheIndex()
    {
        var root = Root;
        var journal = new Journal();
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], journal, TimeSpan.FromHours(1));
        await engine.EnsureReadyAsync(null, default);
        var store = new IndexCatalog(Cache).ForRoot(root);
        var stamp = File.GetLastWriteTimeUtc(store.DatabasePath);
        var checks = journal.Checks;
        for (int i = 0; i < 10; i++) await engine.SynchronizeAsync();
        Assert.Equal(10, journal.Checks - checks);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(store.DatabasePath));
        Assert.NotNull(store.GetLiveState(out bool prepared));
        Assert.True(prepared);
    }

    [Fact]
    public async Task DefaultPageAndDirtyNameSearchFollowMovesAndFolderWatchNotifications()
    {
        var root = Root;
        var other = Directory.CreateDirectory(Path.Join(root, "sub")).FullName;
        var original = Path.Join(root, "纸鸢-one.txt");
        var renamed = Path.Join(root, "纸鸢-two.txt");
        var moved = Path.Join(other, "纸鸢-two.txt");
        await using var engine = new SharedIndexEngine(Cache, "", () => [root], new Journal(false), TimeSpan.FromMilliseconds(80));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await engine.EnsureReadyAsync(null, stop.Token);
        async Task Check(string? expected)
        {
            while (true)
            {
                await Task.Delay(60, stop.Token);
                var page = await engine.SearchAsync(new() { ShowHidden = true }, [], null, stop.Token);
                var rows = page.Items.Where(r => !r.IsFolder).Select(r => r.FullPath).ToArray();
                if (expected is null ? rows.Length != 0 : rows.Length != 1 || rows[0] != expected) continue;
                foreach (var term in new[] { "纸鸢", "zhiyuan", "ext:txt" })
                {
                    var matches = await engine.SearchAsync(new() { Text = term, ShowHidden = true, PinyinSearch = true }, [], null, stop.Token);
                    Assert.Equal(rows, matches.Items.Select(r => r.FullPath));
                }
                return;
            }
        }
        File.WriteAllText(original, "sample");
        await Check(original);
        File.Move(original, renamed);
        await Check(renamed);
        File.Move(renamed, moved);
        await Check(moved);
        File.Delete(moved);
        await Check(null);
    }

    private sealed class Journal(bool available = true) : IVolumeJournal
    {
        private readonly List<JournalChange> events = [];
        public int Checks;
        public void Add(string path)
        {
            var parent = IndexEntryReader.Read(Path.GetDirectoryName(path)!)!.Value.Stamp.Identity;
            var item = IndexEntryReader.Read(path)!.Value.Stamp.Identity;
            lock (events) events.Add(new(parent.Low, parent.High, item.Low, item.High, Path.GetFileName(path), 0x100));
        }
        public JournalHead? Head(string root)
        {
            Interlocked.Increment(ref Checks);
            lock (events) return available ? new(98, 0, events.Count) : null;
        }
        public JournalBatch Read(string root, JournalCursor cursor, long through, CancellationToken token)
        {
            lock (events) return new(new(98, through), events.GetRange((int)cursor.Next, (int)(through - cursor.Next)));
        }
    }

    public void Dispose() => Directory.Delete(temp, true);
}
