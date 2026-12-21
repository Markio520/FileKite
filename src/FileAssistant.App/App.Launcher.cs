using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Infrastructure.Windows;
using FileAssistant.Infrastructure.Persistence;

namespace FileAssistant.App;

public partial class App
{
    private LauncherWindow? launcher;
    private LauncherSearch? launcherSearch;
    private string LauncherHistory => Path.Combine(ProfileDirectory, "launcher-history.json");
    private LauncherSearch LauncherCatalogService => launcherSearch ??= new(indexRuntime!, new JsonSettingsStore(LauncherHistory), LauncherShortcuts.Read);
    private Task launcherPathUpdate = Task.CompletedTask;
    private Task inlineRename = Task.CompletedTask;

    internal static void PresetPathsChanged(IReadOnlyList<PathChange> changes) =>
        ((App)Current).SynchronizePathChanges(null, changes);

    private void SynchronizePathChanges(object? sender, IReadOnlyList<PathChange> changes)
    {
        if (changes.Count == 0) return;
        foreach (var input in new[] { Workspace, CopyInput, conversionInput, namingInput }) input.ApplyPathChanges(changes);
        Outputs.ApplyPathChanges(changes);
        Search.FilePathsChanged(changes);
        UpdateLauncherPaths(changes, []);
        LoadedCleanup?.ApplyPathChanges(changes);
        if (!closing) _ = LoadedSpace?.ApplyPathChangesAsync(changes);
    }

    private void UpdateLauncherPaths(IReadOnlyList<PathChange> changes, IReadOnlyList<string> removed)
    {
        if (launcherSearch == null && !File.Exists(LauncherHistory)) return;
        launcher?.InvalidatePaths();
        launcherPathUpdate = UpdateAsync(launcherPathUpdate);
        async Task UpdateAsync(Task previous)
        {
            await previous;
            try { await LauncherCatalogService.ApplyPathChangesAsync(changes, removed); }
            catch (Exception e) { ReportFailure(e); }
            finally { if (!closing) launcher?.RefreshPaths(); }
        }
    }

    internal async Task RenameFromLauncherAsync(string path, string name)
    {
        if (closing || !inlineRename.IsCompleted) throw new InvalidOperationException(Features.Settings.InterfaceText.Get("正在改名，请稍候。", "A rename is in progress."));
        var running = inlineRename = ExecuteAsync();
        try { await running; }
        finally { if (inlineRename == running) inlineRename = Task.CompletedTask; }

        async Task ExecuteAsync()
        {
            await collectionsLoading;
            var plan = await NamingService.PlanInlineRenameAsync(path, name, InputStopping);
            if (plan.ReadyCount != 1) throw new IOException(plan.Items[0].Message);
            using var slot = await Jobs.Slots.EnterAsync(InputStopping);
            var report = await NamingService.ExecuteAsync(plan, null, InputStopping);
            SynchronizePathChanges(this, report.Changes);
            if (LoadedNaming is { } model && model.RefreshRecoveriesCommand.CanExecute(null))
                await model.RefreshRecoveriesCommand.ExecuteAsync(null);
            if (report.Items[0].Outcome != NamingOutcome.Success) throw new IOException(report.Items[0].Message);
        }
    }


    private void ToggleLauncher()
    {
        if (launcher?.AppWindow.IsVisible == true) { launcher.HideSearch(); return; }
        CancelBackgroundTrim();
        if (launcher is null)
        {
            launcher = new(LauncherCatalogService);
            launcher.Released += OnLauncherReleased;
        }
        launcher.ShowSearch();
    }

    private void OnLauncherReleased()
    {
        launcher = null;
        _ = ScheduleBackgroundTrimAsync(1800);
    }

    internal void ReleaseIdleLauncher()
    {
        if (launcher is { AppWindow.IsVisible: false })
            launcher.Release();
    }

    internal static async Task<Core.Features.FileInput.FileImportReport> StageFromLauncherAsync(string path)
    {
        await ((App)Current).collectionsLoading;
        return await Workspace.QueueImportPathsAsync([path], InputStopping);
    }

    internal static string StageFeedback(Core.Features.FileInput.FileImportReport report)
    {
        if (report.Added > 0) return Features.Settings.InterfaceText.Get("已加入暂存区 ✓", "Added to Staging ✓");
        if (report.Duplicates > 0) return Features.Settings.InterfaceText.Get("暂存区已有此项", "Already in Staging");
        return report.Notice is { } message ? Controls.WorkspaceLocalization.Translate(message)
            : Features.Settings.InterfaceText.Get("未能加入，请检查路径和权限", "Could not add item. Check its path and permissions.");
    }
}
