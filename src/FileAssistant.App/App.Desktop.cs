using System.Diagnostics;
using System.Runtime.InteropServices;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Tasks;
using FileAssistant.App.Features.Tray;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App;

public partial class App
{
    private TrayMenuWindow? trayMenu;
    private DoubleCtrlHook? doubleCtrlHook;
    private CancellationTokenSource? backgroundTrimCts;
    private bool mainSuspended;
    private bool mainDeactivated;
    internal static bool MainWindowInactive => ((App)Current).mainDeactivated || ((App)Current).mainSuspended;

    // A visible batch editor doesn't consume a live volume view. Explicit searches
    // (including the launcher) still synchronize on demand in the index engine.
    internal void UpdateIndexActivity()
    {
        if (indexRuntime is not null)
            indexRuntime.IsInBackground = mainSuspended || mainDeactivated ||
                ((MainWindow)Window).WorkspacePage?.UsesLiveIndex != true;
    }

    private void OnMainActivationChanged(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (closing) return;
        mainDeactivated = args.WindowActivationState == Microsoft.UI.Xaml.WindowActivationState.Deactivated;
        UpdateIndexActivity();
        if (!mainSuspended && !mainDeactivated) CancelBackgroundTrim();
    }

    private void UpdateWindowActivity()
    {
        if (closing) return;
        var window = Window.AppWindow;
        bool suspended = !window.IsVisible || window.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (suspended == mainSuspended) return;
        mainSuspended = suspended;
        UpdateIndexActivity();
        var page = ((MainWindow)Window).WorkspacePage;
        if (suspended)
        {
            Controls.WorkspaceToast.DismissImmediate();
            page?.SuspendForTray();
            LoadedSpace?.PauseLiveRefresh(true);
            _ = ScheduleBackgroundTrimAsync(1200);
        }
        else
        {
            CancelBackgroundTrim();
            ((MainWindow)Window).SetBackdropActive(true);
            LoadedSpace?.PauseLiveRefresh(false);
            page?.ResumeFromTray();
        }
    }
    private static bool BackgroundLaunch => Environment.GetCommandLineArgs().Contains("--background", StringComparer.OrdinalIgnoreCase);
    private static string[] LaunchArguments() => Environment.GetCommandLineArgs().Skip(1).ToArray();

    internal static void ReportFailure(Exception error)
    {
        try
        {
            var folder = Path.Combine(ProfileDirectory, "Logs");
            Directory.CreateDirectory(folder);
            lock (logLock) File.AppendAllText(Path.Combine(folder, "app-errors.log"), $"{DateTimeOffset.Now:O}\n{error}\n");
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { Debug.WriteLine(logError); }
    }

    internal static void LogWarning(string context, Exception error)
    {
        Debug.WriteLine($"[{context}] {error.GetType().Name}: {error.Message}");
        try
        {
            var folder = Path.Combine(ProfileDirectory, "Logs");
            Directory.CreateDirectory(folder);
            lock (logLock) File.AppendAllText(Path.Combine(folder, "app-errors.log"),
                $"{DateTimeOffset.Now:O} [WARN:{context}] {error.GetType().Name}: {error.Message}\n");
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException) { Debug.WriteLine(logError); }
    }
    private static readonly object logLock = new();

    internal static async Task SavePreferenceAsync(Func<AppSettings, AppSettings> change)
    {
        try { await Preferences.UpdateAsync(change); }
        catch (Exception e) { ReportFailure(e); }
    }

    private void InstallDesktopShell()
    {
        shell = new(WindowHandle, Preferences.Current.Shortcuts, InterfaceText.Brand, AppIconAssets.Ico(Preferences.Current.AppIcon), Preferences.Current.ShortcutFocus, Preferences.Current.FloatingShelf.Enabled);
        shell.HotkeySuspensionChanged += () => { ApplyWheelPreferences(); ApplyGlobalQuickLookPreferences(); ApplyDoubleCtrlPreferences(); GlobalInputPauseChanged?.Invoke(); };
        ApplyWheelPreferences();
        ApplyGlobalQuickLookPreferences();
        ApplyDoubleCtrlPreferences();
        shell.MenuLabel = cmd => cmd switch
        {
            TrayCommand.Open => InterfaceText.Get("打开主窗口", "Open main window"),
            TrayCommand.Index => InterfaceText.Get("搜索与索引", "Search and indexing"),
            TrayCommand.Settings => InterfaceText.Get("设置", "Settings"),
            _ => InterfaceText.Get("彻底退出纸鸢", "Quit FileKite")
        };
        shell.Command += command => DispatcherQueue.TryEnqueue(() => _ = HandleTrayAsync(command));
        shell.ContextMenuRequested += point => DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || decidingClose) return;
            try
            {
                if (trayMenu is null)
                {
                    trayMenu = new TrayMenuWindow(command => _ = HandleTrayAsync(command));
                    trayMenu.Released += OnTrayMenuReleased;
                }
                trayMenu.ShowAt(point);
            }
            catch (Exception error) { ReportFailure(error); }
        });
        shell.Hotkey += action => DispatcherQueue.TryEnqueue(() =>
        {
            if (closing || decidingClose || GlobalInputPaused || SettingsDialog.IsRecordingShortcut) return;
            if (action == ShortcutAction.GlobalSearch)
            {
                try { ToggleLauncher(); } catch (Exception error) { ReportFailure(error); }
            }
            else if (action == ShortcutAction.FloatingShelf) _ = InvokeShelfAsync(ShelfCommand.Shortcut);
            else if (action == ShortcutAction.ToggleWindow && Window.AppWindow.IsVisible && shell.TrayAvailable) HideMainWindowToTray();
            else RestoreMain();
        });
        trayDrop = new(shell, ActivatePathsAsync);
        trayDrop.SetPressSource(wheelController);
        Preferences.PrepareChange = PrepareSettings;
        SyncShortcutIcons(Preferences.Current.AppIcon);
    }

    private Task shortcutUpdates = Task.CompletedTask;
    private string? latestShortcutIcon;

    private void SyncShortcutIcons(string id)
    {
        if (Core.AppProfile.OverrideDirectory is not null || Environment.ProcessPath is not { } executable) return;
        var path = AppIconAssets.Ico(id);
        Volatile.Write(ref latestShortcutIcon, path);
        var pending = shortcutUpdates;
        shortcutUpdates = Task.Run(async () =>
        {
            await pending.ConfigureAwait(false);
            if (Volatile.Read(ref latestShortcutIcon) != path) return;
            try { ShortcutIcons.UpdateForCurrentUser(executable, path); }
            catch (Exception error) { ReportFailure(error); }
        });
    }

    private void PrepareSettings(AppSettings previous, AppSettings next)
    {
        if (previous.AppIcon != next.AppIcon)
        {
            var path = AppIconAssets.Ico(next.AppIcon);
            if (!File.Exists(path) || !File.Exists(Path.ChangeExtension(path, ".png")))
                throw new FileNotFoundException(InterfaceText.Get("缺少所选图标的资源文件。", "The selected icon files are missing."), path);
        }
        ValidateEngine(previous.FfmpegPath, next.FfmpegPath, "ffmpeg.exe");
        ValidateEngine(previous.OfficePath, next.OfficePath, "soffice.exe");
        if (previous.Shortcuts != next.Shortcuts) shell?.ChangeHotkeys(next.Shortcuts);
        try
        {
            if (previous.StartAtLogin != next.StartAtLogin) DesktopShell.SetLoginStartup(next.StartAtLogin);
            if (previous.ExplorerMenu != next.ExplorerMenu || (next.ExplorerMenu && (previous.ExplorerItems != next.ExplorerItems || previous.Language != next.Language)))
            {
                try { SetExplorerMenu(next); }
                catch { SetExplorerMenu(previous); throw; }
            }
        }
        catch
        {
            if (previous.StartAtLogin != next.StartAtLogin) DesktopShell.SetLoginStartup(previous.StartAtLogin);
            if (previous.Shortcuts != next.Shortcuts) shell?.ChangeHotkeys(previous.Shortcuts);
            throw;
        }
        static void ValidateEngine(string oldPath, string path, string name)
        {
            if (oldPath == path || path.Length == 0) return;
            if (!Path.IsPathFullyQualified(path) || !(string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase)
                || name == "soffice.exe" && string.Equals(Path.GetFileName(path), "soffice.com", StringComparison.OrdinalIgnoreCase)) || !File.Exists(path))
                throw new ArgumentException(InterfaceText.Get("请选择存在的本机程序文件", "Select an existing local executable") + " · " + name);
        }
    }

    public static IReadOnlyDictionary<ShortcutAction, string> ShortcutWarnings =>
        ((App)Current).shell?.Warnings ?? new Dictionary<ShortcutAction, string>();
    internal static bool GlobalInputPaused => ((App)Current).shell?.HotkeysSuspended ?? false;
    internal static FocusPauseReason CurrentFocusPause => ((App)Current).shell?.FocusPause ?? FocusPauseReason.None;
    internal static event Action? GlobalInputPauseChanged;
    public static void SetShortcutRecording(bool recording)
    {
        var app = (App)Current;
        var shell = app.shell;
        if (recording) shell?.SuspendHotkeys(); else shell?.ResumeHotkeys();
        app.ApplyGlobalQuickLookPreferences();
        app.ApplyDoubleCtrlPreferences();
    }

    private void ApplyDoubleCtrlPreferences()
    {
        if (closing) return;
        bool active = Preferences.Current.DoubleCtrlLauncher && !GlobalInputPaused && !SettingsDialog.IsRecordingShortcut;
        if (active && doubleCtrlHook is null)
        {
            doubleCtrlHook = new DoubleCtrlHook(() => DispatcherQueue.TryEnqueue(() =>
            {
                if (closing || decidingClose || GlobalInputPaused || SettingsDialog.IsRecordingShortcut) return;
                try { ToggleLauncher(); } catch (Exception error) { ReportFailure(error); }
            }));
        }
        doubleCtrlHook?.Configure(active);
    }

    private void DisposeDoubleCtrlHook()
    {
        doubleCtrlHook?.Dispose();
        doubleCtrlHook = null;
    }
    public static async Task<string?> TrySetShortcutAsync(ShortcutAction action, string chord)
    {
        try
        {
            var bindings = Preferences.Current.Shortcuts;
            if (ShortcutBindings.GlobalActions.Contains(action))
            {
                if (!ShortcutChord.TryParse(chord, out var key) || key.Modifiers == 0)
                    return InterfaceText.Get("全局快捷键至少需要一个修饰键。", "Global shortcuts require at least one modifier.");
                if (Preferences.Current.Wheel.UsesChord(key))
                    return InterfaceText.Get("此组合键已用于快捷轮盘。", "This shortcut already opens the quick wheel.");
                if (Enum.GetValues<ShortcutAction>().Any(other => other != action &&
                    ShortcutChord.TryParse(bindings.Get(other), out var used) && used == key))
                    return InterfaceText.Get("此组合键已用于其他动作。", "This shortcut is already assigned to another action.");
            }
            if (bindings.Get(action) == chord && ShortcutWarnings.ContainsKey(action))
                ((App)Current).shell?.ChangeHotkeys(bindings, retryUnavailable: true);
            else await Preferences.UpdateAsync(s => s with { Shortcuts = s.Shortcuts.With(action, chord) });
            return null;
        }
        catch (Exception error) { return error.Message; }
    }
    public static async Task<string?> ResetShortcutsAsync()
    {
        try
        {
            var defaults = new ShortcutBindings();
            var wheel = Preferences.Current.Wheel;
            bool wheelDefault = wheel.Trigger == WheelTrigger.X1 && wheel.CustomTrigger == RadialWheelSettings.DefaultKeyboardTrigger;
            if (Preferences.Current.Shortcuts == defaults && wheelDefault)
                ((App)Current).shell?.ChangeHotkeys(defaults, retryUnavailable: true);
            else
                await Preferences.UpdateAsync(s => s with
                {
                    Shortcuts = defaults,
                    Wheel = s.Wheel with { Trigger = WheelTrigger.X1, CustomTrigger = RadialWheelSettings.DefaultKeyboardTrigger }
                });
            return null;
        }
        catch (Exception error) { return error.Message; }
    }

    private void ApplyPreferences(bool initial)
    {
        var s = Preferences.Current;
        var old = initial ? null : applied;
        applied = s;
        if (initial || old!.Units != s.Units || old.ShowExtensions != s.ShowExtensions)
            FileDisplay.Configure(s);
        if (initial || old!.Mode != s.Mode || old.TopNavigation != s.TopNavigation)
            Appearance.Apply(s);
        Jobs.ApplyDefaults(old, s);
        LoadedConversion?.ApplyDefaults(old, s); LoadedCopy?.ApplyDefaults(old, s);
        LoadedNaming?.ApplyDefaults(old, s); LoadedCleanup?.ApplyDefaults(old, s);
        Search.LoadIndexOnDemand = !s.PrewarmIndex;
        if (initial || old!.PinyinSearch != s.PinyinSearch || old.ShowHidden != s.ShowHidden
            || old.ContentLimitMB != s.ContentLimitMB || old.PrewarmIndex != s.PrewarmIndex
            || !old.ExcludedDirectories.SequenceEqual(s.ExcludedDirectories, StringComparer.OrdinalIgnoreCase))
            Search.ApplyPreferences();
        if (initial || old!.LogicalSpaceSize != s.LogicalSpaceSize)
            LoadedSpace?.ApplyPreferences();
        if (initial) return;
        if (old!.ShortcutFocus != s.ShortcutFocus) shell?.ConfigureFocus(s.ShortcutFocus);
        if (old.Wheel != s.Wheel || old.FloatingShelf != s.FloatingShelf || old.Mode != s.Mode || old.Palette != s.Palette ||
            old.Language != s.Language || old.AppIcon != s.AppIcon || old.Animations != s.Animations)
            ApplyWheelPreferences();
        if (old.GlobalQuickLook != s.GlobalQuickLook)
            ApplyGlobalQuickLookPreferences();
        if (old.DoubleCtrlLauncher != s.DoubleCtrlLauncher)
            ApplyDoubleCtrlPreferences();
        if (old!.PrewarmIndex != s.PrewarmIndex && s.PrewarmIndex) indexWarmup = WarmIndexAsync(waitForFrame: false);
        if (old.IndexedVolumes != s.IndexedVolumes && indexRuntime is not null) _ = UpdateVolumesAsync();
        if (old.Units != s.Units || old.ShowExtensions != s.ShowExtensions)
        {
            foreach (var vm in new[] { Workspace, CopyInput, conversionInput, namingInput }) vm.RefreshDisplay();
            Outputs.RefreshDisplay();
        }
        if (old.FfmpegPath != s.FfmpegPath || old.OfficePath != s.OfficePath)
        {
            if (LoadedEngineSettings is { } engines) _ = engines.RefreshCommand.ExecuteAsync(null);
            else LoadedConversion?.RefreshCapabilities();
        }
        if (old.Language != s.Language) shell?.SetTitle(InterfaceText.Brand);
        if (old.AppIcon != s.AppIcon)
        {
            try { shell?.SetIcon(AppIconAssets.Ico(s.AppIcon)); } catch (Exception error) { ReportFailure(error); }
            SyncShortcutIcons(s.AppIcon);
        }
        if (Window is MainWindow main) main.ApplyPreferences(old, s);
        if (old.Mode != s.Mode || old.Palette != s.Palette || old.Mica != s.Mica)
            floatingShelf?.RefreshAppearance();
    }

    private async Task UpdateVolumesAsync()
    {
        try { if (indexRuntime is not null) await indexRuntime.ApplyVolumeSettingsAsync(lifetime.Token); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { ReportFailure(error); }
    }

    private static Features.Workspace.WorkspacePage RestoreMain()
    {
        if (Current is App app) app.CancelBackgroundTrim();
        var page = ((MainWindow)Window).LoadWorkspace();
        Window.AppWindow.Show();
        if (Window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter) presenter.Restore();
        Window.Activate();
        SetForegroundWindow(WindowHandle);
        if (Current is App resumed) resumed.UpdateWindowActivity();
        if (Current is App current) current.CheckUpdatesWhenDue();
        return page;
    }

    private void CancelBackgroundTrim()
    {
        var pending = backgroundTrimCts;
        backgroundTrimCts = null;
        pending?.Cancel();
    }

    private void HideMainWindowToTray()
    {
        Window.AppWindow.Hide();
        UpdateWindowActivity();
        ReleaseIdleLauncher();
        ReleaseIdleTrayMenu();
    }

    private void ReleaseIdleTrayMenu()
    {
        if (!SettingsDialog.IsOpen && trayMenu is { IsShown: false })
            trayMenu.Release();
    }

    internal static void RetireTrayAfterSettings()
    {
        if (Current is App { closing: false } app) app.trayMenu?.RetireWhenIdle();
    }

    internal static Task RetireTrayBeforeSettingsAsync()
    {
        if (Current is not App { closing: false, trayMenu: { IsShown: false } menu } app || SettingsDialog.IsOpen)
            return Task.CompletedTask;
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Close on a fresh dispatcher turn, before a ContentDialog opens its input context.
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                if (!app.closing && ReferenceEquals(app.trayMenu, menu)) app.ReleaseIdleTrayMenu();
                retired.TrySetResult();
            }
            catch (Exception error) { retired.TrySetException(error); }
        })) retired.TrySetResult();
        return retired.Task;
    }

    private void OnTrayMenuReleased()
    {
        trayMenu = null;
        if (!closing && !Window.AppWindow.IsVisible)
            _ = ScheduleBackgroundTrimAsync(450);
    }

    private async Task ScheduleBackgroundTrimAsync(int delayMs, bool afterStartup = false)
    {
        if (closing || !mainSuspended && !afterStartup) return;
        CancelBackgroundTrim();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        backgroundTrimCts = cts;
        // Watch input to this window only during the one startup pass. Activity on another
        // desktop or in another application should not keep our startup buffers alive.
        var root = afterStartup && !mainSuspended ? Window.Content : null;
        Microsoft.UI.Xaml.Input.PointerEventHandler pointer = (_, _) => cts.Cancel();
        Microsoft.UI.Xaml.Input.KeyEventHandler key = (_, _) => cts.Cancel();
        try
        {
            root?.AddHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, pointer, true);
            root?.AddHandler(Microsoft.UI.Xaml.UIElement.PointerMovedEvent, pointer, true);
            root?.AddHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, pointer, true);
            root?.AddHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent, key, true);
            if (mainSuspended && HasActiveWork) await WaitForHiddenWorkAsync(cts.Token);
            await Bootstrap.MemoryReclaimer.TrimSettledAsync(
                () => CanTrimIdleMemory() && (mainSuspended || afterStartup),
                ReleaseHiddenResources, cts.Token, delayMs);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception error) { LogWarning("App.Idle", error); }
        finally
        {
            root?.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, pointer);
            root?.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerMovedEvent, pointer);
            root?.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerWheelChangedEvent, pointer);
            root?.RemoveHandler(Microsoft.UI.Xaml.UIElement.KeyDownEvent, key);
            if (ReferenceEquals(backgroundTrimCts, cts)) backgroundTrimCts = null;
        }
    }

    // Observe work already in progress without starting modules or polling the dispatcher.
    // Restoring the window cancels only the wait, never a user operation.
    private static async Task WaitForHiddenWorkAsync(CancellationToken token)
    {
        Task?[] running =
        [
            Workspace.PendingLoad, CopyInput.PendingLoad, conversionInput.PendingLoad, namingInput.PendingLoad,
            LoadedCopy?.WaitForIdleAsync(), LoadedNaming?.WaitForIdleAsync(), LoadedCleanup?.PendingWork,
            LoadedSpace?.WaitForScanAsync(token), ((MainWindow)Window).WorkspacePage?.DuplicateWork,
            LoadedConversion?.RunCommand.ExecutionTask, LoadedConversion?.BuildPlanCommand.ExecutionTask,
            LoadedEngineSettings?.DownloadVideoCommand.ExecutionTask, LoadedEngineSettings?.DownloadOfficeCommand.ExecutionTask
        ];
        try { await Task.WhenAll(running.OfType<Task>().Where(t => !t.IsCompleted)).WaitAsync(token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
    }

    private void ReleaseHiddenResources()
    {
        if (!mainSuspended) return;
        ((MainWindow)Window).SetBackdropActive(false);
        ((MainWindow)Window).WorkspacePage?.ReleaseIdleCache();
        trayDrop?.ReleaseHiddenTarget();
        Features.Preview.FileThumbnail.ReleaseIdleCache();
    }

    private bool CanTrimIdleMemory() =>
        !closing && !HasActiveWork && trayDrop?.BlocksIdle != true && indexRuntime?.IsUpdating != true && launcher is null && trayMenu is null &&
        globalQuickLook is not { IsShown: true } && locksmithWindows.Count == 0 && floatingShelf?.BlocksIdle != true &&
        !SettingsDialog.IsOpen;

    private async Task HandleTrayAsync(TrayCommand command)
    {
        if (closing || decidingClose) return;
        try
        {
            if (command == TrayCommand.Exit) { await RequestExitAsync(forceQuit: true); return; }
            if (command == TrayCommand.Launcher) { ToggleLauncher(); return; }
            if (command is TrayCommand.ShowShelf or TrayCommand.HideShelf)
            {
                floatingShelf?.SetTrayVisibility(command == TrayCommand.ShowShelf);
                return;
            }
            bool opensSettings = command is TrayCommand.Settings or TrayCommand.Index or TrayCommand.ShelfSettings;
            if (opensSettings)
            {
                await RetireTrayBeforeSettingsAsync();
                if (closing || decidingClose) return;
            }
            var workspace = RestoreMain();
            await workspace.WaitUntilLoadedAsync(lifetime.Token);
            if (closing) return;
            if (command == TrayCommand.Staging) workspace.ShowStaging();
            if (opensSettings)
                await workspace.OpenSettingsAsync(initialPage: command == TrayCommand.Index ? "search" : command == TrayCommand.ShelfSettings ? "shelf" : null);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception e) { ReportFailure(e); }
    }

    private async Task ActivatePathsAsync(IReadOnlyList<string> paths)
    {
        if (closing) return;
        try
        {
            if (paths.Count == 0) { RestoreMain(); return; }
            await collectionsLoading;
            if (closing) return;
            var dest = Preferences.Current.DropTarget;
            if (dest == DropDestination.SilentStaging)
                await Workspace.QueueImportPathsAsync(paths, inputLifetime.Token);
            else
            {
                var page = RestoreMain();
                await page.WaitUntilLoadedAsync(inputLifetime.Token);
                await page.ImportExternalAsync(paths, dest);
            }
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) { ReportFailure(error); }
    }

    private async Task<bool> ShouldExitAsync(bool forceQuit)
    {
        var s = Preferences.Current;
        if (!forceQuit)
        {
            var action = s.CloseAction;
            if (action == CloseBehavior.Ask)
            {
                bool tray = shell?.TrayAvailable == true;
                var answer = await ConfirmCloseAsync(InterfaceText.Get("关闭主窗口", "Close main window"),
                    tray ? InterfaceText.Get("最小化到托盘后，纸鸢会继续在后台运行。", "FileKite can keep running in the system tray.")
                        : InterfaceText.Get("系统托盘不可用。要退出纸鸢吗？", "The system tray is unavailable. Quit FileKite?"),
                    tray ? InterfaceText.Get("最小化到托盘", "Minimize to tray") : InterfaceText.Get("退出纸鸢", "Quit FileKite"),
                    tray ? InterfaceText.Get("退出纸鸢", "Quit FileKite") : "");
                if (answer == ContentDialogResult.None) return false;
                action = tray && answer == ContentDialogResult.Primary ? CloseBehavior.Tray : CloseBehavior.Exit;
            }
            if (action == CloseBehavior.Tray && shell?.TrayAvailable == true)
            {
                await SaveWindowPlacementAsync();
                HideMainWindowToTray();
                return false;
            }
        }
        return !s.ConfirmBusyExit || !HasActiveWork || await ConfirmCloseAsync(
            InterfaceText.Get("退出纸鸢", "Quit FileKite"),
            InterfaceText.Get("仍有后台任务。退出会取消这些任务，是否继续？", "Background tasks are running. Cancel them and quit?"),
            InterfaceText.Get("取消任务并退出", "Cancel tasks and quit")) == ContentDialogResult.Primary;
    }

    private async Task SaveWindowPlacementAsync()
    {
        if (placement is null) return;
        try { await placement.SaveAsync(Window.AppWindow); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
        {
            ReportFailure(error);
        }
    }

    private static async Task<ContentDialogResult> ConfirmCloseAsync(string title, string body, string primary, string secondary = "")
    {
        var owner = RestoreMain();
        if (owner.XamlRoot is not { } root ||
            Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child is ContentDialog))
            return ContentDialogResult.None;
        var dialog = new ContentDialog
        {
            XamlRoot = root, RequestedTheme = owner.ActualTheme,
            Title = title, Content = body, PrimaryButtonText = primary, SecondaryButtonText = secondary,
            CloseButtonText = InterfaceText.Get("取消", "Cancel"), DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync();
    }

    private static async Task<bool> ConfirmExitWithUnsavedCollectionsAsync() =>
        await ConfirmCloseAsync(InterfaceText.Get("文件列表尚未保存", "Unsaved file lists"),
            InterfaceText.Get("部分文件引用或分组未能保存。退出将放弃未保存的改动，取消可返回工作区重试。",
                "Some references or groups were not saved. Quitting discards those changes. Cancel to retry."),
            InterfaceText.Get("放弃改动并退出", "Discard changes and quit")) == ContentDialogResult.Primary;

    private bool HasActiveWork => Jobs.HasRunningJobs || LoadedCopy?.IsBusy == true || LoadedConversion?.IsBusy == true || LoadedNaming?.IsBusy == true ||
        LoadedCleanup?.IsBusy == true || LoadedSpace?.IsBusy == true || LoadedEngineSettings?.IsBusy == true || Search.IsBusy || Workspace.IsLoading ||
        CopyInput.IsLoading || conversionInput.IsLoading || namingInput.IsLoading ||
        ((MainWindow)Window).WorkspacePage?.IsProcessingDuplicates == true;

    private void OnBatchCompleted(object? sender, BatchCompletion result)
    {
        if (closing) return;
        if (mainSuspended) _ = ScheduleBackgroundTrimAsync(1200);
        if (result.Behavior == CompletionBehavior.Tray && (!Window.AppWindow.IsVisible || GetForegroundWindow() != WindowHandle))
            shell?.Notify(InterfaceText.Get("批处理完成", "Batch complete"), result.Summary);
        if (result.Behavior == CompletionBehavior.OpenFolder)
            foreach (var directory in result.OutputDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
                try { if (Directory.Exists(directory)) Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose(); }
                catch (Exception error) { ReportFailure(error); }
    }

    private async Task RunStartupMaintenanceAsync()
    {
        var currentPrefs = Preferences.Current;
        await Task.Run(() =>
        {
            // Migrate the legacy Run value and refresh the path when an unpackaged build moves.
            try { DesktopShell.SetLoginStartup(currentPrefs.StartAtLogin); } catch (Exception error) { ReportFailure(error); }
            if (currentPrefs.ExplorerMenu)
                try { SetExplorerMenu(currentPrefs); } catch (Exception error) { ReportFailure(error); }
        });
        try { await SettingsOperations.PruneExpiredAsync(); } catch (Exception e) { ReportFailure(e); }
        try
        {
            if (Version.TryParse(SettingsOperations.AppVersion, out var installed))
                Infrastructure.Updates.ReleaseDownload.PruneOldPackages(ProfileDirectory, removeAtOrBelow: installed);
        }
        catch (Exception e) { ReportFailure(e); }
        try
        {
            if (Preferences.Current.AutoSyncAiClients)
            {
                var mcpExe = Path.Combine(AppContext.BaseDirectory, "FileKite.McpServer.exe");
                if (File.Exists(mcpExe))
                    await Task.Run(() => new Infrastructure.Mcp.McpClientIntegrator(mcpExe, ProfileDirectory).SyncOutdatedConnected());
            }
        }
        catch (Exception e) { LogWarning("AiClientAutoSync", e); }
    }


    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
}
