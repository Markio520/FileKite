using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.App.Features.SpaceAnalysis;

public sealed partial class SpaceAnalysisViewModel
{
    private CancellationTokenSource? growthQuery;
    private Task activeGrowth = Task.CompletedTask;
    private SpaceBaselineSnapshot? capturedCurrent;
    private string? latestAutoBaselineId;

    public IReadOnlyList<SpaceBaselineSummary> Baselines { get; private set; } = [];
    public string? SelectedBaselineId { get; private set; }
    public bool GrowthHotspotsOnly { get; private set; } = true;
    public SpaceGrowthReport? GrowthReport { get; private set; }
    public long? QuickGrowthDeltaBytes { get; private set; }
    public bool IsComputingGrowth => growthQuery is not null;

    public bool BrowsePath(string fullPath)
    {
        if (IsBusy || Snapshot is not { } snapshot || string.IsNullOrWhiteSpace(fullPath)) return false;
        var id = FindSurvivingFolder(snapshot, fullPath);
        Browse(id);
        return true;
    }

    public void SelectBaseline(string? id)
    {
        if (SelectedBaselineId == id) return;
        SelectedBaselineId = id;
        GrowthReport = null;
        if (Snapshot is { } snapshot) StartGrowthCompare(snapshot);
        else Notify();
    }

    public void SetGrowthHotspotsOnly(bool hotspotsOnly)
    {
        if (GrowthHotspotsOnly == hotspotsOnly) return;
        GrowthHotspotsOnly = hotspotsOnly;
        GrowthReport = null;
        if (Snapshot is { } snapshot) StartGrowthCompare(snapshot);
        else Notify();
    }

    public Task SavePinnedBaselineAsync(string? label = null)
    {
        if (baselines is null || Snapshot is not { Cancelled: false } snapshot || IsBusy) return Task.CompletedTask;
        return TrackGrowth(SavePinnedBaselineCoreAsync(baselines, snapshot, label));
    }

    private async Task SavePinnedBaselineCoreAsync(ISpaceBaselineStore store, SpaceSnapshot snapshot, string? label)
    {
        var logical = LogicalSize;
        var cached = capturedCurrent;
        var version = stopVersion;
        var name = string.IsNullOrWhiteSpace(label) ? $"手动基线 {DateTime.Now:MM/dd HH:mm}" : label.Trim();
        try
        {
            var (summary, list) = await Task.Run(() =>
            {
                var captured = cached is not null && string.Equals(cached.Root, snapshot.Root, StringComparison.OrdinalIgnoreCase) && cached.LogicalSize == logical
                    ? cached with { Id = Guid.NewGuid().ToString("N")[..12], CapturedAt = DateTimeOffset.Now, Label = name, Pinned = true }
                    : SpaceGrowthEngine.Capture(snapshot, logical, name, pinned: true);
                return (store.Save(captured, autoCapture: false), store.List(snapshot.Root));
            });
            if (version != stopVersion || !ReferenceEquals(Snapshot, snapshot)) return;
            Baselines = list;
            SelectedBaselineId ??= summary.Id;
            Message = $"已保存固定空间快照「{summary.Label}」。";
        }
        catch (Exception error)
        {
            if (version != stopVersion || !ReferenceEquals(Snapshot, snapshot)) return;
            Message = "无法保存固定空间快照。" + error.Message;
        }
        Notify();
    }

    private Task TrackGrowth(Task task)
    {
        activeGrowth = activeGrowth.IsCompleted ? task : Task.WhenAll(activeGrowth, task);
        return task;
    }

    public void DeleteBaseline(string id)
    {
        if (baselines is null || Snapshot is not { } snapshot || string.IsNullOrWhiteSpace(id)) return;
        if (!baselines.Delete(snapshot.Root, id)) return;
        Baselines = baselines.List(snapshot.Root);
        if (SelectedBaselineId == id)
        {
            SelectedBaselineId = PickDefaultBaselineId(Baselines, latestAutoBaselineId);
            GrowthReport = null;
            QuickGrowthDeltaBytes = null;
            if (SelectedBaselineId is not null) StartGrowthCompare(snapshot);
        }
        Notify();
    }

    private void StartBaselineSync(SpaceSnapshot snapshot, bool autoCapture)
    {
        if (baselines is null) return;
        CancelGrowth();
        var cts = new CancellationTokenSource();
        growthQuery = cts;
        TrackGrowth(SyncBaselineCoreAsync(snapshot, autoCapture, cts));
    }

    private void StartGrowthCompare(SpaceSnapshot snapshot, bool notify = true)
    {
        if (baselines is null) return;
        CancelGrowth();
        var cts = new CancellationTokenSource();
        growthQuery = cts;
        TrackGrowth(CompareOnlyCoreAsync(snapshot, cts));
        if (notify) Notify();
    }

    private void RefreshGrowthForUpdatedSnapshot(SpaceSnapshot snapshot)
    {
        capturedCurrent = null;
        if (baselines is null) return;
        if (View == SpaceView.Growth || SelectedBaselineId is not null)
            StartGrowthCompare(snapshot, notify: false);
    }

    private async Task SyncBaselineCoreAsync(SpaceSnapshot snapshot, bool autoCapture, CancellationTokenSource request)
    {
        using (request)
        {
            var token = request.Token;
            var logical = LogicalSize;
            var hotspots = GrowthHotspotsOnly;
            try
            {
                var (list, current, autoId, selectedId, report) = await Task.Run(() =>
                {
                    var existing = baselines!.List(snapshot.Root);
                    var currentSnap = SpaceGrowthEngine.Capture(snapshot, logical, $"自动快照 {DateTime.Now:MM/dd HH:mm}", pinned: false, token);
                    token.ThrowIfCancellationRequested();

                    // Compare against the most recent earlier baseline before recording the new auto-snapshot.
                    var compareId = existing.FirstOrDefault()?.Id;
                    SpaceGrowthReport? diff = null;
                    if (compareId is not null && baselines.Load(snapshot.Root, compareId) is { } prior)
                        diff = SpaceGrowthEngine.Compare(prior, currentSnap, hotspots);

                    string? savedAutoId = null;
                    if (autoCapture)
                    {
                        var saved = baselines.Save(currentSnap, autoCapture: true);
                        savedAutoId = saved.Id;
                    }
                    var updatedList = baselines.List(snapshot.Root);
                    compareId ??= PickDefaultBaselineId(updatedList, savedAutoId);
                    return (updatedList, currentSnap, savedAutoId, compareId, diff);
                }, token);

                if (!ReferenceEquals(growthQuery, request) || !ReferenceEquals(Snapshot, snapshot) || token.IsCancellationRequested) return;
                capturedCurrent = current;
                latestAutoBaselineId = autoId;
                Baselines = list;
                SelectedBaselineId = selectedId;
                GrowthReport = report;
                QuickGrowthDeltaBytes = report?.NetDeltaBytes;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (ReferenceEquals(growthQuery, request)) System.Diagnostics.Debug.WriteLine("SpaceGrowth: " + error.Message);
            }
            finally
            {
                if (ReferenceEquals(growthQuery, request))
                {
                    growthQuery = null;
                    Notify();
                }
            }
        }
    }

    private async Task CompareOnlyCoreAsync(SpaceSnapshot snapshot, CancellationTokenSource request)
    {
        using (request)
        {
            var token = request.Token;
            var logical = LogicalSize;
            var hotspots = GrowthHotspotsOnly;
            var targetId = SelectedBaselineId;
            var cached = capturedCurrent;
            var autoId = latestAutoBaselineId;
            try
            {
                var (list, current, selectedId, report) = await Task.Run(() =>
                {
                    var available = baselines!.List(snapshot.Root);
                    var currentSnap = cached is not null && string.Equals(cached.Root, snapshot.Root, StringComparison.OrdinalIgnoreCase) && cached.LogicalSize == logical
                        ? cached
                        : SpaceGrowthEngine.Capture(snapshot, logical, $"当前 {DateTime.Now:MM/dd HH:mm}", pinned: false, token);
                    token.ThrowIfCancellationRequested();
                    var chosen = targetId is not null && available.Any(s => s.Id == targetId)
                        ? targetId
                        : PickDefaultBaselineId(available, autoId);
                    SpaceGrowthReport? diff = null;
                    if (chosen is not null && baselines.Load(snapshot.Root, chosen) is { } prior)
                        diff = SpaceGrowthEngine.Compare(prior, currentSnap, hotspots);
                    return (available, currentSnap, chosen, diff);
                }, token);

                if (!ReferenceEquals(growthQuery, request) || !ReferenceEquals(Snapshot, snapshot) || token.IsCancellationRequested) return;
                capturedCurrent = current;
                Baselines = list;
                SelectedBaselineId = selectedId;
                GrowthReport = report;
                QuickGrowthDeltaBytes = report?.NetDeltaBytes;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (ReferenceEquals(growthQuery, request)) System.Diagnostics.Debug.WriteLine("SpaceGrowth: " + error.Message);
            }
            finally
            {
                if (ReferenceEquals(growthQuery, request))
                {
                    growthQuery = null;
                    Notify();
                }
            }
        }
    }

    private static string? PickDefaultBaselineId(IReadOnlyList<SpaceBaselineSummary> list, string? excludeId)
    {
        if (list.Count == 0) return null;
        return list.FirstOrDefault(s => !string.Equals(s.Id, excludeId, StringComparison.OrdinalIgnoreCase))?.Id ?? list[0].Id;
    }

    private void CancelGrowth()
    {
        var previous = growthQuery;
        growthQuery = null;
        previous?.Cancel();
    }

    private void ClearGrowthState()
    {
        capturedCurrent = null;
        latestAutoBaselineId = null;
        Baselines = [];
        SelectedBaselineId = null;
        GrowthReport = null;
        QuickGrowthDeltaBytes = null;
    }
}
