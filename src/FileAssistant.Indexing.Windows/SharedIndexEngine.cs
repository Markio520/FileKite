using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.FileSystem.Ntfs;

namespace FileAssistant.Indexing.Windows;

/// <summary>Owns the local index lifecycle for the full application. No shell service is installed.</summary>
public sealed partial class SharedIndexEngine : IFileSearch, ILiveSpaceScanner, IAsyncDisposable
{
    private readonly string storage;
    private readonly Func<IReadOnlyList<string>> roots;
    private readonly Func<AppSettings>? settings;
    private readonly SemaphoreSlim volumeGate = new(1, 1);
    private readonly SemaphoreSlim pathGate = new(1, 1);
    private readonly HashSet<string> changedPaths = new(StringComparer.Ordinal);
    private CancellationTokenSource? volumeRun;
    private readonly IVolumeJournal journal;
    private readonly bool discoverSaved;
    private bool discovered;
    private readonly HashSet<string> manualRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan interval;
    private readonly SpaceScanner ordinary;
    private readonly FastSpaceScanner explicitScanner;
    private int refreshFolder;
    private readonly IndexCatalog catalog;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken shutdown;
    private readonly object sync = new();
    private readonly Dictionary<string, TrackedLocation> locations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> readyVolumes = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource firstVolume = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string[] online = [];
    private Task? initialization, monitor, closing;
    private Task? resumedSync;
    private const int BackgroundInterval = 60_000;
    private long nextBacklogCheck;
    private long nextBackgroundPass;
    private long interactiveUntil;
    private bool inBackground, monitorDeferred;
    private long lastForegroundUse = Environment.TickCount64;
    private bool storagePrepared;
    /// <summary>Enable housekeeping for the application's dedicated Indexes directory.</summary>
    public bool MaintainIndexStorage { get; init; }
    /// <summary>Coalesce journal reads while the desktop is hidden. Foreground queries catch up on demand.</summary>
    public bool IsInBackground
    {
        get { lock (sync) return inBackground; }
        set
        {
            lock (sync)
            {
                if (inBackground == value) return;
                if (!value && interactiveUntil == 0 && CanDeferMonitorLocked())
                    monitorDeferred = true;
                inBackground = value;
                if (value)
                {
                    nextBackgroundPass = Environment.TickCount64 + BackgroundInterval;
                    nextBacklogCheck = Environment.TickCount64 + 20_000;
                    interactiveUntil = 0;
                }
            }
        }
    }
    /// <summary>Minimum idle duration since last foreground use before background index storage compaction runs.</summary>
    public TimeSpan IdleMaintenanceDelay { get; init; } = TimeSpan.FromSeconds(15);
    private readonly Dictionary<TrackedLocation, Task> spaceUpdates = [];
    private bool globalRequested, disposed;
    private SearchProgress? lastProgress;
    private event Action<SearchProgress>? ProgressChanged;
    public event Action<string>? Changed;
    public SharedIndexEngine(string storage, string helperPath, Func<IReadOnlyList<string>>? roots = null, IVolumeJournal? journal = null, TimeSpan? interval = null,
        Func<AppSettings>? settings = null)
    {
        shutdown = lifetime.Token;
        this.storage = Path.GetFullPath(storage);
        this.roots = roots ?? FixedDrives;
        this.settings = settings;
        discoverSaved = roots is null;
        this.journal = journal ?? new NtfsJournal();
        this.interval = interval ?? TimeSpan.FromSeconds(2);
        catalog = new(this.storage);
        ordinary = new(this.storage);
        explicitScanner = new FastSpaceScanner(helperPath, this.storage);
    }

    private static IReadOnlyList<string> FixedDrives() => DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name).ToArray();
    public IReadOnlyList<SpaceDrive> GetDrives() => ordinary.GetDrives();
    private TrackedLocation Location(string path)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!locations.TryGetValue(path, out var scope))
            {
                if (MaintainIndexStorage && !storagePrepared)
                {
                    try
                    {
                        Directory.CreateDirectory(storage);
                        IndexStorageAllocation.TryEnableCompressionForNewFiles(storage);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        System.Diagnostics.Trace.TraceInformation("Index directory preparation: {0}", ex.Message);
                    }
                    storagePrepared = true;
                }
                scope = new(path, catalog.ForRoot(path), storage, journal, () => IsSelected(path));
                scope.Changed += p => Changed?.Invoke(p);
                locations.Add(path, scope);
            }

            return scope;
        }
    }

    private void StartMonitor()
    {
        lock (sync)
        {
            if (disposed)
                return;
            monitor ??= Task.Run(() => MonitorAsync(shutdown));
        }
    }

    public Task EnsureReadyAsync(IProgress<SearchProgress>? progress, CancellationToken token) =>
        WaitForVolumesAsync(progress, token, allowPartial: false);

    private async Task WaitForVolumesAsync(IProgress<SearchProgress>? progress, CancellationToken token, bool allowPartial)
    {
        Task bootstrap, ready;
        SearchProgress? initialProgress;
        Action<SearchProgress>? notify = progress is null ? null : progress.Report;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (notify is not null)
                ProgressChanged += notify;
            globalRequested = true;
            bootstrap = initialization ??= RefreshVolumesAsync(shutdown);
            ready = allowPartial && !bootstrap.IsCompleted ? Task.WhenAny(bootstrap, firstVolume.Task).Unwrap() : bootstrap;
            initialProgress = lastProgress;
        }

        try
        {
            if (initialProgress != null) progress?.Report(initialProgress);
            while (true)
            {
                await ready.WaitAsync(token).ConfigureAwait(false);
                lock (sync)
                {
                    if (initialization == null || ReferenceEquals(bootstrap, initialization)) return;
                    bootstrap = initialization;
                    ready = allowPartial && !bootstrap.IsCompleted ? Task.WhenAny(bootstrap, firstVolume.Task).Unwrap() : bootstrap;
                }
            }
        }
        finally
        {
            if (notify is not null)
                lock (sync)
                    ProgressChanged -= notify;
        }
    }

    public void InvalidateFolder() => Interlocked.Exchange(ref refreshFolder, 1);

    public void ReleaseIdleMemory()
    {
        TrackedLocation[] scopes;
        lock (sync) scopes = locations.Values.ToArray();
        foreach (var scope in scopes) scope.Store.ReleaseQueryCaches();
        try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); } catch { }
        try { _ = sqlite3_release_memory(int.MaxValue); } catch { }
    }

    [System.Runtime.InteropServices.DllImport("e_sqlite3", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int sqlite3_release_memory(int bytes);
    public void InvalidatePaths(IReadOnlyList<string> paths)
    {
        InvalidateFolder();
        lock (sync)
        {
            if (!disposed && locations.Count > 0) changedPaths.UnionWith(paths);
        }
    }

    private async Task RefreshChangedPathsAsync(CancellationToken token, bool waitForWriter = true)
    {
        if (waitForWriter) await pathGate.WaitAsync(token).ConfigureAwait(false);
        else if (!pathGate.Wait(0, token)) return;
        string[] paths = [];
        try
        {
            TrackedLocation[] scopes;
            lock (sync)
            {
                // Large batches and busy writers belong to the monitor. Searches can read the latest commit.
                if (changedPaths.Count == 0 || !waitForWriter && changedPaths.Count > 64) return;
                paths = changedPaths.ToArray();
                changedPaths.Clear();
                scopes = locations.Values.Where(scope => scope.IsInitialized && IsSelected(scope.Root)).ToArray();
            }
            await Task.Run(async () =>
            {
                foreach (var scope in scopes)
                {
                    var relevant = paths.Where(path => IndexStore.Within(path, scope.Root) &&
                        !string.Equals(path, scope.Root, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (!await scope.RefreshPathsAsync(relevant, token, waitForWriter).ConfigureAwait(false))
                        lock (sync) changedPaths.UnionWith(relevant);
                }
            }, token).ConfigureAwait(false);
        }
        catch
        {
            lock (sync) changedPaths.UnionWith(paths);
            throw;
        }
        finally { pathGate.Release(); }
    }
    public void RetryIndexInitialization()
    {
        lock (sync)
        {
            if (initialization?.IsCompleted == true)
            {
                initialization = null;
                firstVolume = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    public async Task<SearchPage> SearchAsync(SearchRequest request, IReadOnlyList<SearchFile> batch, IProgress<SearchProgress>? progress, CancellationToken token)
    {
        Volatile.Write(ref lastForegroundUse, Environment.TickCount64);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        token = stop.Token;
        if (settings?.Invoke() is { } preferences)
            request = request with { PinyinSearch = preferences.PinyinSearch, ShowHidden = preferences.ShowHidden,
                ExcludedDirectories = preferences.ExcludedDirectories, ContentLimitMB = preferences.ContentLimitMB };
        _ = SearchRules.Compile(request);
        if (request.Scope == SearchScope.Batch)
            return await Task.Run(() => LocalSearchFiles.Filter(batch, request, "文件暂存区", token), token).ConfigureAwait(false);
        await RefreshChangedPathsAsync(token, waitForWriter: false).ConfigureAwait(false);
        await ResumeMonitorAsync(token).ConfigureAwait(false);
        if (request.Scope == SearchScope.Folder)
            return await SearchFolderAsync(request, progress, token).ConfigureAwait(false);
        await WaitForVolumesAsync(progress, token, request.AllowPartialIndex).ConfigureAwait(false);
        TrackedLocation[] available;
        string notice;
        bool incomplete;
        lock (sync)
        {
            available = online.Where(p => readyVolumes.Contains(p) && IsSelected(p)).Select(p => locations[p]).ToArray();
            var notes = online.Where(errors.ContainsKey).Select(p => p + " " + errors[p]).ToList();
            incomplete = available.Length != online.Length || available.Any(scope => scope.HasSearchNames);
            int building = online.Count(path => !readyVolumes.Contains(path) && !errors.ContainsKey(path));
            if (building > 0)
                notes.Add($"{building} 个位置正在建库");
            notice = string.Join(" · ", notes);
        }

        if (available.Length == 0 && settings?.Invoke().IndexedVolumes is { Length: 0 })
            return new([], 0, "未选择索引卷");
        if (available.Length == 0)
            throw new SearchException(string.IsNullOrEmpty(notice) ? "没有可查询的在线磁盘。" : notice);
        var page = await Task.Run(() => IndexedFileSearch.Query(available.Select(s => s.Store), request, token, notice, null, progress), token).ConfigureAwait(false);
        return page with { IsPartialIndex = incomplete || page.IsPartialIndex };
    }

    private bool CanDeferMonitorLocked() =>
        globalRequested && initialization is { IsCompletedSuccessfully: true } && online.Length > 0 &&
        online.All(path => readyVolumes.Contains(path) && locations[path].CanDeferMonitor) &&
        locations.Values.All(scope => !IsSelected(scope.Root) || online.Any(root => IndexStore.Within(scope.Root, root)));

    private Task ResumeMonitorAsync(CancellationToken token)
    {
        lock (sync)
        {
            // A launcher can be active while the main window stays in the tray. Share one
            // catch-up between keystrokes; canceling a stale query must not cancel the writer.
            // A launcher may open before the first scheduled monitor tick.
            bool catchUp = monitorDeferred || inBackground && interactiveUntil == 0 && CanDeferMonitorLocked();
            interactiveUntil = Environment.TickCount64 + 6_000;
            if (catchUp && !disposed)
            {
                monitorDeferred = false;
                resumedSync = RefreshVolumesAsync(shutdown);
            }
            return resumedSync is { IsCompleted: false } pending ? pending.WaitAsync(token) : Task.CompletedTask;
        }
    }

    /// <summary>Also used by explicit refresh and deterministic acceptance tests.</summary>
    public async Task SynchronizeAsync(CancellationToken token = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        token = stop.Token;
        await EnsureReadyAsync(null, token).ConfigureAwait(false);
        Task? bootstrap;
        lock (sync)
            bootstrap = initialization;
        if (bootstrap != null)
            await bootstrap.WaitAsync(token).ConfigureAwait(false);
        await RefreshChangedPathsAsync(token).ConfigureAwait(false);
        await Task.Run(() => RefreshVolumesAsync(token, explicitRequest: true), token).ConfigureAwait(false);
    }

    public async Task RebuildAsync(CancellationToken token = default)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            globalRequested = true;
        }
        await Task.Run(() => RefreshVolumesAsync(token, rebuild: true, explicitRequest: true), token).ConfigureAwait(false);
    }

    private bool IsSelected(string path) => settings?.Invoke().IndexedVolumes is not { } selected ||
        selected.Any(root => !string.IsNullOrWhiteSpace(root) && IndexStore.Within(path, root));

    public async Task ApplyVolumeSettingsAsync(CancellationToken token = default)
    {
        Task update;
        lock (sync)
        {
            if (disposed) return;
            online = online.Where(IsSelected).ToArray();
            readyVolumes.IntersectWith(online);
            var disabled = locations.Values.Where(scope => !IsSelected(scope.Root)).ToArray();
            var active = globalRequested;
            volumeRun?.Cancel();
            update = Task.Run(async () =>
            {
                foreach (var scope in disabled) await scope.StopMonitoringAsync(shutdown).ConfigureAwait(false);
                if (active) await RefreshVolumesAsync(shutdown).ConfigureAwait(false);
            }, shutdown);
            if (active)
            {
                firstVolume = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (readyVolumes.Count > 0) firstVolume.TrySetResult();
                initialization = update;
            }
        }
        Changed?.Invoke(string.Empty);
        await update.WaitAsync(token).ConfigureAwait(false);
    }

    public bool IsUpdating
    {
        get { lock (sync) return UpdatingLocked(); }
    }

    private bool UpdatingLocked() => lastProgress != null || initialization is { IsCompleted: false } || resumedSync is { IsCompleted: false } || volumeRun != null ||
        spaceUpdates.Values.Any(task => !task.IsCompleted) || locations.Values.Any(scope => scope.IsWriting);

    public (long Items, int Ready, int Selected, bool Updating) GetStatus()
    {
        // Read only published metadata. Opening settings in on-demand mode never starts a scan.
        var selected = roots().Where(IsSelected).Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var known = new List<IndexInfo>();
        foreach (var info in catalog.List(_ => { }).OrderBy(info => info.Root.Length))
            if (selected.Any(root => IndexStore.Within(info.Root, root)) && !known.Any(parent => IndexStore.Within(info.Root, parent.Root)))
                known.Add(info);
        lock (sync)
            return (known.Sum(info => (long)info.Files + info.Folders),
                known.Count(info => !info.IsBuildingNames && selected.Contains(info.Root) && readyVolumes.Contains(info.Root) &&
                    locations[info.Root].IsInitialized), selected.Count,
                UpdatingLocked());
    }

    private async Task RefreshVolumesAsync(CancellationToken token, bool rebuild = false, bool explicitRequest = false, bool fast = false)
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        await volumeGate.WaitAsync(run.Token).ConfigureAwait(false);
        try
        {
            lock (sync) volumeRun = run;
            // Register the cancellable pass before dispatching disk work. A fast-build
            // request arriving immediately after warm-up can now preempt that pass.
            await Task.Run(() => RefreshVolumesCoreAsync(run.Token, rebuild, fast), run.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!explicitRequest && !token.IsCancellationRequested && !shutdown.IsCancellationRequested && run.IsCancellationRequested)
        {
            // The settings change schedules the replacement pass with the new selection.
        }
        finally
        {
            lock (sync) { volumeRun = null; lastProgress = null; }
            volumeGate.Release();
        }
    }

    private async Task RefreshVolumesCoreAsync(CancellationToken token, bool rebuild, bool fast)
    {
        if (discoverSaved && !discovered)
        {
            var saved = catalog.List(_ =>
            {
            });
            lock (sync)
            {
                foreach (var item in saved)
                    if (!string.Equals(item.Root, Path.GetPathRoot(item.Root), StringComparison.OrdinalIgnoreCase))
                        manualRoots.Add(item.Root);
                discovered = true;
            }
        }

        string[] manual;
        lock (sync)
            manual = manualRoots.ToArray();
        var selected = roots().Concat(manual.Where(Directory.Exists)).Select(x => Path.TrimEndingDirectorySeparator(Path.GetFullPath(x)))
            .Where(IsSelected).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x.Length).ToArray();
        var active = selected.Where(path => !selected.Any(other => other.Length < path.Length && IndexStore.Within(path, other))).ToArray();
        string[] previous;
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            previous = online;
            online = active;
            readyVolumes.IntersectWith(active);
        }

        if (previous.Length != 0 && !previous.SequenceEqual(active, StringComparer.OrdinalIgnoreCase))
            Changed?.Invoke(string.Empty);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ordered = active.OrderByDescending(p => File.Exists(catalog.ForRoot(p).DatabasePath))
            .ThenByDescending(p => IndexStore.Within(profile, p)).ToArray();
        // Already serialized to avoid competing for disk bandwidth and peak writer memory.
        var fastScanner = fast ? explicitScanner.ForVolumeBatch() : null;
        foreach (var path in ordered)
        {
            token.ThrowIfCancellationRequested();
            var scope = Location(path);
            var progress = new InlineProgress<SpaceScanProgress>(p =>
            {
                var value = new SearchProgress(p.Files + p.Folders, path, p.Stage);
                Action<SearchProgress>? cb;
                lock (sync)
                {
                    lastProgress = value;
                    cb = ProgressChanged;
                }

                cb?.Invoke(value);
            });
            if (rebuild || fast)
            {
                bool accelerate = fastScanner is { PermissionDeclined: false } && FastSpaceScanner.IsNtfsRoot(path);
                await scope.UpdateAsync(accelerate ? fastScanner! : ordinary, progress, token, force: true, preferPrecision: accelerate,
                    publish: () => MarkAvailable(scope, changed: true)).ConfigureAwait(false);
                MarkAvailable(scope, changed: true);
                ReleaseIdleMemory();
            }
            else await UpdateSafeAsync(scope, progress, token, stream: true).ConfigureAwait(false);
        }

        lock (sync) lastProgress = null;
        StartMonitor();
    }

    private static bool IsFixedDriveRoot(string path)
    {
        if (path.Length != 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        try { return new DriveInfo(path).DriveType == DriveType.Fixed; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private void MarkAvailable(TrackedLocation scope, bool changed = false)
    {
        lock (sync)
        {
            if (!scope.HasSearchNames || !readyVolumes.Contains(scope.Root))
                changed |= errors.Remove(scope.Root);
            if (online.Contains(scope.Root, StringComparer.OrdinalIgnoreCase))
            {
                changed |= readyVolumes.Add(scope.Root);
                firstVolume.TrySetResult();
            }
        }
        if (changed) Changed?.Invoke(scope.Root);
    }

    private async Task UpdateSafeAsync(TrackedLocation scope, IProgress<SpaceScanProgress>? progress, CancellationToken token, bool stream = false)
    {
        try
        {
            bool wasInitialized = scope.IsInitialized;
            await scope.UpdateAsync(ordinary, progress, token, background: true,
                publish: stream ? () => MarkAvailable(scope, changed: true) : null).ConfigureAwait(false);
            if (!scope.IsInitialized) return;
            MarkAvailable(scope, !wasInitialized);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (stream && !scope.HasSearchNames && ex is IOException && Directory.Exists(scope.Root))
            {
                try
                {
                    if (await scope.PublishSearchNamesAsync(token).ConfigureAwait(false)) MarkAvailable(scope);
                }
                catch (Exception fallback) when (fallback is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    // Keep the original scan failure in the per-volume notice.
                }
            }
            bool first;
            lock (sync)
            {
                first = !errors.ContainsKey(scope.Root);
                errors[scope.Root] = scope.HasSearchNames ? "空间统计暂未完成 · " + ex.Message : ex.Message;
                if (!scope.HasSearchNames) readyVolumes.Remove(scope.Root);
            }

            if (first)
                Changed?.Invoke(scope.Root);
        }
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(interval);
        long lastReleasedFor = -1;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try { await RefreshChangedPathsAsync(token).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                {
                    // The normal volume pass also reconciles the journal or watcher; retry the explicit paths on the next tick.
                }
                Task? backgroundPass = null;
                TrackedLocation[]? check = null;
                lock (sync)
                {
                    var tick = Environment.TickCount64;
                    if (inBackground && tick >= interactiveUntil && tick < nextBackgroundPass && CanDeferMonitorLocked())
                    {
                        monitorDeferred = true;
                        if (tick < nextBacklogCheck) continue;
                        nextBacklogCheck = tick + 20_000;
                        check = online.Select(path => locations[path]).ToArray();
                    }
                }
                // A burst (e.g. extracting a directory tree) deserves an earlier
                // pass. Checking the USN watermark needs no SQLite connections.
                if (check != null && !check.Any(scope => scope.HasJournalBacklog())) continue;
                lock (sync)
                {
                    bool global = globalRequested && initialization is not { IsCompleted: false };
                    var now = Environment.TickCount64;
                    if (global)
                    {
                        backgroundPass = RefreshVolumesAsync(token);
                        if (monitorDeferred) resumedSync = backgroundPass;
                        monitorDeferred = false;
                        nextBackgroundPass = now + BackgroundInterval;
                        nextBacklogCheck = now + 20_000;
                    }
                }
                if (backgroundPass != null)
                {
                    try
                    {
                        await backgroundPass.ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        continue;
                    }
                }

                TrackedLocation[] extra;
                lock (sync)
                    extra = locations.Values.Where(s => s.Current != null && IsSelected(s.Root) && !online.Any(root => IndexStore.Within(s.Root, root))).ToArray();
                foreach (var scope in extra)
                    if (Directory.Exists(scope.Root))
                        await UpdateSafeAsync(scope, null, token).ConfigureAwait(false);

                var idleThresholdMs = (long)Math.Max(0, IdleMaintenanceDelay.TotalMilliseconds);
                var foreground = Volatile.Read(ref lastForegroundUse);
                var idleElapsedMs = Environment.TickCount64 - foreground;
                if (MaintainIndexStorage && idleElapsedMs >= idleThresholdMs)
                {
                    TrackedLocation[] idle;
                    lock (sync) idle = locations.Values.Where(s => s.IsInitialized && IsSelected(s.Root)).ToArray();
                    foreach (var scope in idle)
                    {
                        if (Environment.TickCount64 - Volatile.Read(ref lastForegroundUse) < idleThresholdMs) break;
                        scope.CompactWhenIdle(token);
                    }
                }
                if (idleElapsedMs >= 15_000 && foreground != lastReleasedFor)
                {
                    ReleaseIdleMemory();
                    lastReleasedFor = foreground;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    public Task<SpaceSnapshot> ScanAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token) => OpenSpaceAsync(root, progress, token, false);
    public Task<SpaceSnapshot> RescanAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token) => OpenSpaceAsync(root, progress, token, true);
    public Task<SpaceSnapshot> ReadCurrentAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token) => OpenSpaceAsync(root, progress, token, false, committedOnly: true);
    public async Task<SpaceSnapshot> RefreshPathsAsync(string root, IReadOnlyList<string> paths, IProgress<SpaceScanProgress>? progress, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var scope = ScopeFor(root);
        var relevant = paths.Where(path => IndexStore.Within(path, scope.Root) && !string.Equals(path, scope.Root, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).ToArray();
        return await Task.Run(async () =>
        {
            await scope.UpdateAsync(ordinary, progress, stop.Token).ConfigureAwait(false);
            await scope.RefreshPathsAsync(relevant, stop.Token).ConfigureAwait(false);
            return scope.Store.OpenSpace(root, stop.Token, IndexCacheAllocation(root));
        }, stop.Token).ConfigureAwait(false);
    }
    private async Task<SpaceSnapshot> OpenSpaceAsync(string root, IProgress<SpaceScanProgress>? progress, CancellationToken token, bool userScan, bool committedOnly = false)
    {
        Volatile.Write(ref lastForegroundUse, Environment.TickCount64);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, shutdown);
        token = stop.Token;
        var scope = ScopeFor(root);
        var fullDrive = !committedOnly && root.Length == 3 && string.Equals(root, Path.GetPathRoot(root), StringComparison.OrdinalIgnoreCase);
        return await Task.Run(async () =>
        {
            bool exactScope = string.Equals(scope.Root, root, StringComparison.OrdinalIgnoreCase);
            var tracked = IsSelected(scope.Root);
            if (fullDrive && tracked && !userScan && exactScope && scope.Store.GetLiveState() is { Cursor: { } checkpoint } saved &&
                (saved.Info.Method.Contains("NTFS", StringComparison.OrdinalIgnoreCase) || saved.Info.Notice.Length > 0) &&
                IndexEntryReader.Read(root)?.Stamp.Identity == saved.Identity && journal.Head(root) is { } head && head.Contains(checkpoint))
            {
                var snapshot = scope.Store.OpenSpace(root, token, IndexCacheAllocation(root));
                snapshot.ScanNotice = $"已打开 {saved.Info.Updated.ToLocalTime():MM-dd HH:mm} 的索引，磁盘变化将自动更新。" + snapshot.ScanNotice;
                lock (sync)
                {
                    if (!disposed && (!spaceUpdates.TryGetValue(scope, out var update) || update.IsCompleted))
                        spaceUpdates[scope] = Task.Run(() => UpdateSafeAsync(scope, null, shutdown));
                }
                StartMonitor();
                return snapshot;
            }
            if (!committedOnly || !scope.IsInitialized && scope.Store.GetLiveState() == null)
                await scope.UpdateAsync(fullDrive ? explicitScanner : ordinary, progress, token, force: userScan && exactScope,
                    preferPrecision: fullDrive).ConfigureAwait(false);
            if (userScan && !exactScope)
                await scope.RefreshDirectoryAsync(root, token).ConfigureAwait(false);
            if (tracked) StartMonitor();
            try
            {
                return scope.Store.OpenSpace(root, token, IndexCacheAllocation(root));
            }
            catch (DirectoryNotFoundException) when (!string.Equals(root, scope.Root, StringComparison.OrdinalIgnoreCase))
            {
                var exact = Location(root);
                await exact.UpdateAsync(ordinary, progress, token, force: true).ConfigureAwait(false);
                return exact.Store.OpenSpace(root, token);
            }
        }, token).ConfigureAwait(false);
    }

    private long IndexCacheAllocation(string root)
    {
        if (root.Length != 3 || !IndexStore.Within(storage, root)) return 0;
        long bytes = 0;
        try
        {
            foreach (var file in IndexEntryReader.Names(storage))
            {
                int dot = file.Name.IndexOf('.');
                if (dot != 64 || file.Name[dot..] is not (".sqlite3" or ".sqlite3-wal" or ".sqlite3-shm") ||
                    file.Name.AsSpan(0, dot).IndexOfAnyExcept("0123456789ABCDEF") >= 0) continue;
                var entry = IndexEntryReader.Read(Path.Join(storage, file.Name));
                if (entry is { IsDirectory: false, IsCloud: false, AllocatedBytes: > 0 } item &&
                    !item.Stamp.IsReparsePoint && item.Stamp.Links == 1) bytes += item.AllocatedBytes;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // A concurrent WAL checkpoint may remove a cache file during enumeration.
        }
        return bytes;
    }

    public ValueTask DisposeAsync()
    {
        lock (sync)
        {
            if (closing != null) return new(closing);
            disposed = true;
            Task[] active = [.. spaceUpdates.Values, initialization ?? Task.CompletedTask, monitor ?? Task.CompletedTask,
                resumedSync ?? Task.CompletedTask];
            var cancellation = lifetime.CancelAsync();
            closing = Task.Run(() => CloseAsync(active, cancellation));
            return new(closing);
        }
    }

    private async Task CloseAsync(Task[] active, Task cancellation)
    {
        try
        {
            await Task.WhenAll(active.Append(cancellation)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            // A settings rebuild or explicit sync may be running independently of initialization.
            if (await volumeGate.WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false))
                volumeGate.Release();
            if (await pathGate.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false))
                pathGate.Release();
            TrackedLocation[] scopes;
            lock (sync)
                scopes = locations.Values.ToArray();
            try
            {
                await Task.WhenAll(scopes.Select(location => location.DisposeAsync().AsTask())).ConfigureAwait(false);
                // New files already inherit NTFS compression from Indexes directory; avoid blocking
                // shutdown for tens of seconds recompressing multi-hundred-MB legacy files.
                if (MaintainIndexStorage)
                    foreach (var scope in scopes)
                    {
                        var dbPath = scope.Store.DatabasePath;
                        try
                        {
                            var fi = new FileInfo(dbPath);
                            if (fi.Exists && (fi.Attributes & FileAttributes.Compressed) == 0 && fi.Length <= 64L * 1024 * 1024)
                                IndexStorageAllocation.TryCompressDatabase(dbPath);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
            }
            finally
            {
                lifetime.Dispose();
            }
        }
    }

    private sealed class InlineProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
