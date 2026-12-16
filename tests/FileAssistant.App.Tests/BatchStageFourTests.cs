using FileAssistant.App.Features.Convert;
using FileAssistant.App.Features.CreateOrRename;
using FileAssistant.App.Features.Outputs;
using FileAssistant.App.Features.Tasks;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.CreateOrRename;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.App.Tests;

public sealed class BatchStageFourTests
{
    [Fact]
    public void Naming_page_and_queue_cancel_the_same_operation_only_once()
    {
        var jobs = new ProcessingJobsViewModel();
        var vm = new NamingViewModel(null!, new(null, WorkspaceInputPurpose.Rename), new(new Shell()), jobs);
        int cancellations = 0;
        var job = jobs.Start(() => cancellations++, page: "naming");
        vm.ActiveJob = job;
        vm.IsBusy = true;
        vm.CancelCommand.Execute(null);
        Assert.True(job.IsCancelling);
        Assert.False(job.CancelCommand.CanExecute(null));
        job.CancelCommand.Execute(null);
        Assert.Equal(1, cancellations);
        job.Cancelled("stopped");
        Assert.Equal("已取消", job.StateLabel);
    }

    [Fact]
    public void Progress_estimates_require_real_samples_and_stall_while_paused()
    {
        var progress = new ProcessingProgress(2, 10, "x");
        Assert.DoesNotContain("预计剩余", ProcessingJob.FormatRate(progress, 0.25));
        Assert.DoesNotContain("预计剩余", ProcessingJob.FormatRate(progress with { Completed = 1 }, 20));
        Assert.Contains("00:00:12", ProcessingJob.FormatRate(progress, 3));
        Assert.Contains("00:00:08", ProcessingJob.FormatRate(new(0, 1, "x", 20, 100, 10), 3));
        var cancelled = 0;
        var job = new ProcessingJob(1, "copy", () => cancelled++);
        job.Update(progress);
        job.IsPaused = true;
        job.Update(new(9, 10, "queued"));
        Assert.Equal(20, job.Progress);
        job.CancelCommand.Execute(null);
        job.CancelCommand.Execute(null);
        job.Update(progress);
        Assert.Equal(1, cancelled);
        Assert.Equal("正在取消…", job.Status);
        job.Cancelled("stopped");
        Assert.Equal("已取消", job.StateLabel);
    }

    [Fact]
    public void Active_tasks_survive_history_limit_and_details_are_bounded()
    {
        var jobs = new ProcessingJobsViewModel();
        var active = jobs.Start(() => { }, page: "naming");
        for (var i = 0; i < 75; i++) jobs.Start(() => { }).Complete("ok", Enumerable.Repeat("name", 500), false);
        Assert.Equal(50, jobs.FinishedCount);
        Assert.Equal(101, jobs.Items[0].Details.Count);
        Assert.Same(active, Assert.Single(jobs.Items, x => x.IsRunning));
        Assert.Equal("naming", active.Page);
        active.Fail("denied");
        Assert.Equal("失败", active.StateLabel);
        Assert.True(jobs.HasInterruptedInRun);
        jobs.Start(() => { }).Complete("ok", [], false);
        Assert.False(jobs.HasInterruptedInRun);
    }

    [Fact]
    public void Name_review_distinguishes_conflicts_invalid_and_changed_without_changing_plan()
    {
        var vm = new NamingViewModel(null!, new(null, WorkspaceInputPurpose.Rename), new(new Shell()), new());
        var plan = NamingPlanner.Create(new(NamingMode.Create, [], new(), Destination: @"C:\out", Names: "one\none\n?\ntwo"), _ => false, null);
        vm.Plan = plan;
        vm.ReviewFilter = 1;
        Assert.Single(vm.ReviewRows);
        vm.ReviewFilter = 2;
        Assert.Equal(2, vm.ReviewRows.Count);
        vm.ReviewFilter = 3;
        Assert.Equal(2, vm.ReviewRows.Count);
        Assert.Same(plan, vm.Plan);
        var row = new NamingPreviewRow("foo🌟.jpg", "foo📁.jpg", "", "", SourcePath: "a") { HasChange = true };
        Assert.Equal("− 🌟  + 📁", row.Difference);
    }

    [Fact]
    public async Task Conversion_retry_keeps_success_and_skips_and_preserves_page_and_stamp()
    {
        var service = new Converter();
        var input = new WorkspaceViewModel(null, WorkspaceInputPurpose.Conversion);
        var shell = new Shell();
        var outputs = new OutputsViewModel(shell);
        var vm = new ConversionViewModel(service, input, outputs, new());
        input.AddSearchFiles([new(@"C:\data\pages.pdf", false, 123, null)]);
        await vm.BuildPlanCommand.ExecuteAsync(null);
        var failed = vm.Plan!.Items[1];
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("部分完成", vm.ActiveJob!.StateLabel);
        Assert.True(vm.ActiveJob.IsInterrupted);
        Assert.True(vm.CanRetry);
        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Same(failed, Assert.Single(service.Last!.Items));
        Assert.False(vm.CanRetry);
        Assert.Equal(1, vm.Report!.SkippedCount);
        Assert.Equal(2, vm.Report.Outputs.Count);
        Assert.Equal(2, outputs.TotalCount);
        Assert.Equal(2, outputs.Tasks.Count);
        vm.RevealOutputCommand.Execute(null);
        Assert.Equal(@"C:\out\0.png", shell.Located);
    }

    private sealed class Shell : IFileInteraction
    {
        public string? Located { get; private set; }
        public void Open(SearchFile file) { }
        public void Reveal(SearchFile file) => Located = file.FullPath;
        public void CopyText(string text) { }
    }

    private sealed class Converter : IFileProcessingService
    {
        public IReadOnlyList<ProcessingEngineInfo> Engines => [];
        public ConversionPlan? Last { get; private set; }
        public Task<PreviewResult> PreviewAsync(string path, int edge, CancellationToken token) => throw new NotSupportedException();
        public Task<ConversionPlan> CreatePlanAsync(ConversionRequest request, CancellationToken token) =>
            Task.FromResult(new ConversionPlan(request, Enumerable.Range(0, 3).Select(index =>
                new ConversionPlanItem([new(request.Paths[0], 123, 456, 3) { Identity = "stamp" }], $@"C:\out\{index}.png", index)).ToArray()));
        public Task<ConversionReport> ConvertAsync(ConversionPlan plan, IProgress<ProcessingProgress>? progress, CancellationToken token)
        {
            Last = plan;
            return Task.FromResult(new ConversionReport(plan.Items.Select((item, i) => new ConversionItemResult(item,
                i == 0 ? new(item.OutputPath!, 1, DateTimeOffset.Now, plan.Request.Paths) : null, "result") { Skipped = i == 2 }).ToArray(), false));
        }
    }
}
