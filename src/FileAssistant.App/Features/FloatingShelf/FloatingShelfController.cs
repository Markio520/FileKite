using System.ComponentModel;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.FileInput;
using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Dispatching;
using Windows.Graphics;

namespace FileAssistant.App.Features.FloatingShelf;

internal sealed partial class FloatingShelfController : IDisposable
{
    private readonly FloatingShelfModel model = new();
    private readonly IFileInputReader reader;
    private readonly WorkspaceViewModel staging;
    private readonly Func<Task> stagingReady;
    private readonly DispatcherQueueTimer timer;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<FloatingShelfAction, IReadOnlyList<string>, Task<FileImportReport>> handoff;
    private readonly Action reclaim;
    private readonly FloatingShelfThumbnailCache thumbnails = new();
    private readonly HashSet<string> mirrored = new(StringComparer.OrdinalIgnoreCase);
    private FloatingShelfWindow? hand, dock, fading;
    private FloatingShelfSurface dockMode = FloatingShelfSurface.Dock;
    private FloatingShelfSettings settings = new();
    private ShelfScreen? dockScreen;
    private RectInt32 handBounds;
    private double handOpacity = .42;
    private long approachAt;
    private long lastInteraction, handCloseAt, feedbackExpiresAt;
    private bool left, pinned, paused, disposed, receiving, validating, syncing, sending;
    private string? feedback;
    private InterfaceLanguage language;
    private int stagedOverflow;
    private bool trayHidden;
    public bool IsTrayPaused => trayHidden;
    private bool CanOpen => !disposed && !paused && !trayHidden && settings.Enabled;
    public bool BlocksIdle => hand is not null || fading is not null || receiving || sending || syncing ||
        (dock is not null && (dockMode != FloatingShelfSurface.Indicator || dock.IsBusy));
    public bool HasWindows => hand is not null || dock is not null || fading is not null;
    public FloatingShelfHook Hook { get; }

    public FloatingShelfController(IFileInputReader reader, WorkspaceViewModel staging, Func<Task> stagingReady,
        Func<FloatingShelfAction, IReadOnlyList<string>, Task<FileImportReport>> handoff, Action reclaim)
    {
        this.reader = reader;
        this.staging = staging;
        this.stagingReady = stagingReady;
        this.handoff = handoff;
        this.reclaim = reclaim;
        Hook = new((x, y) => hand?.Contains(x, y) == true || dock?.Contains(x, y) == true || fading?.Contains(x, y) == true);
        Hook.Gesture += QueueGesture;
        timer = App.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.Tick += Tick;
        staging.PropertyChanged += OnStagingChanged;
    }

    private static string T(string zh, string en) => InterfaceText.Get(zh, en);

    public void SetTrayVisibility(bool show)
    {
        if (disposed || !settings.Enabled || paused) return;
        trayHidden = !show;
        Configure(settings, paused);
        if (!show) return;
        if (dock is null) ActivateDock(CursorScreen());
        SetDockMode(FloatingShelfSurface.Expanded);
        Interact();
    }

    public void Toggle()
    {
        if (disposed || paused || !settings.Enabled || receiving || sending || dock?.IsBusy == true) return;
        if (trayHidden || dock is null || dockMode != FloatingShelfSurface.Expanded)
            SetTrayVisibility(true);
        else
            _ = ActAsync(FloatingShelfAction.Close, null);
    }

    public Task CollectAsync(IReadOnlyList<string> paths, Action<string> receipt) =>
        ReceiveAsync(paths, null, receipt);

    public void Configure(FloatingShelfSettings value, bool pause)
    {
        if (!value.Enabled || value.FixedEdge != settings.FixedEdge) trayHidden = false;
        if (App.Preferences.Current.Language != language)
        {
            language = App.Preferences.Current.Language;
            feedback = null;
        }
        bool follow = value.Enabled && value.SyncWithStaging && (!settings.Enabled || !settings.SyncWithStaging);
        bool resetIdle = value.AutoClose != settings.AutoClose;
        if (settings.EffectiveDockSide != value.EffectiveDockSide || dockScreen is null)
            left = value.EffectiveDockSide == FloatingShelfDockSide.Left;
        bool reposition = value.FixedEdge != settings.FixedEdge || settings.DockMonitor != value.DockMonitor ||
            settings.DockHeightRatio != value.DockHeightRatio;
        if (!value.FixedEdge && settings.FixedEdge && dockMode == FloatingShelfSurface.Indicator && model.Entries.Count == 0)
            CloseDock();
        ConfigureReferences(value);
        settings = value;
        paused = pause;
        Hook.HoverTarget = CanOpen && value.FixedEdge && value.AutoExpand ? NearStrip : null;
        Hook.NearTarget = value.FixedEdge && value.ShowAtEdge ? NearTarget : null;
        Hook.Configure(value.ShowOnDrag, value.ShowOnShake, value.ShowAtEdge, !CanOpen, value.DragTrigger);
        if (!value.SyncWithStaging) { mirrored.Clear(); stagedOverflow = 0; }
        // The shell is installed just before startup starts loading collections.
        if (follow) App.DispatcherQueue.TryEnqueue(() => _ = StartSyncAsync());
        if (resetIdle) Interact();
        if (CanOpen)
        {
            try
            {
                if (value.FixedEdge && (reposition || dock is null)) RestoreDock();
                else if (dock is null && model.Entries.Count > 0) RestoreDock();
                if (pinned && dock is not null && dockMode == FloatingShelfSurface.Indicator)
                    SetDockMode(FloatingShelfSurface.Expanded);
                else Render();
            }
            catch (Exception error) { App.ReportFailure(error); }
        }
        else
        {
            if (!value.Enabled) pinned = false;
            if (hand?.IsBusy == true || dock?.IsBusy == true) EnsureTimer();
            else CloseAll();
        }
    }

    public void RefreshAppearance()
    {
        hand?.RefreshTheme();
        dock?.RefreshTheme();
    }

    private void QueueGesture(FloatingShelfGesture gesture) =>
        App.DispatcherQueue.TryEnqueue(() => OnGesture(gesture));

    private void OnGesture(FloatingShelfGesture gesture)
    {
        if (!CanOpen) return;
        try
        {
            switch (gesture.Kind)
            {
                case FloatingShelfGestureKind.HandAway:
                    if (hand?.IsBusy == true) handCloseAt = Environment.TickCount64;
                    else CloseHand();
                    return;
                case FloatingShelfGestureKind.End:
                    if (hand is null && approachAt == 0 && dockMode == FloatingShelfSurface.Indicator) return;
                    CancelApproach();
                    // OLE delivers Drop independently from the global button-up message.
                    if (hand is not null) handCloseAt = Environment.TickCount64 + 160;
                    Interact();
                    RenderDock();
                    return;
                case FloatingShelfGestureKind.Instant:
                    if (!Hook.IsDragging || hand?.IsBusy == true || dock?.Contains(gesture.X, gesture.Y) == true) return;
                    CancelApproach();
                    handBounds = HandBounds(gesture);
                    handCloseAt = 0;
                    handOpacity = 1;
                    ActivateHand();
                    break;
                case FloatingShelfGestureKind.Hand:
                case FloatingShelfGestureKind.Shake:
                    if (!Hook.IsDragging || NearTarget(gesture.X, gesture.Y) || dock?.Contains(gesture.X, gesture.Y) == true) return;
                    if (handCloseAt != 0 && hand?.IsBusy != true) CloseHand();
                    if (hand is null) handBounds = HandBounds(gesture);
                    handCloseAt = 0;
                    handOpacity = gesture.Kind == FloatingShelfGestureKind.Shake ? 1 : .42;
                    ActivateHand();
                    break;
                case FloatingShelfGestureKind.Hover:
                    if (settings.FixedEdge && settings.AutoExpand && !Hook.IsDragging && NearStrip(gesture.X, gesture.Y)
                        && dockScreen is { } monitor && !FloatingShelfHook.IsSharedEdge(monitor, left, gesture.Y))
                        SetDockMode(FloatingShelfSurface.Expanded);
                    return;
                case FloatingShelfGestureKind.Near:
                case FloatingShelfGestureKind.Edge:
                    if (!Hook.IsDragging) return;
                    if (settings.FixedEdge)
                    {
                        if (gesture.Screen == dockScreen && (gesture.Kind == FloatingShelfGestureKind.Near || gesture.LeftEdge == left))
                            BeginApproach();
                        return;
                    }
                    if (dockMode == FloatingShelfSurface.Indicator && gesture.Screen == dockScreen && gesture.LeftEdge == left)
                    {
                        BeginApproach();
                        return;
                    }
                    var side = gesture.LeftEdge ? FloatingShelfDockSide.Left : FloatingShelfDockSide.Right;
                    left = (settings.DockSide == FloatingShelfDockSide.LastUsed ? side : settings.DockSide) == FloatingShelfDockSide.Left;
                    ActivateDock(gesture.Screen);
                    if (settings.DockSide == FloatingShelfDockSide.LastUsed && settings.LastDockSide != side)
                        _ = App.SavePreferenceAsync(s => s.FloatingShelf.DockSide != FloatingShelfDockSide.LastUsed ? s :
                            s with { FloatingShelf = s.FloatingShelf with { LastDockSide = side } });
                    break;
            }
        }
        catch (Exception error) { App.ReportFailure(error); }
    }

    private void IndicatorChanged()
    {
        if (!CanOpen || dock is null || dockMode != FloatingShelfSurface.Indicator) return;
        RenderDock();
        if (dock.IsDropHovering && StillApproaching()) BeginApproach();
    }

    private void BeginApproach()
    {
        if (approachAt != 0 || dock is null || dockMode != FloatingShelfSurface.Indicator || !settings.ShowAtEdge) return;
        approachAt = Environment.TickCount64 + 160;
        dock.SetIndicatorDrag(true);
        EnsureTimer();
    }

    private void CancelApproach()
    {
        if (approachAt == 0) return;
        approachAt = 0;
        dock?.SetIndicatorDrag(false);
    }

    private bool StillApproaching()
    {
        if (!settings.ShowAtEdge || dock is null || dockScreen is not { } screen ||
            !(dock.IsDropHovering || Hook.IsSystemDragActive) ||
            !NativeWindowChrome.TryGetCursorPoint(out int x, out int y) ||
            x < screen.WorkLeft || x >= screen.WorkRight || y < screen.WorkTop || y >= screen.WorkBottom ||
            FloatingShelfHook.IsSharedEdge(screen, left, y)) return false;
        return NearTarget(x, y) || (left ? x - screen.WorkLeft : screen.WorkRight - 1 - x) < 4;
    }

    private bool NearStrip(int x, int y) => dock?.IsBusy == false && NearIndicator(x, y, 8);
    private bool NearTarget(int x, int y) => NearIndicator(x, y, 40);

    private bool NearIndicator(int x, int y, int margin)
    {
        if (dock is null || dockMode != FloatingShelfSurface.Indicator || dockScreen is not { } screen) return false;
        // Never open a shelf on the other side of a shared monitor boundary.
        if (x < screen.WorkLeft || x >= screen.WorkRight || y < screen.WorkTop || y >= screen.WorkBottom) return false;
        int pad = Dip(margin, screen);
        var b = dock.Bounds;
        return x >= b.X - pad && x < b.X + b.Width + pad && y >= b.Y - pad && y < b.Y + b.Height + pad;
    }

    private void ActivateHand()
    {
        hand ??= CreateWindow(FloatingShelfSurface.Hand);
        Render();
        hand.Show(handBounds);
        Interact();
    }

    private void ActivateDock(ShelfScreen screen)
    {
        bool opening = dock is null || dockMode == FloatingShelfSurface.Indicator;
        RetireFading();
        dockScreen = screen;
        if (opening) dockMode = settings.FixedEdge ? FloatingShelfSurface.Expanded : FloatingShelfSurface.Dock;
        dock ??= CreateWindow(dockMode);
        RenderDock(opening);
        Interact();
    }

    private FloatingShelfWindow CreateWindow(FloatingShelfSurface surface) =>
        new(surface, thumbnails, ReceiveAsync, ValidateDragAsync, OnDragCompleted, (action, path) => _ = ActAsync(action, path), Interact, MoveDock, IndicatorChanged, SetFeedback);

    private void Interact()
    {
        lastInteraction = Environment.TickCount64;
        EnsureTimer();
    }

    private void EnsureTimer()
    {
        timer.Interval = TimeSpan.FromMilliseconds(approachAt != 0 || hand is not null ? 40 : settings.FixedEdge ? 100 : 250);
        if (!timer.IsRunning && HasWindows) timer.Start();
    }

    private void Tick(DispatcherQueueTimer sender, object args)
    {
        try
        {
            if (!CanOpen)
            {
                if (hand?.IsBusy != true && dock?.IsBusy != true) CloseAll();
                return;
            }
            long now = Environment.TickCount64;
            if (approachAt != 0)
            {
                if (!StillApproaching()) CancelApproach();
                else if (now < approachAt) return;
                else SetDockMode(settings.FixedEdge ? FloatingShelfSurface.Expanded : FloatingShelfSurface.Dock);
                EnsureTimer();
            }
            if (feedback is not null && now >= feedbackExpiresAt)
            {
                feedback = null;
                RenderDock();
            }
            if (handCloseAt != 0 && now >= handCloseAt && hand?.IsBusy != true && !receiving) CloseHand();
            if (dock is null || dockMode == FloatingShelfSurface.Indicator)
            {
                if (hand is null && fading is null) timer.Stop();
                return;
            }
            bool busy = receiving || sending || syncing || Hook.IsDragging || dock.IsBusy || dock.IsPointerInside ||
                hand?.IsBusy == true || hand?.IsPointerInside == true;
            if (settings.FixedEdge)
            {
                if (busy) lastInteraction = now;
                else if (settings.AutoCollapse && !pinned && now - lastInteraction >= settings.CollapseDelayMs)
                    SetDockMode(FloatingShelfSurface.Indicator);
                return;
            }
            var action = FloatingShelfLifetime.Evaluate(settings.AutoClose, busy, pinned, model.Entries.Count,
                TimeSpan.FromMilliseconds(now - lastInteraction), TimeSpan.FromSeconds(settings.EmptyCloseSeconds),
                TimeSpan.FromSeconds(settings.IdleCollapseSeconds));
            if (action == FloatingShelfIdleAction.Destroy) FadeDock();
            else if (action == FloatingShelfIdleAction.Collapse) SetDockMode(FloatingShelfSurface.Indicator);
        }
        catch (Exception error) { App.ReportFailure(error); }
    }

    private async Task RefreshReferencesAsync()
    {
        validating = true;
        try { await ValidateAsync(model.Entries.Select(entry => entry.Path).ToArray()); }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception error) { App.ReportFailure(error); }
        finally { validating = false; }
    }

    private async Task<FileImportReport> ValidateAsync(IReadOnlyList<string> paths)
    {
        var result = await reader.ReadAsync(paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), lifetime.Token);
        if (disposed) return FileImportReport.Empty;
        if (model.Refresh(result, item => item.Reason == "项目已移动或删除，请检查路径。",
            paths.ToHashSet(StringComparer.OrdinalIgnoreCase))) Render();
        return result;
    }

    private async Task<IReadOnlyList<string>> ValidateDragAsync(IReadOnlyList<string> paths)
    {
        if (!CanOpen) return [];
        var result = await ValidateAsync(paths);
        int skipped = result.Unavailable + result.Unsupported;
        if (skipped > 0) SetFeedback(T($"无法拖出 {skipped} 项，引用已保留。", $"{skipped} items could not be dragged and remain in the shelf."));
        return CanOpen ? result.Items.Where(item => item.File is not null).Select(item => item.Path).ToArray() : [];
    }

    private Task ReceiveAsync(IReadOnlyList<string> paths, string? transferError) => ReceiveAsync(paths, transferError, null);

    private async Task ReceiveAsync(IReadOnlyList<string> paths, string? transferError, Action<string>? receipt)
    {
        // Explicit collection may update a tray-hidden shelf, but must not restore its windows.
        bool CanReceive() => !disposed && !paused && settings.Enabled && (!trayHidden || receipt is not null);
        if (!CanReceive()) return;
        if (receiving || sending || syncing)
        {
            var busy = T("正在处理引用，请稍后重试。", "Processing references. Try again shortly.");
            if (receipt is not null) receipt(busy);
            else SetFeedback(busy);
            return;
        }
        receiving = true;
        try
        {
            if (transferError is not null)
            {
                if (dock is null || dockMode == FloatingShelfSurface.Indicator)
                    ActivateDock(dockScreen ?? CursorScreen());
                SetFeedback(transferError);
                return;
            }
            var report = await reader.ReadAsync(paths, lifetime.Token);
            if (!CanReceive()) return;
            if (settings.SyncWithStaging) await stagingReady().WaitAsync(lifetime.Token);
            if (!CanReceive()) return;
            var prior = model.Entries.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = model.Add(report, settings.SyncWithStaging ? StagedPaths() : null);
            if (receipt is null && (dock is null || dockMode == FloatingShelfSurface.Indicator))
                ActivateDock(dockScreen ?? CursorScreen());
            else if (CanOpen && dock is null && model.Entries.Count > 0)
                RestoreDock();
            string message = T($"新增 {result.Added} 项 · 重复 {result.Duplicates} 项",
                $"Added {result.Added} · {result.Duplicates} duplicates");
            if (result.Unsupported + result.Unavailable > 0)
                message += T($" · 不支持 {result.Unsupported} · 不可用 {result.Unavailable}",
                    $" · {result.Unsupported} unsupported · {result.Unavailable} unavailable");
            if (result.OverLimit > 0) message += T($" · 已满，{result.OverLimit} 项未加入", $" · Shelf full, {result.OverLimit} skipped");
            if (paths.Count == 0) message = T("拖入内容没有可引用的本地路径。", "This drop contains no local paths.");
            if (receipt is null) SetFeedback(message);
            else
            {
                Render();
                receipt(message);
            }
            if (settings.SyncWithStaging && result.Added > 0)
                await PushToStagingAsync(model.Entries.Where(entry => !prior.Contains(entry.Path)).Select(entry => entry.Path).ToArray());
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception error) { Fail(error); }
        finally
        {
            receiving = false;
            if (hand is not null) handCloseAt = Environment.TickCount64;
            Interact();
        }
    }

    private void OnDragCompleted(IReadOnlyList<string> paths)
    {
        if (disposed) return;
        if (!settings.KeepAfterDrag && paths.Count > 0) Remove(paths);
        Interact();
    }

    private async Task ActAsync(FloatingShelfAction action, string? path, string[]? confirmedPaths = null)
    {
        if (!CanOpen) return;
        Interact();
        if ((receiving || syncing || sending) && action is FloatingShelfAction.Remove or FloatingShelfAction.Clear)
        {
            SetFeedback(T("正在处理引用，请稍后再移出。", "References are being processed. Try removing them in a moment."));
            return;
        }
        try
        {
            switch (action)
            {
                case FloatingShelfAction.Expand: SetDockMode(FloatingShelfSurface.Expanded); break;
                case FloatingShelfAction.Collapse: SetDockMode(FloatingShelfSurface.Dock); break;
                case FloatingShelfAction.Pin:
                    pinned = !pinned;
                    RenderDock();
                    break;
                case FloatingShelfAction.Close:
                    pinned = false;
                    if (model.Entries.Count == 0 && !settings.FixedEdge) CloseDock();
                    else SetDockMode(FloatingShelfSurface.Indicator);
                    break;
                case FloatingShelfAction.Remove when path is not null: Remove([path]); break;
                case FloatingShelfAction.Clear:
                    if (confirmedPaths is not null && model.MatchesClearRequest(confirmedPaths))
                    {
                        Remove(confirmedPaths);
                        break;
                    }
                    if (model.Entries.Count == 0) break;
                    SetDockMode(FloatingShelfSurface.Expanded);
                    var snapshot = model.Entries.Select(entry => entry.Path).ToArray();
                    var wasSynced = settings.SyncWithStaging;
                    dock?.ShowClearConfirmation(() =>
                    {
                        if (wasSynced == settings.SyncWithStaging)
                            _ = ActAsync(FloatingShelfAction.Clear, null, snapshot);
                    });
                    break;
                case FloatingShelfAction.OpenFolder when path is not null:
                    var report = await ValidateAsync([path]);
                    if (!CanOpen) return;
                    if (report.Items.FirstOrDefault()?.File is { } file) new WindowsFileInteraction().Reveal(file);
                    else if (Path.GetDirectoryName(path) is { } parent &&
                        (await reader.ReadAsync([parent], lifetime.Token)).Items.FirstOrDefault()?.File is { IsFolder: true } folder && CanOpen)
                        new WindowsFileInteraction().Open(folder);
                    else SetFeedback(T("此项目的来源文件夹不可访问。", "The containing folder cannot be accessed."));
                    break;
                case FloatingShelfAction.Preset or FloatingShelfAction.Rename or FloatingShelfAction.Convert or FloatingShelfAction.Copy or FloatingShelfAction.Store:
                    await SendAsync(action);
                    break;
            }
        }
        catch (OperationCanceledException) when (disposed || App.InputStopping.IsCancellationRequested) { }
        catch (Exception error) { Fail(error); }
    }

    private async Task SendAsync(FloatingShelfAction action)
    {
        if (sending || receiving) return;
        if (model.Entries.Count == 0) { SetFeedback(T("筐是空的。", "The shelf is empty.")); return; }
        sending = true;
        try
        {
            var verified = await ValidateAsync(FloatingShelfModel.SendPaths(model.Entries, dock?.SelectedPaths));
            if (!CanOpen) return;
            var ready = verified.Items.Where(item => item.File is not null).Select(item => item.Path).ToArray();
            int skipped = verified.Items.Count - ready.Length;
            if (ready.Length == 0)
            {
                SetFeedback(T($"没有可送入的引用 · {skipped} 项已移动或不可访问", $"No usable references · {skipped} moved or inaccessible"));
                return;
            }
            var report = await handoff(action, ready);
            if (disposed) return;
            if (!settings.SyncWithStaging)
                model.Remove(report.Items.Where(item => item.Status is FileImportStatus.Added or FileImportStatus.Duplicate).Select(item => item.Path));
            string notice = report.Notice ?? T($"已送入 {report.Added} 项 · 重复 {report.Duplicates} 项",
                $"Sent {report.Added} · {report.Duplicates} duplicates");
            skipped += report.Unavailable + report.Unsupported;
            if (skipped > 0) notice += T($" · {skipped} 项未送入", $" · {skipped} skipped");
            SetFeedback(notice);
        }
        finally { sending = false; Interact(); }
    }

    private void Remove(IReadOnlyList<string> paths)
    {
        int count = model.Remove(paths);
        if (settings.SyncWithStaging) staging.RemoveReferencesByPath(paths);
        SetFeedback(T($"已移出 {count} 项引用", $"Removed {count} references"));
    }

    private HashSet<string> StagedPaths() =>
        staging.ReferenceEntries.Select(entry => entry.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task StartSyncAsync()
    {
        if (disposed || !settings.Enabled || !settings.SyncWithStaging) return;
        try
        {
            await stagingReady().WaitAsync(lifetime.Token);
            if (disposed || !settings.Enabled || !settings.SyncWithStaging) return;
            if (model.Entries.Any(entry => entry.State != FloatingShelfEntryState.Available))
                await RefreshReferencesAsync();
            if (disposed || !settings.Enabled || !settings.SyncWithStaging) return;
            // Staging may have removed mirrored references while the shelf was disabled.
            // Push independent additions only. PullStaging reconciles those removals below.
            var paths = model.Entries.Where(entry => entry.State == FloatingShelfEntryState.Available && !mirrored.Contains(entry.Path))
                .Select(entry => entry.Path).ToArray();
            await PushToStagingAsync(paths);
        }
        catch (OperationCanceledException) when (disposed) { }
        catch (Exception error) { Fail(error); }
    }

    private async Task PushToStagingAsync(IReadOnlyList<string> paths)
    {
        var known = StagedPaths();
        var pending = paths.Where(path => !known.Contains(path)).ToArray();
        if (pending.Length > 0)
        {
            syncing = true;
            FileImportReport report;
            try { report = await staging.QueueImportPathsAsync(pending, lifetime.Token); }
            finally { syncing = false; }
            if (disposed || !settings.Enabled || !settings.SyncWithStaging) return;
            if (report.Added + report.Duplicates < pending.Length)
                SetFeedback(T("部分引用未能同步到主暂存区，已保留在筐内。", "Some references could not sync and remain in the shelf."));
        }
        PullStaging();
    }

    private void OnStagingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(WorkspaceViewModel.CollectionRevision) && settings.Enabled && settings.SyncWithStaging && !syncing && !disposed)
            PullStaging();
    }

    private void PullStaging()
    {
        var known = StagedPaths();
        model.Remove(mirrored.Where(path => !known.Contains(path)));
        stagedOverflow = model.MergeStaging(staging.ReferenceEntries.Select(entry =>
            FloatingShelfEntry.FromFile(entry.File, entry.Error is null ? FloatingShelfEntryState.Available : FloatingShelfEntryState.Unavailable)));
        mirrored.Clear();
        foreach (var entry in model.Entries)
            if (known.Contains(entry.Path)) mirrored.Add(entry.Path);
        Render();
    }

    private void Fail(Exception error)
    {
        App.ReportFailure(error);
        SetFeedback(T("操作未完成，现有引用已保留。", "The action could not finish. Existing references were kept."));
    }

    private void SetFeedback(string message)
    {
        feedback = message;
        feedbackExpiresAt = Environment.TickCount64 + 4500;
        EnsureTimer();
        Render();
    }

    private void Render()
    {
        if (!CanOpen) return;
        hand?.Present(FloatingShelfSurface.Hand, model.Entries, left, false, handOpacity, null);
        RenderDock();
    }

    private void RenderDock(bool animate = false)
    {
        if (dock is null || !CanOpen || dockScreen is not { } screen) return;
        string? status = feedback;
        if (stagedOverflow > 0)
            status = string.Join(" · ", new[] { status, T($"还有 {stagedOverflow} 项留在主暂存区", $"{stagedOverflow} more in main staging") }
                .Where(part => !string.IsNullOrEmpty(part)));
        dock.Present(dockMode, model.Entries, left, pinned, 1, status);
        var bounds = DockBounds(screen, dockMode, left);
        if (animate || !dock.Bounds.Equals(bounds)) dock.Show(bounds, animate);
        dock.SetTopmost(settings.FixedEdge || pinned || Hook.IsDragging || dock.IsBusy || receiving || dockMode == FloatingShelfSurface.Indicator);
    }

    private void SetDockMode(FloatingShelfSurface mode)
    {
        if (dock is null || dockMode == mode) return;
        CancelApproach();
        dockMode = mode;
        RenderDock(animate: true);
        if (mode == FloatingShelfSurface.Indicator && hand is null)
        {
            thumbnails.Clear();
            reclaim();
        }
        Interact();
        if (mode != FloatingShelfSurface.Indicator && model.Entries.Count != 0 && !validating) _ = RefreshReferencesAsync();
    }

    private static ShelfScreen CursorScreen() => NativeWindowChrome.TryGetCursorPoint(out int x, out int y)
        ? FloatingShelfHook.GetScreen(x, y) : FloatingShelfHook.GetScreen(0, 0);

    private static RectInt32 HandBounds(FloatingShelfGesture gesture)
    {
        var screen = gesture.Screen;
        int width = Dip(150, screen), height = Dip(48, screen);
        // For an explicit summon, the pointer must already be over the OLE drop target.
        bool instant = gesture.Kind == FloatingShelfGestureKind.Instant;
        int x = instant ? gesture.X - width / 2 : gesture.X + 18;
        int y = instant ? gesture.Y - height / 2 : gesture.Y + 18;
        if (!instant && x + width > screen.WorkRight) x = gesture.X - width - 18;
        if (!instant && y + height > screen.WorkBottom) y = gesture.Y - height - 18;
        return new(Math.Clamp(x, screen.WorkLeft, Math.Max(screen.WorkLeft, screen.WorkRight - width)),
            Math.Clamp(y, screen.WorkTop, Math.Max(screen.WorkTop, screen.WorkBottom - height)), width, height);
    }

    private RectInt32 DockBounds(ShelfScreen screen, FloatingShelfSurface mode, bool left)
    {
        var indicator = mode == FloatingShelfSurface.Indicator ? dock!.IndicatorSize(model.Entries.Count, settings.ShowCount) : default;
        int width = Dip(mode switch { FloatingShelfSurface.Indicator => indicator.Width, FloatingShelfSurface.Expanded => 352, _ => 64 }, screen);
        width = Math.Min(width, screen.WorkRight - screen.WorkLeft);
        int height = Math.Min(screen.WorkBottom - screen.WorkTop,
            Dip(mode switch { FloatingShelfSurface.Indicator => indicator.Height, FloatingShelfSurface.Expanded => 440, _ => 414 }, screen));
        int top = screen.WorkTop + (int)Math.Round((screen.WorkBottom - screen.WorkTop) *
            (movingRatio ?? (settings.FixedEdge ? settings.DockHeightRatio : sessionRatio))) - height / 2;
        return new(left ? screen.WorkLeft : screen.WorkRight - width,
            Math.Clamp(top, screen.WorkTop, screen.WorkBottom - height), width, height);
    }

    private static int Dip(int size, ShelfScreen screen) => (int)Math.Round(size * screen.Scale);

    private void CloseHand()
    {
        var old = hand;
        hand = null;
        handCloseAt = 0;
        old?.Dispose();
        if (dockMode == FloatingShelfSurface.Indicator) thumbnails.Clear();
        if (old is not null && dock is not null) EnsureTimer();
        if (old is not null) ReclaimIfClosed();
    }

    private void CloseDock()
    {
        CancelApproach();
        var old = dock;
        if (!disposed && old is not null)
            suspendedSelection = settings.Enabled ? old.SelectedPaths.ToArray() : [];
        dock = null;
        movingRatio = null;
        dockMode = FloatingShelfSurface.Dock;
        old?.Dispose();
        if (old is not null) ReclaimIfClosed();
    }

    private void FadeDock()
    {
        if (dock is not { } old) return;
        dock = null;
        pinned = false;
        fading = old;
        old.FadeOut(() =>
        {
            if (fading != old) return;
            RetireFading();
            ReclaimIfClosed();
        });
    }

    private void RetireFading()
    {
        var old = fading;
        fading = null;
        old?.Dispose();
    }

    private void ReclaimIfClosed()
    {
        if (HasWindows) return;
        thumbnails.Clear();
        timer.Stop();
        if (!disposed) reclaim();
    }

    private void CloseAll()
    {
        bool hadOnlyFade = fading is not null && hand is null && dock is null;
        RetireFading();
        CloseHand();
        CloseDock();
        if (hadOnlyFade) ReclaimIfClosed();
    }

    public void Dispose()
    {
        if (disposed) return;
        if (settings.RememberReferences) SaveReferences();
        displayWatch?.Dispose();
        disposed = true;
        lifetime.Cancel();
        lifetime.Dispose();
        staging.PropertyChanged -= OnStagingChanged;
        Hook.Gesture -= QueueGesture;
        timer.Stop();
        timer.Tick -= Tick;
        CloseAll();
    }
}
