using FileAssistant.App.Features.Locksmith;
using FileAssistant.App.Features.SpaceAnalysis;
using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.App.Tests;

public sealed class FileSafetyWorkflowTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CloseLocksRetainsElevationForAllBatchesAndFullRecheck(bool elevated, bool terminate)
    {
        var owners = Enumerable.Range(1, 101).Select(i => new CleanupLock(i, i, "test", "", true)).ToArray();
        var calls = 0;
        bool rechecked = false;
        await LocksmithActions.CloseAndRecheckAsync(["fixture"], owners, terminate, elevated, (request, admin) =>
        {
            Assert.Equal(elevated, admin);
            Assert.Equal(CleanupOperation.CloseLocks, request.Operation);
            Assert.Equal(terminate, request.Terminate);
            Assert.Equal(++calls == 1 ? 100 : 1, request.Locks.Length);
            return Task.FromResult(new CleanupResponse { Results = [new("fixture", CleanupStatus.Failed, "locked", [])] });
        }, (admin, feedback, quick) =>
        {
            Assert.Equal(2, calls);
            Assert.Equal(elevated, admin);
            Assert.False(quick);
            Assert.Equal("fixture · locked", feedback);
            rechecked = true;
            return Task.CompletedTask;
        });
        Assert.True(rechecked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueuedMigrationCanBeCancelledWithoutStartingEngine(bool fromQueue)
    {
        var jobs = new ProcessingJobsViewModel();
        using var occupied = await jobs.Slots.EnterAsync(default);
        var migration = new MigrationJob(jobs, "restore", "waiting");
        bool ran = false;
        var result = migration.RunAsync(_ =>
        {
            ran = true;
            return Task.FromResult(new FolderMigrationResult(true, false, "done"));
        }, "cancelled");
        var job = Assert.Single(jobs.Items);
        Assert.True(job.IsRunning);
        Assert.True(job.IsIndeterminate);
        Assert.Equal("space", job.Page);
        if (fromQueue) job.Cancel(); else migration.Cancel();
        Assert.Equal("cancelled", (await result).Message);
        Assert.False(ran);
        Assert.True(job.IsInterrupted);
        Assert.True(jobs.IsIdle);
    }

    [Fact]
    public async Task ShutdownWaitsForMigrationRollbackAfterCancellation()
    {
        var jobs = new ProcessingJobsViewModel();
        var migration = new MigrationJob(jobs, "restore", "waiting");
        var rollback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = migration.RunAsync(async token =>
        {
            await rollback.Task;
            token.ThrowIfCancellationRequested();
            return new(true, false, "done");
        }, "cancelled");
        var job = Assert.Single(jobs.Items);
        Assert.True(job.RequiresShutdownWait);
        var stop = job.CancelAndWaitAsync();
        Assert.False(stop.IsCompleted);
        rollback.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False((await operation).Succeeded);
        Assert.True(jobs.IsIdle);
    }

    [Fact]
    public async Task FailedMigrationReleasesQueueForNextOperation()
    {
        var jobs = new ProcessingJobsViewModel();
        var migration = new MigrationJob(jobs, "move", "waiting");
        var result = await migration.RunAsync(_ => throw new IOException("io"), "cancelled");
        Assert.False(result.Succeeded);
        Assert.True(Assert.Single(jobs.Items).IsInterrupted);
        var next = new MigrationJob(jobs, "restore", "waiting");
        var restored = await next.RunAsync(_ => Task.FromResult(new FolderMigrationResult(true, false, "done")), "cancelled");
        Assert.True(restored.Succeeded);
        Assert.True(jobs.IsIdle);
    }
}
