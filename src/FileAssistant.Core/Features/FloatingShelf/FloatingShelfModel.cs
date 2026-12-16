using FileAssistant.Core.Features.FileInput;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.Core.Features.FloatingShelf;

public enum FloatingShelfEntryState { Available, Moved, Unavailable }

public sealed record FloatingShelfEntry(string Path, bool IsFolder, long? Size, FloatingShelfEntryState State)
{
    public static FloatingShelfEntry FromFile(SearchFile file, FloatingShelfEntryState state = FloatingShelfEntryState.Available) =>
        new(file.FullPath, file.IsFolder, file.Size, state);
}

public readonly record struct FloatingShelfReceipt(int Added, int Duplicates, int Unavailable, int Unsupported, int OverLimit);

public sealed class FloatingShelfModel
{
    public const int Capacity = 200;
    private readonly List<FloatingShelfEntry> entries = [];
    public IReadOnlyList<FloatingShelfEntry> Entries => entries;

    public static void ToggleSelection(HashSet<string> selection, string path, bool control)
    {
        var deselect = selection.Contains(path) && (control || selection.Count == 1);
        if (!control) selection.Clear();
        if (deselect) selection.Remove(path);
        else selection.Add(path);
    }

    public bool MatchesClearRequest(IReadOnlyList<string> paths) =>
        paths.Count == entries.Count && entries.Select(entry => entry.Path).SequenceEqual(paths, StringComparer.OrdinalIgnoreCase);

    public static string[] SendPaths(IEnumerable<FloatingShelfEntry> entries, IReadOnlySet<string>? selected) =>
        entries.Where(entry => selected is not { Count: > 0 } || selected.Contains(entry.Path))
            .Select(entry => entry.Path).ToArray();

    public FloatingShelfReceipt Add(FileImportReport report, IReadOnlySet<string>? mirrored = null)
    {
        var known = entries.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int added = 0, duplicates = 0, unavailable = 0, unsupported = 0, overLimit = 0;
        foreach (var item in report.Items)
        {
            if (item.Status == FileImportStatus.Duplicate || known.Contains(item.Path) || mirrored?.Contains(item.Path) == true)
                duplicates++;
            else if (item.Status == FileImportStatus.Unsupported)
                unsupported++;
            else if (item.File is not { } file)
                unavailable++;
            else if (entries.Count >= Capacity)
                overLimit++;
            else
            {
                known.Add(item.Path);
                entries.Add(FloatingShelfEntry.FromFile(file));
                added++;
            }
        }

        return new(added, duplicates, unavailable, unsupported, overLimit);
    }

    public int Remove(IEnumerable<string> paths)
    {
        var removed = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return entries.RemoveAll(entry => removed.Contains(entry.Path));
    }

    public int MergeStaging(IEnumerable<FloatingShelfEntry> staged)
    {
        var known = entries.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int excess = 0;
        foreach (var entry in staged)
        {
            if (!known.Add(entry.Path)) continue;
            if (entries.Count < Capacity) entries.Add(entry);
            else excess++;
        }
        return excess;
    }

    public bool Refresh(FileImportReport report, Func<FileImportItem, bool> isMoved, IReadOnlySet<string> scope)
    {
        var results = report.Items.ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        for (int i = 0; i < entries.Count; i++)
        {
            var previous = entries[i];
            if (!scope.Contains(previous.Path)) continue;
            var next = results.TryGetValue(previous.Path, out var item)
                ? item.File is { } file
                    ? FloatingShelfEntry.FromFile(file)
                    : previous with { State = isMoved(item) ? FloatingShelfEntryState.Moved : FloatingShelfEntryState.Unavailable }
                : previous with { State = FloatingShelfEntryState.Unavailable };
            if (previous == next) continue;
            entries[i] = next;
            changed = true;
        }
        return changed;
    }
}

public enum FloatingShelfIdleAction { None, Destroy, Collapse }

public static class FloatingShelfLifetime
{
    public static FloatingShelfIdleAction Evaluate(bool autoClose, bool interacting, bool pinned, int count,
        TimeSpan idle, TimeSpan emptyDelay, TimeSpan collapseDelay)
    {
        if (!autoClose || interacting) return FloatingShelfIdleAction.None;
        if (count == 0) return idle >= emptyDelay ? FloatingShelfIdleAction.Destroy : FloatingShelfIdleAction.None;
        return !pinned && idle >= collapseDelay ? FloatingShelfIdleAction.Collapse : FloatingShelfIdleAction.None;
    }
}
