using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.App;

public partial class App
{
    private readonly HashSet<Features.Locksmith.LocksmithWindow> locksmithWindows = [];
    private Task activationDispatch = Task.CompletedTask;

    private Task DispatchExplorerAsync(ExplorerActivation request)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                if (closing) return;
                if (request.Action == ExplorerAction.Unlock)
                {
                    var window = new Features.Locksmith.LocksmithWindow(request.Paths, FileLockService);
                    locksmithWindows.Add(window);
                    window.Closed += (_, _) =>
                    {
                        locksmithWindows.Remove(window);
                        if (locksmithWindows.Count == 0) _ = ScheduleBackgroundTrimAsync(1200);
                    };
                    window.Activate();
                    return;
                }
                await collectionsLoading;
                if (closing) return;
                if (request.Action == ExplorerAction.Default) await ActivatePathsAsync(request.Paths);
                else
                {
                    var page = RestoreMain();
                    await page.WaitUntilLoadedAsync(inputLifetime.Token);
                    await page.ImportExplorerAsync(request);
                }
            }
            catch (OperationCanceledException) when (closing) { }
            catch (Exception error) { ReportFailure(error); }
            finally { completion.TrySetResult(); }
        })) completion.TrySetResult();
        return completion.Task;
    }

    private static void SetExplorerMenu(AppSettings settings) =>
        ExplorerMenuRegistration.Apply(settings.ExplorerMenu, Environment.ProcessPath!, Core.AppProfile.OverrideDirectory, settings.ExplorerItems,
            (zh, en) => Features.Settings.InterfaceText.Get(zh, en, settings.Language));
}
