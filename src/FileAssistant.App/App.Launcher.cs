using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.Infrastructure.Windows;
using FileAssistant.Infrastructure.Persistence;

namespace FileAssistant.App;

public partial class App
{
    private LauncherWindow? launcher;

    private void ToggleLauncher()
    {
        if (launcher?.AppWindow.IsVisible == true) { launcher.HideSearch(); return; }
        if (launcher is null)
        {
            var search = new LauncherSearch(indexRuntime!, new JsonSettingsStore(Path.Combine(ProfileDirectory, "launcher-history.json")), LauncherShortcuts.Read);
            launcher = new(search);
            launcher.Released += () => launcher = null;
        }
        launcher.ShowSearch();
    }

    internal static async Task<string> StageFromLauncherAsync(string path)
    {
        await ((App)Current).collectionsLoading;
        return (await Workspace.QueueImportPathsAsync([path], InputStopping)).Summary;
    }
}
