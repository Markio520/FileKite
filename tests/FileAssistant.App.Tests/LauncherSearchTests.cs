using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;

namespace FileAssistant.App.Tests;

public sealed class LauncherSearchTests
{
    [Fact]
    public async Task PinAndUsePersistAcrossReopenAndAreMergedBeyondTheIndexPage()
    {
        var dir = Directory.CreateTempSubdirectory("FileKite-Launcher-");
        try
        {
            string saved = Path.Join(dir.FullName, "deep.exe"); File.WriteAllText(saved, "");
            var store = new Store(); var index = new Index();
            var search = new LauncherSearch(index, store, f => new(f));
            await search.ChangeAsync(saved, true); await search.ChangeAsync(saved, false);
            var reopen = new LauncherSearch(index, store, f => new(f)); await reopen.LoadAsync();
            Assert.True(reopen.IsPinned(saved));
            var result = await reopen.QueryAsync("", LauncherFilter.Applications, [], new(), _ => { }, default);
            Assert.Equal(saved, result.Items[0].Path); Assert.Equal(SearchKind.Applications, index.Last!.Kind);
            var folders = await reopen.QueryAsync("", LauncherFilter.Folders, [], new(), _ => { }, default);
            Assert.DoesNotContain(folders.Items, f => f.Path == saved);
            await reopen.ChangeAsync(saved, true);
            Assert.False(reopen.IsPinned(saved));
        }
        finally { dir.Delete(true); }
    }
    [Fact]
    public async Task FavoritesFromPickerAndDropAreIdempotentAndRestoreWithoutAnIndexQuery()
    {
        var directory = Directory.CreateTempSubdirectory("FileKite-Favorites-");
        try
        {
            string Create(string name) { var path = Path.Join(directory.FullName,name); File.WriteAllText(path,""); return path; }
            var programs = new[] { "one.exe", "two.LNK", "three.bat", "four.cmd", "five.msi" }.Select(Create).ToArray();
            var document = Create("recent.txt");
            var index = new Index(); var store = new Store();
            var service = new LauncherSearch(index,store,f => new(f));
            Assert.Equal(5,await service.AddProgramsAsync([.. programs, programs[0], document, directory.FullName, Path.Join(directory.FullName,"gone.exe")]));
            Assert.Equal(0,await service.AddProgramsAsync(programs));
            await service.ChangeAsync(programs[3],false);
            await service.ChangeAsync(document,true);
            await service.ChangeAsync(document,false);
            var reopened = new LauncherSearch(index,store,f => new(f));
            await reopened.LoadAsync();
            var home = await reopened.HomeAsync(default);
            Assert.Equal(programs,home.Favorites.Select(item => item.Path));
            Assert.Equal(new[] { document, programs[3] },home.Recent.Select(item => item.Path));
            Assert.DoesNotContain(home.Favorites, item => item.Path == document);
            Assert.Null(index.Last);
            await reopened.ChangeAsync(programs[0],true);
            Assert.DoesNotContain((await reopened.HomeAsync(default)).Favorites,item => item.Path == programs[0]);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task HomeResolvesOnlyVisibleRecentAndPinnedItems()
    {
        var directory = Directory.CreateTempSubdirectory("FileKite-Recent-");
        try
        {
            var paths = Enumerable.Range(0, 256).Select(i => Path.Join(directory.FullName, $"{i}.exe")).ToArray();
            var store = new Store();
            var now = DateTimeOffset.UtcNow;
            // The newest history entry is missing. One recent and one older entry are pinned.
            var history = paths.Select((p, i) => new LauncherUse(p, Pinned: i is 0 or 254, Count: 1, Last: now.AddMinutes(i)));
            await store.WriteAsync(System.Text.Json.JsonSerializer.Serialize(history));
            foreach (string path in paths[..^1]) File.WriteAllText(path, "");
            int reads = 0;
            var search = new LauncherSearch(new Index(), store, f => { reads++; return new(f); });
            await search.LoadAsync();
            var home = await search.HomeAsync(default);
            Assert.Equal(new[] { paths[0], paths[254] }, home.Favorites.Select(i => i.Path));
            Assert.Equal(paths.Reverse().Skip(1).Take(12), home.Recent.Select(i => i.Path));
            Assert.Equal(13, reads);
        }
        finally { directory.Delete(true); }
    }

    private sealed class Store : ISettingsStore
    {
        private string? json;
        public Task<string?> ReadAsync() => Task.FromResult(json);
        public Task WriteAsync(string contents) { json = contents; return Task.CompletedTask; }
    }
    private sealed class Index : IFileSearch
    {
        public SearchRequest? Last { get; private set; }
        public Task<SearchPage> SearchAsync(SearchRequest request, IReadOnlyList<SearchFile> batch, IProgress<SearchProgress>? progress, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(new SearchPage([], 0, "index"));
        }
        public void InvalidateFolder() { }
    }
}
