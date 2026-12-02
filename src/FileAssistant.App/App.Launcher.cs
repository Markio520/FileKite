using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.Infrastructure.Windows;
using FileAssistant.Infrastructure.Persistence;

namespace FileAssistant.App;

public partial class App
{
    private LauncherWindow? launcher;
    private CancellationTokenSource? launcherTrimCts;

    private void ToggleLauncher()
    {
        if (launcher?.AppWindow.IsVisible == true) { launcher.HideSearch(); return; }
        CancelLauncherTrim();
        CancelBackgroundTrim();
        if (launcher is null)
        {
            var search = new LauncherSearch(indexRuntime!, new JsonSettingsStore(Path.Combine(ProfileDirectory, "launcher-history.json")), LauncherShortcuts.Read);
            launcher = new(search);
            launcher.Released += OnLauncherReleased;
        }
        launcher.ShowSearch();
    }

    private void CancelLauncherTrim()
    {
        launcherTrimCts?.Cancel();
        launcherTrimCts?.Dispose();
        launcherTrimCts = null;
    }

    private void OnLauncherReleased()
    {
        launcher = null;
        if (closing) return;
        CancelLauncherTrim();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        launcherTrimCts = cts;
        _ = Bootstrap.MemoryReclaimer.TrimSettledAsync(
            () => !closing && launcher is null,
            cts.Token,
            compactLoh: true,
            450, 1500);
    }

    internal void ReleaseIdleLauncher()
    {
        if (launcher is { AppWindow.IsVisible: false })
            launcher.Release();
    }

    internal static async Task<string> StageFromLauncherAsync(string path)
    {
        await ((App)Current).collectionsLoading;
        return (await Workspace.QueueImportPathsAsync([path], InputStopping)).Summary;
    }
}
