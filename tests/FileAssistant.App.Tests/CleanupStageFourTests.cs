using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Features.Cleanup;

namespace FileAssistant.App.Tests;

public sealed class CleanupStageFourTests
{
    [Fact]
    public async Task Page_cancel_reaches_queue_and_keeps_failures_and_warnings_ahead_of_successes()
    {
        var jobs = new ProcessingJobsViewModel();
        var results = Enumerable.Range(0, 110).Select(i => new CleanupResult($"ok{i}", CleanupStatus.Succeeded, "ok", []))
            .Append(new("locked", CleanupStatus.Failed, "denied", [])).ToArray();
        CleanupViewModel vm = null!;
        bool cancelling = false;
        var service = new Simulated(_ =>
        {
            vm.Cancel();
            cancelling = vm.IsCancelling && jobs.Items[0].IsCancelling;
            return new() { Cancelled = true, Results = results, Warnings = ["warning"] };
        });
        vm = new CleanupViewModel(service, jobs);
        await vm.LoadSoftwareAsync();
        var job = Assert.Single(jobs.Items);
        Assert.True(cancelling);
        Assert.Equal("已取消", job.StateLabel);
        Assert.Equal("locked：denied", job.Details[0]);
        Assert.Equal("warning", job.Details[1]);
        Assert.Same(results, vm.Results);
    }

    [Fact]
    public async Task Unconfirmed_and_unrelated_candidates_are_review_only_and_cannot_enter_direct_removal()
    {
        var app = new InstalledSoftware("test", "Test", "Fixture", "1", @"C:\fixture", 100, "Unknown", false, true, "a")
            { CanDirectUninstall = true };
        var reg = new CleanupResidue("reg", ResidueKind.RegistryKey, "key", null, 5, "", "r", app.Id);
        var file = new CleanupResidue("file", ResidueKind.File, @"C:\sample", null, 5, "", "f", app.Id) { LogicalBytes = 25 };
        var weak = file with { Id = "weak", Confidence = 2, AutoCleanRegistry = true };
        var unrelated = file with { Id = "other", SoftwareId = "someone else" };
        var excluded = file with { Id = "shared" };
        var service = new Simulated(request => request.Operation switch
        {
            CleanupOperation.ListSoftware => new() { Software = [app] },
            CleanupOperation.PlanDirectUninstall => new() { DirectPlan = new(app.InstallLocation, null, reg),
                Residues = [file, weak, unrelated], UnconfirmedResidues = [excluded] },
            _ => new()
        });
        var vm = new CleanupViewModel(service, new());
        await vm.LoadSoftwareAsync();
        vm.SelectSoftware(app);
        await vm.PlanDirectUninstallAsync();
        Assert.Same(file, Assert.Single(vm.Residues));
        Assert.Equal(3, vm.UnconfirmedResidues.Length);
        foreach (var candidate in vm.UnconfirmedResidues) await vm.RunDirectUninstallAsync([candidate]);
        await vm.RemoveResidueAsync([file]);
        Assert.Equal(2, service.Requests.Count);
        await vm.RunDirectUninstallAsync([file]);
        Assert.Equal(CleanupOperation.RunDirectUninstall, service.Requests.Last().Operation);
        Assert.Equal(25, Assert.Single(service.Requests.Last().Residues).LogicalBytes);
    }

    [Fact]
    public async Task Rechecking_a_failed_target_replaces_prior_reboot_eligibility()
    {
        var path = @"C:\fixture\example";
        var other = @"C:\fixture\second";
        var blocked = true;
        var service = new Simulated(request => request.Operation == CleanupOperation.PlanFiles
            ? new() { Plan = new([], [new(path, blocked ? "文件被程序占用。" : "项目在执行前被替换或修改，未粉碎。")], DateTimeOffset.Now) }
            : new());
        var vm = new CleanupViewModel(service, new());
        vm.AddPaths([path, other]);
        await vm.PlanAsync();
        Assert.Equal(path, Assert.Single(vm.FailedFilePaths));
        await vm.ScheduleRebootDeleteAsync([other]);
        blocked = false;
        await vm.PlanAsync();
        Assert.Empty(vm.FailedFilePaths);
        await vm.ScheduleRebootDeleteAsync([path]);
        Assert.DoesNotContain(service.Requests, request => request.Operation == CleanupOperation.ScheduleRebootDelete);
    }

    private sealed class Simulated(Func<CleanupRequest, CleanupResponse> run) : ICleanupService
    {
        public List<CleanupRequest> Requests { get; } = [];
        public Task<CleanupResponse> RunAsync(CleanupRequest request, bool elevated, IProgress<CleanupProgress>? progress, CancellationToken token)
        {
            Requests.Add(request);
            return Task.FromResult(run(request));
        }
    }
}
