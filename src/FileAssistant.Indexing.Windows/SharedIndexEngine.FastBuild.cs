namespace FileAssistant.Indexing.Windows;

public sealed partial class SharedIndexEngine
{
    public bool HasSavedVolumeIndex()
    {
        var selected = roots().Where(IsSelected).Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return catalog.List(_ => { }).Any(info => selected.Contains(info.Root) && info.HasFullSnapshot);
    }

    public Task RebuildFastAsync(CancellationToken token)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            token.ThrowIfCancellationRequested();
            globalRequested = true;
            volumeRun?.Cancel();
            // Foreground searches and warm-up join this replacement just as they join a volume selection change.
            initialization = RefreshVolumesAsync(token, rebuild: true, explicitRequest: true, fast: true);
            return initialization;
        }
    }
}
