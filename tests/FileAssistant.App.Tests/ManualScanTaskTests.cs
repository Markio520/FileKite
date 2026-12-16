using FileAssistant.App.Features.SpaceAnalysis;
using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.App.Tests;

public sealed class ManualScanTaskTests
{
    [Fact]
    public void Unknown_scan_totals_hide_percentage_without_distorting_or_delaying_other_batches()
    {
        var jobs = new ProcessingJobsViewModel();
        var notices = new List<BatchCompletion>();
        jobs.BatchCompleted += (_, notice) => notices.Add(notice);
        var scan = jobs.Start(() => { }, "文件查重", batch: false, page: "duplicates");
        scan.ReportScan("枚举");
        Assert.True(jobs.HasIndeterminateJobs);
        Assert.Empty(jobs.CompactPercent);
        Assert.Equal(0, jobs.OverallProgress);

        var copy = jobs.Start(() => { }, "复制", page: "organize");
        copy.Update(new(1, 4, "a.txt"));
        Assert.Equal(25, jobs.OverallProgress);
        Assert.Empty(jobs.CompactPercent);
        scan.ReportScan("复核", 3, 4);
        Assert.False(jobs.HasIndeterminateJobs);
        Assert.Equal("50%", jobs.CompactPercent);
        scan.ReportScan("刷新");
        Assert.Equal(25, jobs.OverallProgress);
        copy.Complete("ok", [], false);
        Assert.Contains(copy.Name, Assert.Single(notices).Summary);
        Assert.Equal(0, jobs.OverallProgress);
        scan.Fail("denied");
        Assert.Single(notices);
        Assert.False(jobs.HasIndeterminateJobs);
        Assert.True(jobs.HasInterruptedInRun);
    }

    [Fact]
    public void Late_scan_callbacks_cannot_replace_cancellation_or_change_a_new_run()
    {
        var jobs = new ProcessingJobsViewModel();
        var scan = jobs.Start(() => { }, batch: false, page: "space");
        scan.ReportScan("checking", 1, 2);
        scan.CancelCommand.Execute(null);
        scan.ReportScan("late", 2, 2);
        Assert.True(scan.IsCancelling);
        Assert.Equal(50, scan.Progress);
        scan.Cancelled("stopped");
        var next = jobs.Start(() => { }, batch: false, page: "space");
        scan.ReportScan("late");
        scan.Complete("ok", [], false);
        Assert.False(scan.IsCancelling);
        Assert.False(scan.IsIndeterminate);
        Assert.False(scan.CancelCommand.CanExecute(null));
        Assert.Equal("stopped", scan.Status);
        Assert.True(scan.IsCompletedInterrupted);
        Assert.Same(next, Assert.Single(jobs.Items, item => item.IsRunning));
        Assert.False(jobs.HasInterruptedInRun);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Partial_recycle_preserves_receipt_and_only_queues_verified_survivors(bool refreshFails)
    {
        var jobs = new ProcessingJobsViewModel();
        var files = new SampleFiles(refreshFails);
        var model = new SpaceAnalysisViewModel(files, files, files, @"Q:\Program") { JobQueue = jobs };
        await model.ScanAsync(@"D:\sample");
        model.AddToPending([1, 2]);
        await model.RecycleAsync();
        Assert.Equal(2, jobs.Items.Count);
        var recycle = jobs.Items[0];
        Assert.Equal("space", recycle.Page);
        Assert.Equal("部分完成", recycle.StateLabel);
        Assert.True(recycle.IsInterrupted);
        Assert.Contains("1 / 2", recycle.Status);
        Assert.Equal(2, model.RecycleReport!.Items.Count);
        Assert.Contains(recycle.Details, detail => detail.Contains("locked.txt") && detail.Contains("denied"));
        if (refreshFails)
        {
            Assert.Contains(recycle.Details, detail => detail.Contains("refresh failed"));
            Assert.Null(model.Snapshot);
            Assert.Empty(model.Pending);
        }
        else
        {
            Assert.Single(recycle.Details);
            Assert.Equal(1, Assert.Single(model.Pending));
            Assert.Equal("locked.txt", model.Snapshot!.Entries[1].Name);
        }
        await model.StopAsync();
    }

    private sealed class SampleFiles(bool refreshFails) : ISpaceScanner, ISpaceRecycler, IFileInteraction
    {
        private bool recycled;
        public IReadOnlyList<SpaceDrive> GetDrives() => [];
        public Task<SpaceSnapshot> ScanAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token)
        {
            if (recycled && refreshFails) throw new IOException("refresh failed");
            var entries = new List<SpaceEntry> { new(root, -1, new(new(1, 1, 0), 1, 1, FileAttributes.Directory, 1), 0, 0, 0) };
            if (!recycled) entries.Add(new("ok.txt", 0, new(new(1, 2, 0), 1, 1, FileAttributes.Normal, 1), 1, 1, 1));
            entries.Add(new("locked.txt", 0, new(new(1, 3, 0), 1, 1, FileAttributes.Normal, 1), 1, 1, 1));
            return Task.FromResult(new SpaceSnapshot(root, entries, entries.Count - 1, 1, null,
                new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false));
        }
        public Task<SpaceRecycleReport> RecycleAsync(SpaceSnapshot snapshot, IReadOnlyList<int> selected,
            IProgress<SpaceRecycleProgress>? progress, CancellationToken token)
        {
            recycled = true;
            return Task.FromResult(new SpaceRecycleReport([
                new(snapshot.PathOf(1), SpaceRecycleStatus.Recycled, "ok", 1),
                new(snapshot.PathOf(2), SpaceRecycleStatus.Failed, "denied", 0)], null, null));
        }
        public void OpenRecycleBin() => throw new NotSupportedException();
        public void Open(SearchFile file) => throw new NotSupportedException();
        public void Reveal(SearchFile file) => throw new NotSupportedException();
        public void CopyText(string text) => throw new NotSupportedException();
    }
}
