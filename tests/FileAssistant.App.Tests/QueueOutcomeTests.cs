using FileAssistant.App.Features.Tasks;

namespace FileAssistant.App.Tests;

public sealed class QueueOutcomeTests
{
    [Theory]
    [InlineData(true, false, true, "部分完成")]
    [InlineData(true, true, true, "已取消")]
    [InlineData(true, false, false, "失败")]
    [InlineData(false, false, true, "已完成")]
    public void OutcomeTracksActualWorkAndCancellation(bool interrupted, bool cancelled, bool succeeded, string label)
    {
        var jobs = new ProcessingJobsViewModel();
        var job = jobs.Start(() => { });
        job.Update(new(0, 0, "waiting"));
        Assert.True(jobs.HasIndeterminateJobs);
        job.Update(new(1, 2, "progress"));
        Assert.False(jobs.HasIndeterminateJobs);
        job.Complete("completed", ["item"], interrupted, cancelled: cancelled, hasSuccess: succeeded);
        Assert.Equal(label, job.StateLabel);
        Assert.Equal(interrupted, jobs.HasInterruptedInRun);
        Assert.True(jobs.IsIdle);
    }
}
