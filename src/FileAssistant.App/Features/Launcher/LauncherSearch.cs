using System.Text.Json;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;


namespace FileAssistant.App.Features.FloatingSearch;

internal sealed class LauncherSearch(IFileSearch index, ISettingsStore store, Func<SearchFile, LauncherItem> resolve)
{
    private readonly SemaphoreSlim writes = new(1, 1);
    private LauncherUse[] history = [];
    public bool IsPinned(string path) => history.Any(v => v.Pinned && v.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    public async Task LoadAsync()
    {
        await writes.WaitAsync();
        try
        {
            if (await store.ReadAsync() is { } json)
                history = (JsonSerializer.Deserialize<LauncherUse[]>(json) ?? []).Where(v => v is not null && !string.IsNullOrWhiteSpace(v.Path))
                    .DistinctBy(v => v.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        finally { writes.Release(); }
    }

    internal static readonly string[] ProgramExtensions = [".exe", ".lnk", ".bat", ".cmd", ".msi"];

    internal async Task<int> AddProgramsAsync(IEnumerable<string> paths)
    {
        var valid = paths.Where(p => Path.IsPathFullyQualified(p) && ProgramExtensions.Contains(Path.GetExtension(p),
            StringComparer.OrdinalIgnoreCase) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await writes.WaitAsync();
        try
        {
            var additions = valid.Where(p => !IsPinned(p)).ToArray();
            if (additions.Length == 0) return 0;
            var next = history;
            foreach (var path in additions.Reverse()) next = LauncherCatalog.Change(next, path, true, DateTimeOffset.UtcNow);
            await store.WriteAsync(JsonSerializer.Serialize(next));
            history = next;
            return additions.Length;
        }
        finally { writes.Release(); }
    }

    internal Task<(LauncherItem[] Favorites, LauncherItem[] Recent)> HomeAsync(CancellationToken token)
    {
        var saved = history;
        return Task.Run(() =>
        {
            var favorites = new List<LauncherItem>();
            var recent = new List<(LauncherItem Item, DateTimeOffset Last)>();
            foreach (var entry in saved)
            {
                token.ThrowIfCancellationRequested();
                bool folder = Directory.Exists(entry.Path);
                if (!folder && !File.Exists(entry.Path)) continue;
                var item = resolve(new(entry.Path, folder, null, null));
                if (entry.Pinned && !folder && ProgramExtensions.Contains(Path.GetExtension(entry.Path), StringComparer.OrdinalIgnoreCase))
                    favorites.Add(item);
                if (entry.Count > 0) recent.Add((item, entry.Last));
            }
            return (favorites.ToArray(), recent.OrderByDescending(x => x.Last).Take(12).Select(x => x.Item).ToArray());
        }, token);
    }

    public async Task ChangeAsync(string path, bool pin)
    {
        await writes.WaitAsync();
        try
        {
            var next = LauncherCatalog.Change(history, path, pin, DateTimeOffset.UtcNow);
            await store.WriteAsync(JsonSerializer.Serialize(next));
            history = next;
        }
        finally { writes.Release(); }
    }

    public async Task ReorderPinnedAsync(IReadOnlyList<string> orderedPinnedPaths)
    {
        await writes.WaitAsync();
        try
        {
            var next = LauncherCatalog.ReorderPinned(history, orderedPinnedPaths);
            await store.WriteAsync(JsonSerializer.Serialize(next));
            history = next;
        }
        finally { writes.Release(); }
    }

    public async Task<(LauncherItem[] Items, bool Partial)> QueryAsync(string text, LauncherFilter filter,
        IReadOnlyList<LauncherItem> shortcuts, AppSettings settings, Action<LauncherItem[]> localResults, CancellationToken token)
    {
        var request = LauncherCatalog.Request(filter, text) with { PinyinSearch = settings.PinyinSearch,
            ShowHidden = settings.ShowHidden, ExcludedDirectories = settings.ExcludedDirectories };
        var previous = history;
        var local = await Task.Run(() =>
        {
            var evaluate = SearchRules.Compile(request);
            var excluded = new SearchDirectoryFilter(request.ExcludedDirectories);
            var saved = previous.Select(v => new SearchFile(v.Path, Directory.Exists(v.Path), null, null))
                .Where(f => f.IsFolder || File.Exists(f.FullPath)).Select(resolve);
            return saved.Concat(shortcuts).Where(i =>
            {
                token.ThrowIfCancellationRequested();
                return !excluded.Excludes(i.Path) && (evaluate.Matches(i.File) || i.Target is { } target && evaluate.Matches(new(target, false, null, null)));
            }).ToArray();
        }, token);
        token.ThrowIfCancellationRequested();
        if (local.Length > 0) localResults(LauncherCatalog.Rank(local, previous, DateTimeOffset.UtcNow, text));
        var page = await index.SearchAsync(request, [], null, token);
        return (await Task.Run(() => LauncherCatalog.Rank(local.Concat(page.Items.Select(resolve)),
            previous, DateTimeOffset.UtcNow, text), token), page.IsPartialIndex);
    }
}
