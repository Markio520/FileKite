using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.App.Features.SpaceAnalysis;

internal sealed class MigrationJob
{
    private readonly ProcessingJobsViewModel jobs;
    private readonly ProcessingJob job;
    private readonly CancellationTokenSource source = new();

    public MigrationJob(ProcessingJobsViewModel jobs, string title, string waiting)
    {
        this.jobs = jobs;
        job = jobs.Start(source.Cancel, title, batch: false, page: "space");
        job.RequiresShutdownWait = true;
        job.ReportScan(waiting);
    }

    public void Cancel() => job.Cancel();

    public void Report(string stage, FolderMigrationProgress progress)
    {
        if (progress.Stage == FolderMigrationStage.Switching) job.ReportScan(stage);
        else if (progress.TotalBytes > 0)
            job.ReportScan(stage, (int)Math.Clamp(100.0 * progress.CompletedBytes / progress.TotalBytes, 0, 100), 100);
        else job.ReportScan(stage, progress.CompletedFiles, progress.TotalFiles);
    }

    public async Task<FolderMigrationResult> RunAsync(Func<CancellationToken, Task<FolderMigrationResult>> execute, string cancelled)
    {
        try
        {
            using var lease = await jobs.Slots.EnterExclusiveAsync(source.Token);
            source.Token.ThrowIfCancellationRequested();
            var result = await execute(source.Token);
            job.Complete(result.Message, result.Warnings ?? [], !result.Succeeded,
                cancelled: !result.Succeeded && source.IsCancellationRequested);
            return result;
        }
        catch (OperationCanceledException)
        {
            job.Cancelled(cancelled);
            return new(false, false, cancelled);
        }
        catch (Exception error)
        {
            job.Fail(error.Message);
            return new(false, false, error.Message);
        }
        finally { source.Dispose(); }
    }
}
