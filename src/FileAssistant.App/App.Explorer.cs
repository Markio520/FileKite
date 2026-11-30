using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.App;

public partial class App
{
    private Task activationDispatch = Task.CompletedTask;

    private Task DispatchExplorerAsync(ExplorerActivation request)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                if (closing) return;
                await collectionsLoading;
                if (closing) return;
                if (request.Action == ExplorerAction.Default) await ActivatePathsAsync(request.Paths);
                else if (((MainWindow)Window).WorkspacePage is { } page)
                {
                    RestoreMain();
                    await page.ImportExplorerAsync(request);
                }
            }
            catch (Exception error) { ReportFailure(error); }
            finally { completion.TrySetResult(); }
        })) completion.TrySetResult();
        return completion.Task;
    }

    private static void SetExplorerMenu(bool enabled) =>
        ExplorerMenuRegistration.Apply(enabled, Environment.ProcessPath!, Core.AppProfile.OverrideDirectory);
}
