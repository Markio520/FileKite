using System.Text.Json;
using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.SpaceAnalysis;
using FileAssistant.App.Features.Tasks;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;

namespace FileAssistant.App.Tests;

public sealed class V140WorkflowTests
{
    private sealed class FakeCleanupService : ICleanupService
    {
        public Func<CleanupRequest, CancellationToken, Task<CleanupResponse>> Handle { get; set; } = (_, _) => Task.FromResult(new CleanupResponse());
        public List<(CleanupRequest Request, bool Elevated)> Calls { get; } = [];
        public Task<CleanupResponse> RunAsync(CleanupRequest request, bool elevated, IProgress<CleanupProgress>? progress, CancellationToken token)
        {
            Calls.Add((request, elevated));
            return Handle(request, token);
        }
    }

    [Theory]
    [InlineData(CleanupMethod.Recycle)]
    [InlineData(CleanupMethod.ShredStandard)]
    public async Task NewTargetsAreCheckedWithoutRestoringUncheckedTargetsOrChangingMethod(CleanupMethod method)
    {
        var service = new FakeCleanupService();
        var vm = new CleanupViewModel(service, new ProcessingJobsViewModel());
        vm.AddPaths(["first"]);
        vm.SetOptions(method, false);
        Assert.True(vm.IsChecked("first"));
        vm.SetChecked("first", false);
        await vm.PlanAsync(vm.Paths.Where(vm.IsChecked).ToArray());
        Assert.Empty(service.Calls);
        Assert.False(vm.CanRunFiles);
        vm.AddPaths(["second"]);
        Assert.False(vm.IsChecked("first"));
        Assert.True(vm.IsChecked("second"));
        vm.RemovePaths(vm.Paths);
        vm.AddPaths(["first"]);
        Assert.True(vm.IsChecked("first"));
        Assert.Equal(method, vm.Method);
    }

    [Fact]
    public async Task FileCleanupDefaultsToRecycleAndShreddingRequiresExplicitSelection()
    {
        var service = new FakeCleanupService
        {
            Handle = (req, _) => Task.FromResult(req.Operation switch
            {
                CleanupOperation.PlanFiles => new CleanupResponse { Plan = new([new(@"C:\secret.txt", [])], [], DateTimeOffset.UtcNow) },
                CleanupOperation.RunFiles => new CleanupResponse { Results = [new(@"C:\secret.txt", CleanupStatus.Failed, "locked", [])] },
                CleanupOperation.ScheduleRebootDelete => new CleanupResponse { Results = [new(@"C:\secret.txt", CleanupStatus.NeedsAttention, "scheduled", [])] },
                _ => new CleanupResponse()
            })
        };

        var vm = new CleanupViewModel(service, new ProcessingJobsViewModel());
        vm.ApplyDefaults(null, new AppSettings { PermanentDelete = false });
        // Software/residue mode stays on Recycle.
        Assert.Equal(CleanupMethod.Recycle, vm.Method);

        vm.SetMode(true);
        Assert.Equal(CleanupMethod.Recycle, vm.Method);
        vm.SetOptions(CleanupMethod.ShredQuick, false);
        Assert.Equal(CleanupMethod.ShredQuick, vm.Method);
        Assert.True(vm.TakeOwnership);

        vm.AddPaths([@"C:\secret.txt"]);
        await vm.PlanAsync();
        await vm.RunFilesAsync();
        var runCall = service.Calls.First(c => c.Request.Operation == CleanupOperation.RunFiles);
        Assert.Equal(CleanupMethod.ShredQuick, runCall.Request.Method);
        Assert.True(runCall.Request.TakeOwnership);
        Assert.True(vm.CanScheduleRebootDelete);

        await vm.ScheduleRebootDeleteAsync();
        var rebootCall = service.Calls.Last();
        Assert.Equal(CleanupOperation.ScheduleRebootDelete, rebootCall.Request.Operation);
        Assert.True(rebootCall.Elevated);

        // Switching back to software/residue mode never leaks ShredQuick into residue cleanup.
        vm.SetMode(false);
        Assert.Equal(CleanupMethod.Recycle, vm.Method);
    }

    [Fact]
    public void GlobalQuickLookSettingDefaultsTrueAndRoundTrips()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.GlobalQuickLook);

        var disabled = defaults with { GlobalQuickLook = false };
        var json = JsonSerializer.Serialize(disabled);
        var restored = JsonSerializer.Deserialize<AppSettings>(json);
        Assert.NotNull(restored);
        Assert.False(restored!.GlobalQuickLook);
    }

    private sealed class FakeLiveSpaceScanner(Func<SpaceSnapshot> build) : ILiveSpaceScanner
    {
        public IReadOnlyList<SpaceDrive> GetDrives() => [];
        public Task<SpaceSnapshot> ScanAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token) => Task.FromResult(build());
        public Task<SpaceSnapshot> ReadCurrentAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token) => Task.FromResult(build());
        public Task<SpaceSnapshot> RescanAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token) => Task.FromResult(build());
        public Task<SpaceSnapshot> RefreshPathsAsync(string root, IReadOnlyList<string> paths, IProgress<SpaceScanProgress>? progress, CancellationToken token) => Task.FromResult(build());
    }

    private sealed class FakeSpaceRecycler : ISpaceRecycler
    {
        public Task<SpaceRecycleReport> RecycleAsync(SpaceSnapshot snapshot, IReadOnlyList<int> ids, IProgress<SpaceRecycleProgress>? progress, CancellationToken token) =>
            Task.FromResult(new SpaceRecycleReport([], null, null));
        public void OpenRecycleBin() { }
    }

    private sealed class FakeFileInteraction : IFileInteraction
    {
        public void Open(SearchFile file) { }
        public void Reveal(SearchFile file) { }
        public void CopyText(string text) { }
    }

    private sealed class MemoryBaselineStore : ISpaceBaselineStore
    {
        private readonly List<SpaceBaselineSnapshot> saved = [];
        public IReadOnlyList<SpaceBaselineSummary> List(string root) =>
            saved.OrderByDescending(s => s.CapturedAt).Select(SpaceGrowthEngine.ToSummary).ToArray();
        public SpaceBaselineSnapshot? Load(string root, string id) => saved.FirstOrDefault(s => s.Id == id);
        public SpaceBaselineSummary Save(SpaceBaselineSnapshot snapshot, bool autoCapture)
        {
            saved.Add(snapshot);
            return SpaceGrowthEngine.ToSummary(snapshot);
        }
        public bool Delete(string root, string id) => saved.RemoveAll(s => s.Id == id) > 0;
    }

    [Fact]
    public async Task SpaceAnalysisStaysOnGrowthViewAndUpdatesReportAcrossLiveIndexRefresh()
    {
        const long MB = 1024 * 1024;
        long folderBytes = 20 * MB;
        SpaceSnapshot MakeSnap()
        {
            var entries = new List<SpaceEntry>
            {
                new(@"D:\Live", -1, new(new(1, 1, 0), 0, 0, FileAttributes.Directory, 1), folderBytes, folderBytes, folderBytes),
                new("Logs", 0, new(new(1, 2, 0), 0, 0, FileAttributes.Directory, 1), folderBytes, folderBytes, folderBytes)
            };
            return new SpaceSnapshot(@"D:\Live", entries, 1, 2, null, new Dictionary<SpaceIssueKind, int>(), [], TimeSpan.Zero, false);
        }

        var store = new MemoryBaselineStore();
        var vm = new SpaceAnalysisViewModel(new FakeLiveSpaceScanner(MakeSnap), new FakeSpaceRecycler(), new FakeFileInteraction(), @"C:\App", baselines: store);
        vm.SetIndexViewActive(true);

        await vm.ScanAsync(@"D:\Live");
        // Wait for baseline sync to save initial auto baseline.
        for (int i = 0; i < 40 && vm.Baselines.Count == 0; i++) await Task.Delay(25);
        Assert.Single(vm.Baselines);

        vm.Show(SpaceView.Growth);
        Assert.Equal(SpaceView.Growth, vm.View);

        // Simulate disk growth on the volume while user stays on Growth tab.
        folderBytes = 75 * MB;
        vm.IndexChanged(@"D:\");

        for (int i = 0; i < 60 && (vm.GrowthReport is null || vm.GrowthReport.NetDeltaBytes != 55 * MB); i++)
            await Task.Delay(50);

        Assert.Equal(SpaceView.Growth, vm.View);
        Assert.NotNull(vm.GrowthReport);
        Assert.Equal(55 * MB, vm.GrowthReport!.NetDeltaBytes);
        var row = Assert.Single(vm.GrowthReport.Items);
        Assert.Equal("Logs", row.RelativePath);

        await vm.StopAsync();
    }
}
