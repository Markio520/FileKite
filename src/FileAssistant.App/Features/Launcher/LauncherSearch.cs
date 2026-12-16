using System.Text.Json;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;


namespace FileAssistant.App.Features.FloatingSearch;

internal sealed class LauncherSearch(IFileSearch index, ISettingsStore store, Func<SearchFile, LauncherItem> resolve)
{
    private readonly SemaphoreSlim writes = new(1, 1);
    private LauncherUse[] history = [];
    private bool loaded;
    public bool IsPinned(string path) => history.Any(v => v.Pinned && v.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    public async Task LoadAsync()
    {
        await writes.WaitAsync();
        try
        {
            if (loaded) return;
            if (await store.ReadAsync() is { } json)
                history = (JsonSerializer.Deserialize<LauncherUse[]>(json) ?? []).Where(v => v is not null && !string.IsNullOrWhiteSpace(v.Path))
                    .DistinctBy(v => v.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            loaded = true;
        }
        finally { writes.Release(); }
    }

    internal static readonly string[] ProgramExtensions = [".exe", ".lnk", ".bat", ".cmd", ".msi"];

    internal static bool IsProgram(string path) =>
        ProgramExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    internal static string SlotLabel(int index, bool pinned = false, bool afterQuickRow = false)
    {
        int slot = index + (afterQuickRow ? 2 : 1);
        return slot is >= 1 and <= 9 ? (pinned ? "Alt+" : "Ctrl+") + slot : "";
    }

    internal static int NextFavorite(int current, int columns, int count, int direction)
    {
        int row = current / columns + direction;
        return row < 0 || row * columns >= count ? -1 : Math.Min(count - 1, current + direction * columns);
    }

    internal static string ReplacePrefix(string text, LauncherFilter? scope)
    {
        var trimmed = text.TrimStart();
        var parsed = LauncherCatalog.ParsePrefixedQuery(LauncherFilter.All, text);
        if (parsed.PrefixTag is null && scope.HasValue) return text;
        if (parsed.PrefixTag is not null)
            trimmed = trimmed[trimmed.TakeWhile(ch => !char.IsWhiteSpace(ch)).Count()..].TrimStart();
        var prefix = scope switch
        {
            null => ":c", LauncherFilter.Applications => ":app", LauncherFilter.Documents => ":doc",
            LauncherFilter.Images => ":img", LauncherFilter.Media => ":vid", LauncherFilter.Archives => ":zip",
            LauncherFilter.Folders => ":dir", _ => ":all"
        };
        return $"{prefix} {trimmed}";
    }

    internal async Task<int> AddProgramsAsync(IEnumerable<string> paths)
    {
        var valid = paths.Where(p => Path.IsPathFullyQualified(p) && IsProgram(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
            var pinned = new Dictionary<string, LauncherItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in saved.Where(v => v.Pinned && IsProgram(v.Path)))
            {
                token.ThrowIfCancellationRequested();
                if (!File.Exists(entry.Path)) continue;
                var item = resolve(new(entry.Path, false, null, null));
                favorites.Add(item);
                pinned[entry.Path] = item;
            }
            var recent = new List<LauncherItem>(12);
            foreach (var entry in saved.Where(v => v.Count > 0).OrderByDescending(v => v.Last))
            {
                token.ThrowIfCancellationRequested();
                if (!pinned.TryGetValue(entry.Path, out var item))
                {
                    bool folder = Directory.Exists(entry.Path);
                    if (!folder && !File.Exists(entry.Path)) continue;
                    item = resolve(new(entry.Path, folder, null, null));
                }
                recent.Add(item);
                if (recent.Count == 12) break;
            }
            return (favorites.ToArray(), recent.ToArray());
        }, token);
    }

    internal async Task ApplyPathChangesAsync(IReadOnlyList<PathChange> changes, IReadOnlyList<string> removed)
    {
        await LoadAsync();
        await writes.WaitAsync();
        try
        {
            if (history.Length == 0) return;
            var map = NamingRulesEngine.CreatePathMapper(changes);
            var deleted = removed.Select(Path.TrimEndingDirectorySeparator).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var next = history.Select(item => item with { Path = map(item.Path) })
                .Where(item => !Core.Features.FileCollections.FileCollection.IsRemoved(item.Path, deleted))
                .DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (next.SequenceEqual(history)) return;
            await store.WriteAsync(JsonSerializer.Serialize(next));
            history = next;
        }
        finally { writes.Release(); }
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
            if (next.SequenceEqual(history)) return;
            await store.WriteAsync(JsonSerializer.Serialize(next));
            history = next;
        }
        finally { writes.Release(); }
    }

    public async Task<(LauncherItem[] Items, bool Partial)> QueryAsync(string text, LauncherFilter filter,
        IReadOnlyList<LauncherItem> shortcuts, AppSettings settings, Action<LauncherItem[]>? localResults, CancellationToken token,
        IProgress<SearchProgress>? progress = null, Task<LauncherItem[]>? discovery = null)
    {
        var parsed = LauncherCatalog.ParsePrefixedQuery(filter, text);
        var request = LauncherCatalog.Request(filter, text) with
        {
            PinyinSearch = settings.PinyinSearch,
            ShowHidden = settings.ShowHidden,
            ExcludedDirectories = settings.ExcludedDirectories,
            ContentLimitMB = settings.ContentLimitMB
        };
        var previous = history;
        LauncherItem[] Match(IEnumerable<LauncherItem> candidates)
        {
#if WINDOWS
            var evaluate = SearchRules.Compile(request, contentMatcher: Indexing.LocalSearchFiles.ContentMatcher(request, token));
#else
            var evaluate = SearchRules.Compile(request);
#endif
            var excluded = new SearchDirectoryFilter(request.ExcludedDirectories);
            return candidates.Where(i =>
            {
                token.ThrowIfCancellationRequested();
                return !excluded.Excludes(i.Path) && (evaluate.Matches(i.File) || i.Target is { } target && evaluate.Matches(new(target, false, null, null)));
            }).ToArray();
        }

        var local = await Task.Run(() =>
        {
            var saved = previous.Select(v =>
            {
                token.ThrowIfCancellationRequested();
                return new SearchFile(v.Path, Directory.Exists(v.Path), null, null);
            }).Where(f => f.IsFolder || File.Exists(f.FullPath)).Select(resolve);
            return Match(saved.Concat(shortcuts));
        }, token);
        token.ThrowIfCancellationRequested();
        if (local.Length > 0) localResults?.Invoke(LauncherCatalog.Rank(local, previous, DateTimeOffset.UtcNow, parsed.Text));
        var page = await index.SearchAsync(request, [], progress, token);
        if (discovery == null)
            return (await Task.Run(() => LauncherCatalog.Rank(local.Concat(page.Items.Select(resolve)),
                previous, DateTimeOffset.UtcNow, parsed.Text), token), page.IsPartialIndex);
        var indexed = await Task.Run(() => page.Items.Select(resolve).ToArray(), token);
        token.ThrowIfCancellationRequested();
        // Start-menu enumeration can be slow on a cold desktop. It must not
        // hold back pinned matches or a completed index page.
        if (!discovery.IsCompleted && indexed.Length != 0)
            localResults?.Invoke(LauncherCatalog.Rank(local.Concat(indexed), previous, DateTimeOffset.UtcNow, parsed.Text));
        var links = await discovery.WaitAsync(token);
        var combined = await Task.Run(() => LauncherCatalog.Rank(local.Concat(Match(links)).Concat(indexed),
            previous, DateTimeOffset.UtcNow, parsed.Text), token);
        return (combined, page.IsPartialIndex);
    }
}
