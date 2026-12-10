using FileAssistant.Core.Features.Search;

namespace FileAssistant.Core.Features.Launcher;

public enum LauncherFilter { Applications, All, Documents, Images, Media, Archives, Folders }
public sealed record LauncherItem(SearchFile File, string? Target = null, string Arguments = "")
{
    public string Path => File.FullPath;
    public string Name => File.Name;
    public string Parent => System.IO.Path.GetDirectoryName(Target ?? Path) ?? File.Directory;
    // Parameterized shortcuts can launch different apps through the same executable.
    internal string Identity => Target is not null && Arguments.Length == 0 ? Target : Path;
}

public sealed record LauncherUse(string Path, int Count = 0, DateTimeOffset Last = default, bool Pinned = false);

public static class LauncherCatalog
{
    public const string ContentPrefix = ":content";

    public static (LauncherFilter Filter, string Text, string? PrefixTag) ParsePrefixedQuery(LauncherFilter current, string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return (current, rawText ?? "", null);

        var trimmed = rawText.TrimStart();
        if (trimmed[0] is not (':' or '：'))
            return (current, rawText, null);

        int split = 1;
        while (split < trimmed.Length && !char.IsWhiteSpace(trimmed[split])) split++;
        string token = ":" + trimmed[1..split];
        string rest = trimmed[split..].TrimStart();

        return token.ToLowerInvariant() switch
        {
            ":img" or ":image" or ":pic" => (LauncherFilter.Images, rest, ":img"),
            ":doc" or ":docs" => (LauncherFilter.Documents, rest, ":doc"),
            ":vid" or ":video" or ":media" => (LauncherFilter.Media, rest, ":vid"),
            ":zip" or ":arc" or ":archive" => (LauncherFilter.Archives, rest, ":zip"),
            ":dir" or ":folder" => (LauncherFilter.Folders, rest, ":dir"),
            ":app" or ":apps" => (LauncherFilter.Applications, rest, ":app"),
            ":all" => (LauncherFilter.All, rest, ":all"),
            ":big" => (current == LauncherFilter.Applications ? LauncherFilter.All : current,
                string.IsNullOrEmpty(rest) ? "size:>100mb" : $"size:>100mb {rest}", ":big"),
            ":today" => (current == LauncherFilter.Applications ? LauncherFilter.All : current,
                string.IsNullOrEmpty(rest) ? "date:today" : $"date:today {rest}", ":today"),
            ":c" or ContentPrefix => (LauncherFilter.All,
                string.IsNullOrEmpty(rest) ? "" : $"content:\"{rest.TrimEnd().Replace("\"", "")}\"", ContentPrefix),
            _ => (current, rawText, null)
        };
    }

    public static SearchRequest Request(LauncherFilter filter, string text)
    {
        var parsed = ParsePrefixedQuery(filter, text);
        var effectiveFilter = parsed.Filter == LauncherFilter.Applications && SearchRules.MayContainContentFilter(parsed.Text)
            ? LauncherFilter.All
            : parsed.Filter;
        return new()
        {
            Text = parsed.Text, PageSize = 80, AllowPartialIndex = true,
            Kind = effectiveFilter switch
            {
                LauncherFilter.Applications => SearchKind.Applications, LauncherFilter.Images => SearchKind.Images,
                LauncherFilter.Documents => SearchKind.Documents, LauncherFilter.Media => SearchKind.Media,
                LauncherFilter.Archives => SearchKind.Archives, LauncherFilter.Folders => SearchKind.Folders,
                _ => SearchKind.All
            }
        };
    }

    public static string[] ParentLabels(IReadOnlyList<LauncherItem> items)
    {
        string Compact(string parent)
        {
            if (parent.Length <= 48) return parent;
            var parts = parent.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var tail = string.Join(Path.DirectorySeparatorChar, parts.TakeLast(2));
            if (tail.Length > 43) tail = "…" + tail[^40..];
            return Path.GetPathRoot(parent) + @"…\" + tail;
        }
        var labels = items.Select(i => Compact(i.Parent)).ToArray();
        foreach (var common in Enumerable.Range(0, items.Count).GroupBy(i => items[i].Name + "|" + labels[i], StringComparer.OrdinalIgnoreCase))
        {
            var paths = common.Select(i => (Index: i, Parts: items[i].Parent.Split(Path.DirectorySeparatorChar))).ToArray();
            if (paths.Length < 2) continue;
            int divergence = 0;
            int shortest = paths.Min(p => p.Parts.Length);
            while (divergence < shortest && paths.All(p => StringComparer.OrdinalIgnoreCase.Equals(p.Parts[divergence], paths[0].Parts[divergence]))) divergence++;
            if (divergence >= shortest) continue;
            foreach (var (i, parts) in paths)
                labels[i] = Path.GetPathRoot(items[i].Parent) + @"…\" + parts[divergence] + @"\…\" + parts[^1];
        }
        return labels;
    }

    public static LauncherUse[] Change(IReadOnlyList<LauncherUse> previous, string path, bool togglePin, DateTimeOffset now)
    {
        var entry = previous.FirstOrDefault(v => StringComparer.OrdinalIgnoreCase.Equals(v.Path, path)) ?? new(path);
        entry = togglePin ? entry with { Pinned = !entry.Pinned }
            : entry with { Count = (int)Math.Min(int.MaxValue, (long)entry.Count + 1), Last = now };
        var updated = previous.Where(v => !StringComparer.OrdinalIgnoreCase.Equals(v.Path, path)).Prepend(entry).ToArray();
        var favorites = entry.Pinned && !togglePin
            ? previous.Where(v => v.Pinned).Select(v => v.Path.Equals(path, StringComparison.OrdinalIgnoreCase) ? entry : v)
            : updated.Where(v => v.Pinned);
        return favorites.Concat(updated.Where(v => !v.Pinned && v.Count > 0)
            .OrderByDescending(v => v.Last).Take(256)).ToArray();
    }

    public static LauncherUse[] ReorderPinned(IReadOnlyList<LauncherUse> previous, IReadOnlyList<string> orderedPinnedPaths)
    {
        var pinnedByPath = previous.Where(v => v.Pinned)
            .DistinctBy(v => v.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(v => v.Path, StringComparer.OrdinalIgnoreCase);
        var reordered = new List<LauncherUse>(pinnedByPath.Count);
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in orderedPinnedPaths)
        {
            if (pinnedByPath.TryGetValue(path, out var entry) && placed.Add(entry.Path))
                reordered.Add(entry);
        }
        foreach (var entry in previous)
        {
            if (entry.Pinned && placed.Add(entry.Path))
                reordered.Add(entry);
        }
        foreach (var entry in previous)
        {
            if (!entry.Pinned)
                reordered.Add(entry);
        }
        return reordered.ToArray();
    }

    public static LauncherItem[] Rank(IEnumerable<LauncherItem> candidates, IReadOnlyList<LauncherUse> history,
        DateTimeOffset now, string query)
    {
        var usage = history.ToDictionary(v => v.Path, StringComparer.OrdinalIgnoreCase);
        return candidates.Select(item =>
        {
            usage.TryGetValue(item.Path, out var use);
            double age = use is null ? 0 : Math.Max(0, (now - use.Last).TotalDays);
            double score = use is null ? 0 : (1 + Math.Log2(1d + use.Count)) / (1 + age / 7);
            return (Item: item, Pinned: use?.Pinned == true, Score: score);
        }).OrderByDescending(x => x.Pinned).ThenByDescending(x => x.Score)
            .ThenByDescending(x => query.Length > 0 && System.IO.Path.GetFileNameWithoutExtension(x.Item.Name).Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Item.Target is not null)
            .ThenBy(x => x.Item.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Item.Path, StringComparer.Ordinal)
            .DistinctBy(x => x.Item.Identity, StringComparer.OrdinalIgnoreCase).Take(80).Select(x => x.Item).ToArray();
    }
}
