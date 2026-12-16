using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Features.Cleanup;

namespace FileAssistant.App.Tests;

public sealed class CleanupWorkflowTests
{
    [Theory]
    [InlineData(@"C:\fixture\file.txt", @"C:\", true)]
    [InlineData(@"C:\fixture-other\file.txt", @"C:\fixture", false)]
    [InlineData(@"C:\fixture\file.txt", @"C:\fixture", true)]
    public void SpaceCleanupRefreshMatchesVolumeRootsWithoutMatchingSimilarNames(string path, string root, bool expected) =>
        Assert.Equal(expected, FileAssistant.App.Features.SpaceAnalysis.SpaceAnalysisViewModel.IsWithin(path, root));

    private sealed class FakeService : ICleanupService
    {
        public Func<CleanupRequest, CancellationToken, Task<CleanupResponse>> Handle { get; set; } = (_, _) => Task.FromResult(new CleanupResponse());
        public List<CleanupRequest> Calls { get; } = [];
        public bool LastElevated { get; private set; }
        public Task<CleanupResponse> RunAsync(CleanupRequest request, bool elevated, IProgress<CleanupProgress>? progress, CancellationToken token)
        { Calls.Add(request); LastElevated = elevated; return Handle(request, token); }
    }
    private static CleanupPlan Plan(string path) => new([new(path, [])], [], DateTimeOffset.UtcNow);

    [Fact]
    public void SoftwareSortKeepsUnknownSizesLast()
    {
        var app = new InstalledSoftware("a", "Alpha", "", "", "", 2, "Fixture", false, true, "hash");
        var apps = new[] { app, app with { Name = "Beta", EstimatedBytes = 0 }, app with { Name = "Gamma", EstimatedBytes = 8 } };
        Assert.Equal(["Gamma", "Alpha", "Beta"], CleanupViewModel.SortSoftware(apps, true, true).Select(x => x.Name));
        Assert.Equal(["Alpha", "Gamma", "Beta"], CleanupViewModel.SortSoftware(apps, true, false).Select(x => x.Name));
        Assert.Equal(["Gamma", "Beta", "Alpha"], CleanupViewModel.SortSoftware(apps, false, true).Select(x => x.Name));
    }

    [Fact]
    public async Task FailedResiduesCheckOnlyFailedFileOwnersAndUseTypedProgress()
    {
        var app = new InstalledSoftware("fixture", "Fixture", "", "", "", 5, "Fixture", false, true, "hash");
        var file = new CleanupResidue("file", ResidueKind.File, @"D:\locked.txt", null, 5, "fixture", "hash", app.Id);
        var key = file with { Id = "reg", Path = @"HKEY_CURRENT_USER\Fixture", Kind = ResidueKind.RegistryKey };
        var owner = new CleanupLock(12, 10, "fixture", "", true);
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation switch
        {
            CleanupOperation.ScanResidue => new CleanupResponse { Residues = [file, key] },
            CleanupOperation.RemoveResidue => new CleanupResponse { Results =
                [new(file.Path, CleanupStatus.Failed, "locked", [], file.Id), new(key.Path, CleanupStatus.Failed, "denied", [], key.Id)] },
            CleanupOperation.FindLocks => new CleanupResponse { Locks = [owner] },
            _ => new CleanupResponse()
        }) };
        var vm = new CleanupViewModel(service, new());
        var states = new HashSet<UninstallStep>();
        vm.Changed += (_, _) => states.Add(vm.CurrentUninstallStep);
        vm.SelectSoftware(app);
        await vm.ScanResidueAsync();
        Assert.Contains(UninstallStep.Residue, states);
        Assert.Equal(UninstallStep.Completed, vm.CurrentUninstallStep);
        await vm.RemoveResidueAsync([file, key]);
        Assert.Equal(CleanupOperation.FindLocks, service.Calls[^1].Operation);
        Assert.Equal(file.Path, Assert.Single(service.Calls[^1].Paths));
        Assert.Equal(owner, Assert.Single(vm.Locks));
        Assert.Equal(2, vm.Residues.Length);
    }

    [Fact]
    public void OversizeDropStopsAfterTheFirstExcessUniqueTargetAndPreservesTheList()
    {
        var model = new CleanupViewModel(new FakeService(), new());
        model.AddPaths(["kept"]);
        IEnumerable<string> Paths()
        {
            for (int i = 0; i < 500; i++) yield return "target-" + i;
            throw new InvalidOperationException("The entire dropped batch was enumerated.");
        }
        model.AddPaths(Paths());
        Assert.Equal(new[] { "kept" }, model.Paths);
        Assert.Contains("500", model.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwitchingModesRefreshesTheActionMessageWithoutLosingInputs(bool isProtected)
    {
        var software = new InstalledSoftware("fixture", "Fixture", "Publisher", "1", @"C:\fixture-app", 5,
            "Fixture", isProtected, !isProtected, "hash");
        var model = new CleanupViewModel(new FakeService(), new());
        model.AddPaths([@"C:\chosen", @"C:\hidden"]);
        model.SetOptions(CleanupMethod.Permanent, false);
        model.SetMode(false);
        model.SelectSoftware(software);
        Assert.Contains("卸载", model.Message);

        model.SetMode(true);
        Assert.DoesNotContain("卸载", model.Message);
        Assert.Equal(new[] { @"C:\chosen", @"C:\hidden" }, model.Paths);
        Assert.Equal(CleanupMethod.Permanent, model.Method);
        Assert.Same(software, model.SelectedSoftware);

        model.SetMode(false);
        Assert.Contains(isProtected ? "受保护" : "官方卸载方式", model.Message);
        Assert.Equal(2, model.Paths.Length);
    }

    [Fact] public async Task Selected_or_filtered_scope_does_not_delete_other_queued_targets()
    {
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation == CleanupOperation.PlanFiles
            ? new CleanupResponse { Plan = Plan(request.Paths.Single()) }
            : new CleanupResponse { Results = [new(@"C:\chosen", CleanupStatus.Succeeded, "done", [@"C:\chosen"])] }) };
        var model = new CleanupViewModel(service, new()); model.AddPaths([@"C:\chosen", @"C:\hidden"]);
        await model.PlanAsync([@"C:\chosen", @"C:\not-in-queue"]);
        Assert.Equal(@"C:\chosen", service.Calls[0].Paths.Single());
        await model.RunFilesAsync(); Assert.Equal(@"C:\hidden", model.Paths.Single());
        await model.PlanAsync([]); Assert.Null(model.Plan); Assert.Equal(2, service.Calls.Count);
    }

    [Fact] public async Task FailureAutomaticallyFindsLocksWithoutLosingDeletionResults()
    {
        var held = new CleanupLock(42, 1, "Fixture", @"C:\fixture.exe", true);
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation switch
        {
            CleanupOperation.PlanFiles => new() { Plan = Plan(@"C:\sample") },
            CleanupOperation.RunFiles => new() { Results = [new(@"C:\sample", CleanupStatus.Failed, "locked", [])] },
            _ => new CleanupResponse { Locks = [held] }
        }) };
        var model = new CleanupViewModel(service, new()); model.AddPaths([@"C:\sample"]);
        await model.PlanAsync(); Assert.Single(service.Calls); await model.RunFilesAsync();
        Assert.Equal(CleanupOperation.FindLocks, service.Calls[^1].Operation);
        Assert.Equal(CleanupStatus.Failed, Assert.Single(model.Results).Status); Assert.Equal(held, Assert.Single(model.Locks)); Assert.Single(model.Paths);
    }

    [Fact] public async Task SuccessfulDeletionNeedsNoLockScanAndLeavesNoTargetsToRetry()
    {
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation == CleanupOperation.PlanFiles
            ? new CleanupResponse { Plan = Plan(@"C:\sample") } : new CleanupResponse { Results = [new(@"C:\sample", CleanupStatus.Succeeded, "done", [@"C:\sample"])] }) };
        var model = new CleanupViewModel(service, new()); model.AddPaths([@"C:\sample", @"C:\sample\child"]);
        await model.PlanAsync(); await model.RunFilesAsync(); Assert.Equal(2, service.Calls.Count); Assert.Empty(model.Paths);
    }

    [Fact] public async Task FailedPreparationClearsAnyEarlierExecutablePlan()
    {
        var service = new FakeService { Handle = (_, _) => Task.FromResult(new CleanupResponse { Plan = Plan(@"C:\sample") }) };
        var model = new CleanupViewModel(service, new()); model.AddPaths([@"C:\sample"]); await model.PlanAsync();
        service.Handle = (_, _) => Task.FromResult(new CleanupResponse { Error = "fixture error" });
        await model.PlanAsync(); Assert.False(model.CanRunFiles); Assert.Null(model.Plan);
    }

    [Fact] public async Task AddedPathsAndChangedOptionsInvalidateExecutablePlan()
    {
        var service = new FakeService { Handle = (request, _) => Task.FromResult(new CleanupResponse { Plan = Plan(request.Paths[0]) }) };
        var model = new CleanupViewModel(service, new()); model.AddPaths([@"C:\sample"]);
        await model.PlanAsync(); Assert.True(model.CanRunFiles);
        model.AddPaths([@"C:\more"]); Assert.False(model.CanRunFiles);
        await model.PlanAsync(); model.SetOptions(CleanupMethod.Permanent, true); Assert.False(model.CanRunFiles);
        await model.RunFilesAsync(); Assert.Equal(2, service.Calls.Count);
    }

    [Fact] public async Task PartialDeletionInvalidatesOnlyReportedPathsAndRequiresNewPlan()
    {
        var jobs = new ProcessingJobsViewModel(); var service = new FakeService(); var model = new CleanupViewModel(service, jobs);
        service.Handle = (request, _) => Task.FromResult(request.Operation == CleanupOperation.PlanFiles ? new CleanupResponse { Plan = Plan(@"C:\sample") } :
            new CleanupResponse { Results = [new(@"C:\sample", CleanupStatus.Partial, "locked", [@"C:\sample\removed.txt"])] });
        IReadOnlyList<string>? removed = null; model.FilesRemoved += (_, paths) => removed = paths;
        model.AddPaths([@"C:\sample"]); await model.PlanAsync(); await model.RunFilesAsync();
        Assert.Equal(new[] { @"C:\sample\removed.txt" }, removed); Assert.False(model.CanRunFiles); Assert.False(jobs.HasRunningJobs);
        Assert.Single(model.Results); Assert.Equal(CleanupStatus.Partial, model.Results[0].Status);
    }

    [Fact] public async Task BusyWorkCannotChangeSelectionAndCancellationKeepsPartialResults()
    {
        var service = new FakeService(); var model = new CleanupViewModel(service, new());
        model.AddPaths([@"C:\sample"]); service.Handle = (_, _) => Task.FromResult(new CleanupResponse { Plan = Plan(@"C:\sample") }); await model.PlanAsync();
        service.Handle = async (_, token) => { try { await Task.Delay(Timeout.Infinite, token); } catch (OperationCanceledException) { } return new() { Results = [new(@"C:\sample", CleanupStatus.Partial, "stopped", [@"C:\sample\a.txt"])] }; };
        var task = model.RunFilesAsync(); Assert.True(model.IsBusy);
        model.AddPaths([@"C:\unrelated"]); Assert.Single(model.Paths);
        IReadOnlyList<string>? removed = null; model.FilesRemoved += (_, paths) => removed = paths;
        await model.StopAsync(); await task; Assert.False(model.IsBusy); Assert.Single(removed!);
    }

    [Fact] public async Task ResidueScanRequiresUninstalledRegistrationAndKeepsSoftwareSnapshot()
    {
        var software = new InstalledSoftware("fixture", "Fixture", "Publisher", "1", @"C:\fixture", 5, "Unknown", false, true, "hash");
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation == CleanupOperation.ListSoftware ? new CleanupResponse { Software = [software] } :
            new CleanupResponse { Results = [new("Fixture", CleanupStatus.Succeeded, "removed", [])] }) };
        var model = new CleanupViewModel(service, new()); await model.LoadSoftwareAsync(); model.SelectSoftware(software);
        Assert.True(model.CanUninstall); Assert.False(model.CanScanResidue);
        await model.ScanResidueAsync(); Assert.Single(service.Calls);
        await model.UninstallAsync(); Assert.True(model.CanScanResidue); Assert.Same(software, model.SelectedSoftware);
        await model.ScanResidueAsync(); Assert.True(model.ShowResidues); Assert.Equal(CleanupOperation.ScanResidue, service.Calls[^1].Operation);
    }

    [Fact] public async Task FailedQuietUninstallCanRetryWizardAndUseVerifiedRegistrationRemoval()
    {
        var software = new InstalledSoftware("fixture", "Fixture", "", "", @"C:\fixture", 0, "Unknown", false, true, "hash")
            { QuietUninstallString = "quiet.exe", CanOpenUninstallWizard = true };
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation == CleanupOperation.ListSoftware
            ? new CleanupResponse { Software = [software] }
            : request.QuietUninstall
                ? new CleanupResponse { Results = [new("Fixture", CleanupStatus.Failed, "quiet exit 17", [])] }
                : new CleanupResponse { Results = [new("Fixture", CleanupStatus.Partial, "registered entry gone", [])], SoftwareRegistrationRemoved = true }) };
        var jobs = new ProcessingJobsViewModel();
        var model = new CleanupViewModel(service, jobs);
        await model.LoadSoftwareAsync();
        model.SelectSoftware(software);
        await model.UninstallAsync(quiet: true);
        Assert.True(model.CanOpenUninstallWizard);
        Assert.False(model.CanScanResidue);
        Assert.Equal("quiet exit 17", model.Message);
        Assert.False(jobs.Items.First().IsCompletedSuccess);
        await model.UninstallAsync();
        Assert.False(service.Calls[^1].QuietUninstall);
        Assert.True(model.CanScanResidue);
        Assert.Same(software, model.SelectedSoftware);
        Assert.Equal("registered entry gone", model.Message);
    }

    [Fact] public async Task RefreshRechecksUninstallRegistrationAndRetainsPreviousDetails()
    {
        var software = new InstalledSoftware("fixture", "Fixture", "Publisher", "1", @"C:\fixture", 5, "Unknown", false, true, "hash");
        bool registered = true;
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation == CleanupOperation.ListSoftware
            ? new CleanupResponse { Software = registered ? [software] : [] }
            : new CleanupResponse { Results = [new("Fixture", CleanupStatus.NeedsAttention, "wizard still running", [])] }) };
        var model = new CleanupViewModel(service, new());
        await model.LoadSoftwareAsync();
        model.SelectSoftware(software);
        await model.UninstallAsync();
        var details = model.Results;

        await model.LoadSoftwareAsync(preserveResult: true);
        Assert.True(model.CanOpenUninstallWizard);
        Assert.Same(details, model.Results);

        registered = false;
        await model.LoadSoftwareAsync(preserveResult: true);
        Assert.Same(software, model.SelectedSoftware);
        Assert.True(model.CanScanResidue);
        Assert.Same(details, model.Results);
    }

    [Fact] public async Task DirectUninstallRequiresReviewAndUsesTheDedicatedElevatedRequest()
    {
        const string registration = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Fixture";
        var software = new InstalledSoftware(registration, "Fixture", "Publisher", "1", @"C:\fixture", 5, "Unknown", false, true, "hash")
        { CanDirectUninstall = true };
        var key = new CleanupResidue("registry", ResidueKind.RegistryKey, registration, null, 5, "registration", "hash", registration);
        var plan = new DirectUninstallPlan(software.InstallLocation, null, key);
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation switch
        {
            CleanupOperation.ListSoftware => new CleanupResponse { Software = [software] },
            CleanupOperation.PlanDirectUninstall => new CleanupResponse { DirectPlan = plan },
            CleanupOperation.RunDirectUninstall => new CleanupResponse { SoftwareRegistrationRemoved = true },
            _ => throw new InvalidOperationException("The vendor uninstaller should never be called.")
        }) };
        var model = new CleanupViewModel(service, new());
        await model.LoadSoftwareAsync();
        model.SelectSoftware(software);
        await model.RunDirectUninstallAsync([]);
        Assert.Single(service.Calls);
        await model.PlanDirectUninstallAsync();
        Assert.True(model.ShowResidues);
        Assert.Same(plan, model.DirectPlan);
        Assert.False(service.LastElevated);
        await model.RunDirectUninstallAsync([]);
        Assert.Equal(CleanupOperation.RunDirectUninstall, service.Calls[^1].Operation);
        Assert.True(service.LastElevated);
        Assert.False(model.ShowResidues);
        Assert.False(model.SelectedIsInstalled);
        Assert.True(model.CanScanResidue);
    }

    [Fact] public async Task CleaningOneResidueKeepsUncheckedAndFailedCandidatesEvenOnSameRegistryPath()
    {
        var software = new InstalledSoftware("fixture", "Fixture", "", "", @"C:\fixture", 0, "Unknown", false, true, "hash");
        var residues = new[] { "success", "failed", "unchecked" }.Select(id => new CleanupResidue(id, ResidueKind.RegistryValue, @"HKEY_CURRENT_USER\Software\Fixture\App", id, 5, "fixture", "hash", "fixture")).ToArray();
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation switch
        {
            CleanupOperation.ScanResidue => new() { Residues = residues },
            CleanupOperation.RemoveResidue => new() { Results = [new(residues[0].Path, CleanupStatus.Succeeded, "removed", [], "success"), new(residues[1].Path, CleanupStatus.Failed, "access", [], "failed")] },
            _ => new CleanupResponse()
        }) };
        var model = new CleanupViewModel(service, new()); model.SelectSoftware(software); await model.ScanResidueAsync();
        await model.RemoveResidueAsync(residues[..2]);
        Assert.Equal(new[] { "failed", "unchecked" }, model.Residues.Select(item => item.Id)); Assert.True(model.ShowResidues);
        model.SetOptions(CleanupMethod.Recycle, true); Assert.Equal(2, model.Residues.Length);
    }

    [Fact] public async Task BackToSoftwareResetsDirectUninstallMessageAndFailureFindsInstallLocks()
    {
        const string registration = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Fixture";
        const string installPath = @"D:\fixture-app";
        var software = new InstalledSoftware(registration, "Fixture", "Publisher", "1", installPath, 5, "Nsis", false, true, "hash")
        { CanDirectUninstall = true };
        var install = new CleanupResidue("dir", ResidueKind.Directory, installPath, null, 5, "install", "dirhash", registration);
        var key = new CleanupResidue("registry", ResidueKind.RegistryKey, registration, null, 5, "registration", "hash", registration);
        var plan = new DirectUninstallPlan(installPath, install, key);
        var held = new CleanupLock(77, 1, "Fixture.exe", installPath + @"\Fixture.exe", true);
        var service = new FakeService { Handle = (request, _) => Task.FromResult(request.Operation switch
        {
            CleanupOperation.ListSoftware => new CleanupResponse { Software = [software] },
            CleanupOperation.PlanDirectUninstall => new CleanupResponse { DirectPlan = plan },
            CleanupOperation.RunDirectUninstall => new CleanupResponse { Results = [new(installPath, CleanupStatus.Failed, "文件被程序占用。", [])] },
            CleanupOperation.FindLocks => new CleanupResponse { Locks = [held] },
            CleanupOperation.CloseLocks => new CleanupResponse { Results = [new(held.Name, CleanupStatus.Succeeded, "已关闭", [])] },
            _ => new CleanupResponse()
        }) };
        var model = new CleanupViewModel(service, new());
        await model.LoadSoftwareAsync();
        model.SelectSoftware(software);
        await model.PlanDirectUninstallAsync();
        Assert.Contains(installPath, model.Message);

        model.BackToSoftware();
        Assert.Equal(model.SoftwareSelectionHint, model.Message);
        Assert.False(model.ShowResidues);

        await model.PlanDirectUninstallAsync();
        await model.RunDirectUninstallAsync([]);
        Assert.Equal(CleanupOperation.FindLocks, service.Calls[^1].Operation);
        Assert.Equal(new[] { installPath }, service.Calls[^1].Paths);
        Assert.Single(model.Locks);

        await model.CloseLocksAsync([held], terminate: false);
        Assert.Equal(CleanupOperation.CloseLocks, service.Calls[^1].Operation);
        Assert.Equal(new[] { installPath }, service.Calls[^1].Paths);
        Assert.Empty(model.Locks);
    }

    [Fact]
    public async Task FailedFilesRetainRebootDeleteEligibilityAcrossCloseLocksAndIncludeNonPolicyPlanIssues()
    {
        var locked = @"D:\temp\locked.bin";
        var planBlocked = @"D:\temp\inuse.dat";
        var sysProtected = @"C:\Windows\system.ini";
        var held = new CleanupLock(88, 1, "App.exe", @"D:\App.exe", true);
        var service = new FakeService
        {
            Handle = (request, _) => Task.FromResult(request.Operation switch
            {
                CleanupOperation.PlanFiles => new CleanupResponse
                {
                    Plan = new(
                        [new(locked, [])],
                        [
                            new(planBlocked, "文件被程序占用，无法读取元数据。"),
                            new(sysProtected, "此目标属于系统或当前应用，不能清理。")
                        ],
                        DateTimeOffset.UtcNow)
                },
                CleanupOperation.RunFiles => new CleanupResponse
                {
                    Results = [new(locked, CleanupStatus.Failed, "文件被程序占用。", [])]
                },
                CleanupOperation.FindLocks => new CleanupResponse { Locks = [held] },
                CleanupOperation.CloseLocks => new CleanupResponse { Results = [new(held.Name, CleanupStatus.Failed, "未退出", [])] },
                _ => new CleanupResponse()
            })
        };

        var model = new CleanupViewModel(service, new());
        model.AddPaths([locked, planBlocked, sysProtected]);
        await model.PlanAsync();
        // PlanFiles non-policy issue is eligible, system-protected issue is excluded
        Assert.Contains(planBlocked, model.FailedFilePaths);
        Assert.DoesNotContain(sysProtected, model.FailedFilePaths);
        Assert.True(model.CanScheduleRebootDelete);

        await model.RunFilesAsync();
        Assert.Contains(locked, model.FailedFilePaths);
        Assert.Contains(planBlocked, model.FailedFilePaths);
        Assert.True(model.CanScheduleRebootDelete);

        // Attempting CloseLocks clears Results, but CanScheduleRebootDelete MUST remain true
        await model.CloseLocksAsync([held], terminate: false);
        Assert.Contains(locked, model.FailedFilePaths);
        Assert.Contains(planBlocked, model.FailedFilePaths);
        Assert.True(model.CanScheduleRebootDelete);

        // Removing the paths clears reboot-delete eligibility
        model.RemovePaths([locked, planBlocked]);
        Assert.Empty(model.FailedFilePaths);
        Assert.False(model.CanScheduleRebootDelete);
    }
}
