using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace FileAssistant.App;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private static Features.Workspace.WorkspaceViewModel conversionInput = null!, namingInput = null!;
    private Indexing.Windows.SharedIndexEngine? indexRuntime;
    private Mutex? instanceMutex;
    private bool closing;
    private bool closed;
    public static Core.Settings.AppPreferences Preferences { get; private set; } = null!;
    internal static Infrastructure.FileSystem.CopyService CopyService { get; private set; } = null!;
    internal static Infrastructure.FileSystem.NamingService NamingService { get; private set; } = null!;
    internal static Infrastructure.Persistence.BatchPresetStore Presets { get; private set; } = null!;
    internal static string ProfileDirectory { get; private set; } = Core.AppProfile.Directory;
    internal static Indexing.Windows.SharedIndexEngine? Index => ((App)Current).indexRuntime;
    private Core.Settings.AppSettings applied = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource inputLifetime = new();
    private Task indexWarmup = Task.CompletedTask;
    internal static CancellationToken InputStopping => ((App)Current).inputLifetime.Token;
    private Task collectionsLoading = Task.CompletedTask;
    private Task activations = Task.CompletedTask;
    private Bootstrap.TrayFileDrop? trayDrop;
    private Infrastructure.Windows.DesktopShell? shell;
    private Bootstrap.WindowPlacementStore? placement;
    private bool decidingClose;
    private Task startupMaintenance = Task.CompletedTask;
    internal static CancellationToken Stopping => ((App)Current).lifetime.Token;
    public static Features.Workspace.WorkspaceViewModel Workspace { get; private set; } = null!;
    public static Features.Workspace.WorkspaceViewModel CopyInput { get; private set; } = null!;
    public static Features.Search.SearchViewModel Search { get; private set; } = null!;
    public static Core.Engines.IFileProcessingService FileProcessing { get; private set; } = null!;
    private static Lazy<Features.Convert.ConversionViewModel> conversion = null!;
    public static Features.Convert.ConversionViewModel Conversion => conversion.Value;
    internal static Features.Convert.ConversionViewModel? LoadedConversion => conversion.IsValueCreated ? Conversion : null;
    private static Lazy<Features.Organize.CopyViewModel> copy = null!;
    public static Features.Organize.CopyViewModel Copy => copy.Value;
    internal static Features.Organize.CopyViewModel? LoadedCopy => copy.IsValueCreated ? Copy : null;
    private static Lazy<Features.CreateOrRename.NamingViewModel> naming = null!;
    public static Features.CreateOrRename.NamingViewModel Naming => naming.Value;
    internal static Features.CreateOrRename.NamingViewModel? LoadedNaming => naming.IsValueCreated ? Naming : null;
    private static Lazy<Features.SpaceAnalysis.SpaceAnalysisViewModel> space = null!;
    public static Features.SpaceAnalysis.SpaceAnalysisViewModel Space => space.Value;
    internal static Features.SpaceAnalysis.SpaceAnalysisViewModel? LoadedSpace => space.IsValueCreated ? Space : null;
    private static Lazy<Features.Cleanup.CleanupViewModel> cleanup = null!;
    public static Features.Cleanup.CleanupViewModel Cleanup => cleanup.Value;
    internal static Features.Cleanup.CleanupViewModel? LoadedCleanup => cleanup.IsValueCreated ? Cleanup : null;
    internal static Core.Features.Cleanup.ICleanupService FileLockService { get; private set; } = null!;
    public static Features.Outputs.OutputsViewModel Outputs { get; private set; } = null!;
    public static Features.Tasks.ProcessingJobsViewModel Jobs { get; private set; } = null!;
    private static Lazy<Features.Settings.EnginesViewModel> engineSettings = null!;
    public static Features.Settings.EnginesViewModel EngineSettings => engineSettings.Value;
    internal static Features.Settings.EnginesViewModel? LoadedEngineSettings => engineSettings.IsValueCreated ? EngineSettings : null;
    public static Features.Settings.AppearanceViewModel Appearance { get; private set; } = null!;
    internal static Features.Settings.PaneWidthPreferences PaneWidths { get; private set; } = null!;
    /// <summary>
    /// The main application window. Use <c>App.Window</c> from any class that needs
    /// the window reference (for dialogs, pickers, interop, etc.).
    /// </summary>
    public static Window Window { get; private set; } = null!;

    /// <summary>
    /// The UI thread dispatcher. Use <c>App.DispatcherQueue</c> to marshal calls
    /// to the UI thread. Fully qualified to avoid CS0104 ambiguity with
    /// <see cref="Windows.System.DispatcherQueue"/>.
    /// </summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    /// <summary>
    /// The native window handle (HWND). Use for file pickers,
    /// <c>DataTransferManager</c>, and any WinRT interop that requires
    /// <c>InitializeWithWindow</c>.
    /// </summary>
    public static nint WindowHandle =>
        WinRT.Interop.WindowNative.GetWindowHandle(Window);

    /// <summary>
    /// Initializes the singleton application object.
    /// </summary>
    public App()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        InitializeComponent();
        UnhandledException += (_, error) =>
        {
            ReportFailure(error.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, error) =>
        {
            if (error.ExceptionObject is Exception ex) ReportFailure(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, error) =>
        {
            ReportFailure(error.Exception);
            error.SetObserved();
        };
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
#if SHARED_INDEX_TRIAL
        const bool indexTrial = true;
#else
        const bool indexTrial = false;
#endif
        var instance = Infrastructure.Windows.InstanceActivation.GetInstanceName(
            identity.User!.Value, Core.AppProfile.OverrideDirectory, indexTrial);
        instanceMutex = new Mutex(false, @"Local\" + instance + ".App");
        bool ownsInstance;
        try { ownsInstance = instanceMutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsInstance = true; }
        if (!ownsInstance)
        {
            if (!BackgroundLaunch)
            {
                bool activatedExisting = false;
                try
                {
                    await new Infrastructure.Windows.InstanceActivation(instance).SendAsync(LaunchArguments(), CancellationToken.None);
                    activatedExisting = true;
                }
                catch (Exception e)
                {
                    // Previous owner may be shutting down after closing its activation pipe.
                    // Wait briefly to take over the mutex instead of failing to launch.
                    try { ownsInstance = instanceMutex.WaitOne(TimeSpan.FromSeconds(5)); }
                    catch (AbandonedMutexException) { ownsInstance = true; }
                    if (!ownsInstance) ReportFailure(e);
                }
                if (activatedExisting)
                {
                    instanceMutex.Dispose();
                    Exit();
                    return;
                }
            }
            if (!ownsInstance)
            {
                instanceMutex.Dispose();
                Exit();
                return;
            }
        }
        var inbox = new Infrastructure.Windows.ExplorerActivationQueue();
        var initial = LaunchArguments();
        var initialAction = Core.Settings.ExplorerActivation.Parse(initial)?.Action;
        bool standaloneLaunch = initialAction == Core.Settings.ExplorerAction.Unlock;
        if (initial.Length > 0 && !BackgroundLaunch) inbox.Post(initial);
        activations = new Infrastructure.Windows.InstanceActivation(instance).ListenAsync(inbox.Post, ReportFailure, lifetime.Token);
        Indexing.LocalSearchFiles.PdfTextExtractor = Infrastructure.Engines.Pdf.PdfSearchTextExtractor.Extract;
        var helper = Path.Combine(AppContext.BaseDirectory, "FileAssistant.SpaceScan.exe");
        indexRuntime = new Indexing.Windows.SharedIndexEngine(Path.Combine(Core.AppProfile.Directory, "Indexes"), helper,
            settings: () => Preferences?.Current ?? new()) { MaintainIndexStorage = true, IdleMaintenanceDelay = TimeSpan.FromSeconds(90) };
        await InitializeWorkspaceAsync(Core.AppProfile.Directory, indexRuntime, indexRuntime);
        try
        {
            CreateWorkspaceWindow();
            if (!BackgroundLaunch && !standaloneLaunch) ((MainWindow)Window).LoadWorkspace();
            ObserveIndex(indexRuntime);
            placement = new(ProfileDirectory);
            await placement.RestoreAsync(Window.AppWindow);
            placement.Observe(Window.AppWindow);
            mainSuspended = BackgroundLaunch || standaloneLaunch;
            UpdateIndexActivity();
            Window.Activated += OnMainActivationChanged;
            Window.AppWindow.Changed += (w, change) =>
            {
                placement.Observe(w);
                if (change.DidVisibilityChange || change.DidPresenterChange || change.DidSizeChange)
                    UpdateWindowActivity();
            };
            InstallDesktopShell();
            collectionsLoading = LoadCollectionsStaggeredAsync(lifetime.Token);
            activationDispatch = inbox.RunAsync(DispatchExplorerAsync, lifetime.Token);
            Window.AppWindow.Closing += OnWindowClosing;
            StartUpdateChecks();
            if (!standaloneLaunch && Preferences.Current.PrewarmIndex)
                indexWarmup = WarmIndexAsync(waitForFrame: !BackgroundLaunch);
            if (!BackgroundLaunch && !standaloneLaunch) { Window.Activate(); CheckUpdatesWhenDue(); }
            else if (standaloneLaunch) Window.Activated += WarmAfterUnlockLaunch;

        }
        catch (Exception ex)
        {
            var directory = Path.Combine(ProfileDirectory, "Logs");
            try { Directory.CreateDirectory(directory); File.AppendAllText(Path.Combine(directory, "app-errors.log"), $"{DateTimeOffset.Now:O}\n{ex}\n"); }
            catch (Exception) { }
            throw;
        }
        startupMaintenance = Task.WhenAll(RunStartupMaintenanceAsync(),
            ReleaseStartupBuffersAsync(collectionsLoading, indexWarmup, lifetime.Token));
    }

    private async Task LoadCollectionsStaggeredAsync(CancellationToken stop)
    {
        await Workspace.LoadCollectionAsync();
        try { await Task.Delay(250, stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        await Task.WhenAll(CopyInput.LoadCollectionAsync(), conversionInput.LoadCollectionAsync(), namingInput.LoadCollectionAsync());
    }

    private void WarmAfterUnlockLaunch(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated) return;
        Window.Activated -= WarmAfterUnlockLaunch;
        if (!closing && Preferences.Current.PrewarmIndex) indexWarmup = WarmIndexAsync(waitForFrame: true);
    }

    private async Task ReleaseStartupBuffersAsync(Task collections, Task warmup, CancellationToken stop)
    {
        try
        {
            await collections.WaitAsync(stop);
            // A warm start opens the saved indexes after the first frame. Reclaim only once
            // after that work, so it doesn't immediately fault the startup pages back in.
            await warmup.WaitAsync(stop);
            await ScheduleBackgroundTrimAsync(2500, afterStartup: true);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private void OnWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs e)
    {
        if (closed) return;
        e.Cancel = true;
        DispatcherQueue.TryEnqueue(() => _ = RequestExitAsync(forceQuit: false));
    }

    private Task RequestExitAsync(bool forceQuit) => ExitGracefullyAsync(forceQuit, launchUpdater: null);

    private async Task ExitGracefullyAsync(bool forceQuit, Action? launchUpdater)
    {
        if (closing || decidingClose) return;
        decidingClose = true;
        try
        {
            if (launchUpdater is null && !await ShouldExitAsync(forceQuit)) return;
        }
        catch (Exception error) { ReportFailure(error); return; }
        finally { decidingClose = false; }
        closing = true;
        Controls.WorkspaceToast.DismissImmediate();
        CancelBackgroundTrim();
        foreach (var window in locksmithWindows.ToArray()) window.Close();
        trayMenu?.HideForShutdown();
        inputLifetime.Cancel();
        Search.Deactivate();
        Workspace.CancelLoadingCommand.Execute(null);
        CopyInput.CancelLoadingCommand.Execute(null);
        conversionInput.CancelLoadingCommand.Execute(null);
        LoadedConversion?.CancelCommand.Execute(null);
        LoadedCopy?.CancelCommand.Execute(null);
        namingInput.CancelLoadingCommand.Execute(null);
        LoadedNaming?.CancelCommand.Execute(null);
        // Migration owns the source/target switch. Wait for the engine's commit or rollback before exit.
        var migrationStopping = Task.WhenAll(Jobs.Items.Where(job => job.RequiresShutdownWait && job.IsRunning)
            .ToArray().Select(job => job.CancelAndWaitAsync()));
        var duplicatesStopping = ((MainWindow)Window).WorkspacePage?.StopDuplicatesAsync();
        var spaceStopping = LoadedSpace?.StopAsync();
        var cleanupStopping = LoadedCleanup?.StopAsync();
        LoadedEngineSettings?.CancelCommand.Execute(null);
        try
        {
            await SaveWindowPlacementAsync();
            Window.AppWindow.Hide();
            var completing = new Task?[] { LoadedConversion?.RunCommand.ExecutionTask, LoadedConversion?.BuildPlanCommand.ExecutionTask,
                LoadedCopy?.RunCommand.ExecutionTask, LoadedCopy?.BuildPlanCommand.ExecutionTask, LoadedCopy?.WaitForIdleAsync(),
                LoadedNaming?.WaitForIdleAsync(), duplicatesStopping, spaceStopping, migrationStopping, cleanupStopping, LoadedEngineSettings?.DownloadVideoCommand.ExecutionTask,
                LoadedEngineSettings?.DownloadOfficeCommand.ExecutionTask, collectionsLoading, inlineRename };
            // One failed or cancelled job must not bypass the other shutdown work and the collection flush.
            try { await Task.WhenAll(completing.OfType<Task>()); }
            catch (OperationCanceledException) { }
            catch (Exception error) { ReportFailure(error); }
            await launcherPathUpdate;
            await Task.WhenAll(Workspace.FlushCollectionAsync(), CopyInput.FlushCollectionAsync(), conversionInput.FlushCollectionAsync(), namingInput.FlushCollectionAsync());
            if ((Workspace.HasUnsavedCollection || CopyInput.HasUnsavedCollection || conversionInput.HasUnsavedCollection || namingInput.HasUnsavedCollection) &&
                (launchUpdater is not null || !await ConfirmExitWithUnsavedCollectionsAsync()))
            {
                ResumeAfterFailedClose();
                return;
            }
            await Search.FlushPreferencesAsync();
            await Appearance.FlushPreferencesAsync();
            await PaneWidths.FlushAsync();
            await Preferences.FlushAsync();
            if (LoadedSpace is { } loadedSpace) await loadedSpace.ReleaseIndexViewAsync();
            // Hand off only after settings and collections have been flushed successfully.
            launchUpdater?.Invoke();
            try
            {
                try { await lifetime.CancelAsync(); }
                catch (Exception error) { ReportFailure(error); }
                await Task.WhenAll(activations, activationDispatch, startupMaintenance, shortcutUpdates);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            finally
            {
                if (indexRuntime is not null)
                {
                    try { await indexRuntime.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
                    catch (TimeoutException) { }
                }
            }
        }
        catch (Exception error)
        {
            ReportFailure(error);
            if (!lifetime.IsCancellationRequested) { ResumeAfterFailedClose(); return; }
        }
        launcher?.Release();
        DisposeFloatingShelf();
        DisposeWheel();
        DisposeGlobalQuickLook();
        DisposeDoubleCtrlHook();
        trayDrop?.Dispose();
        shell?.Dispose();
        closed = true;
        instanceMutex?.ReleaseMutex();
        instanceMutex?.Dispose();
        inputLifetime.Dispose();
        if (Window is MainWindow main) main.ReleaseThemeHandlers();
        // All application state is flushed. WinUI can fail-fast while destroying a tray input site
        // after a settings dialog, even when Application.Exit() owns the window teardown.
        if (trayMenu is null) Window.Close();
        else Environment.Exit(0);
    }

    private void ResumeAfterFailedClose()
    {
        inputLifetime.Dispose();
        inputLifetime = new();
        closing = false;
        RestoreMain();
        trayMenu?.RetireWhenIdle();
        ((MainWindow)Window).WorkspacePage?.RestoreDuplicatesAfterFailedClose();
    }

    internal static int IndexRevision { get; private set; }

    internal Task ReleaseUnusedMemoryAsync(bool deep = false)
    {
        ReleaseIdleLauncher();
        ReleaseIdleTrayMenu();
        ((MainWindow)Window).WorkspacePage?.ReleaseIdleCache();
        Features.Preview.FileThumbnail.ReleaseIdleCache();
        Controls.ShellIconLoader.ReleaseCache();
        return Bootstrap.MemoryReclaimer.TrimAsync(compactLoh: deep, trimWorkingSet: deep, token: Stopping);
    }

    private void ObserveIndex(Indexing.Windows.SharedIndexEngine engine)
    {
        engine.Changed += root => DispatcherQueue.TryEnqueue(() =>
        {
            if (closing) return;
            IndexRevision++;
            Search.IndexChanged(root);
            LoadedSpace?.IndexChanged(root);
            trayMenu?.InvalidateIndex();
            // An idle sync can map large pages. Small journal commits do not justify another trim.
            if (mainSuspended && indexWarmup.IsCompleted && backgroundTrimCts is null &&
                Bootstrap.MemoryReclaimer.ShouldReclaimAfterSync())
                _ = ScheduleBackgroundTrimAsync(1800);
        });
    }

    private static void CreateWorkspaceWindow()
    {
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Window = new MainWindow();
    }

    private async Task InitializeWorkspaceAsync(string profile, Core.Abstractions.IFileSearch searchService,
        Core.Features.SpaceAnalysis.ISpaceScanner scanner)
    {
        ProfileDirectory = profile;
        Presets = new(Path.Combine(profile, "batch-presets.json"));
        Preferences = new(new Infrastructure.Persistence.JsonSettingsStore(Path.Combine(profile, "settings-v6.json")));
        Appearance = new(new Infrastructure.Persistence.JsonSettingsStore(Path.Combine(profile, "appearance-settings.json")));
        PaneWidths = new(new Infrastructure.Persistence.JsonSettingsStore(Path.Combine(profile, "pane-widths.json")));
        var finishImportTask = Features.Settings.SettingsOperations.FinishInterruptedImportAsync();
        await Task.WhenAll(Appearance.LoadPreferencesAsync(), PaneWidths.LoadAsync());
        await Preferences.LoadAsync(new() { Mode = (Core.Settings.AppearanceMode)(int)Appearance.Style,
            Palette = Appearance.IsLightStyle ? "sand" : "charcoal", TopNavigation = Appearance.IsTopNavigation });
        Appearance.Connect(Preferences);
        Jobs = new();
        var inputReader = new Infrastructure.FileSystem.FileInputReader();
        var collectionsDirectory = Path.Combine(profile, "Collections");
        Workspace = new(inputReader, Features.Workspace.WorkspaceInputPurpose.Staging,
            new Infrastructure.Persistence.JsonFileCollectionStore(Path.Combine(collectionsDirectory, "staging.json")));
        CopyInput = new(inputReader, Features.Workspace.WorkspaceInputPurpose.Copy,
            new Infrastructure.Persistence.JsonFileCollectionStore(Path.Combine(collectionsDirectory, "copy.json")));
        var paths = Infrastructure.Engines.EnginePaths.Installed with { Preferences = () => Preferences.Current };
        FileProcessing = new Infrastructure.Engines.LocalFileProcessingService(paths, Jobs.Slots);
        engineSettings = new(() =>
        {
            var model = new Features.Settings.EnginesViewModel(FileProcessing, new Infrastructure.Engines.EnginePackageInstaller(Infrastructure.Engines.EnginePaths.ExtensionsDirectory),
                Infrastructure.Engines.EnginePackageCatalog.Ffmpeg, Infrastructure.Engines.EnginePackageCatalog.LibreOffice);
            model.AvailabilityChanged += (_, _) => LoadedConversion?.RefreshCapabilities();
            return model;
        });
        Outputs = new(new Infrastructure.Windows.WindowsFileInteraction());
        CopyService = new(Path.Combine(profile, "CopyRecovery"));
        NamingService = new(Path.Combine(profile, "NamingRecovery"));
        copy = new(() =>
        {
            var model = new Features.Organize.CopyViewModel(CopyService, CopyInput, Outputs, Jobs);
            model.ApplyDefaults(null, Preferences.Current);
            model.OutputsRequested += ShowOutputs;
            model.PathsChanged += SynchronizePathChanges;
            return model;
        });
        conversionInput = new(inputReader, Features.Workspace.WorkspaceInputPurpose.Conversion,
            new Infrastructure.Persistence.JsonFileCollectionStore(Path.Combine(collectionsDirectory, "conversion.json")));
        conversion = new(() =>
        {
            var model = new Features.Convert.ConversionViewModel(FileProcessing, conversionInput, Outputs, Jobs, deferCapabilityProbe: true);
            model.ApplyDefaults(null, Preferences.Current);
            model.OutputsRequested += ShowOutputs;
            model.EngineManagementRequested += async (_, _) =>
            {
                if (((MainWindow)Window).WorkspacePage is { } page) await page.OpenSettingsAsync(selectEngines: true);
            };
            return model;
        });
        namingInput = new(inputReader, Features.Workspace.WorkspaceInputPurpose.Rename, new Infrastructure.Persistence.JsonFileCollectionStore(Path.Combine(collectionsDirectory, "rename.json")));
        naming = new(() =>
        {
            var model = new Features.CreateOrRename.NamingViewModel(NamingService, namingInput, Outputs, Jobs, new Infrastructure.FileSystem.DirectoryContentReader(), new Infrastructure.Windows.WindowsFileInteraction());
            model.ApplyDefaults(null, Preferences.Current);
            model.OutputsRequested += ShowOutputs;
            model.PathsChanged += SynchronizePathChanges;
            model.FilesRemoved += SynchronizeRemovedPaths;
            return model;
        });
        static void ShowOutputs(object? sender, int task)
        {
            Outputs.TaskId = task;
            ((MainWindow)Window).WorkspacePage?.NavigateTo("outputs");
        }
        space = new(() =>
        {
            var model = new Features.SpaceAnalysis.SpaceAnalysisViewModel(scanner, new Infrastructure.Windows.WindowsSpaceRecycler(() => WindowHandle),
                new Infrastructure.Windows.WindowsFileInteraction(), Core.BundledLayout.AppDirectory,
                preferences: () => Preferences.Current,
                baselines: new Infrastructure.FileSystem.SpaceBaselineStore(Path.Combine(profile, "SpaceSnapshots"))) { JobQueue = Jobs };
            model.FilesRemoved += SynchronizeRemovedPaths;
            model.PauseLiveRefresh(mainSuspended);
            return model;
        });
        duplicatesRemoved += SynchronizeRemovedPaths;
        FileLockService = new Infrastructure.Cleanup.CleanupService(Path.Combine(AppContext.BaseDirectory, "FileAssistant.CleanupHost.exe"));
        cleanup = new(() =>
        {
            var model = new Features.Cleanup.CleanupViewModel(FileLockService, Jobs);
            model.ApplyDefaults(null, Preferences.Current);
            model.FilesRemoved += SynchronizeRemovedPaths;
            model.FilesRequested += (_, _) => ((MainWindow)Window).WorkspacePage?.NavigateTo("cleanup");
            model.SoftwareChanged += (_, _) => { if (!closing) _ = LoadedSpace?.RefreshAfterCleanupAsync(); Search.FilePathsChanged(); };
            return model;
        });
        void SynchronizeRemovedPaths(object? sender, IReadOnlyList<string> removed)
        {
            if (removed.Count == 0) return;
            var reason = ReferenceEquals(sender, LoadedSpace) ? "已移入回收站，原路径已失效。" : null;
            foreach (var input in new[] { Workspace, CopyInput, conversionInput, namingInput }) input.ApplyPathChanges([], removed, reason);
            Outputs.ApplyPathChanges([], removed);
            Search.FilePathsChanged(removed: removed);
            UpdateLauncherPaths([], removed);
            if (!ReferenceEquals(sender, LoadedCleanup)) LoadedCleanup?.ApplyPathChanges([], removed);
            if (!closing && !ReferenceEquals(sender, LoadedSpace)) _ = LoadedSpace?.ApplyPathChangesAsync(removed: removed);
        }
        Search = new(searchService, () => Workspace.SearchEntries, async files =>
            await Features.FileInput.FileCollectionDialogs.ImportAsync(Workspace, Core.Features.FileCollections.FileCollectionBundle.FromFiles(files), (Microsoft.UI.Xaml.FrameworkElement)Window.Content)
                ?? new([], "已取消加入暂存区。"), new Infrastructure.Windows.WindowsFileInteraction(),
            new Infrastructure.Persistence.JsonSettingsStore(Path.Combine(profile, "search-settings.json")),
            new Infrastructure.FileSystem.DirectoryContentReader(), preferences: () => Preferences.Current)
            { InputDispatcher = SynchronizationContext.Current };
        await Search.LoadPreferencesAsync();
        try { await finishImportTask; }
        catch (Exception e) { ReportFailure(e); }
        if (!Preferences.HasDocument && Search.LoadIndexOnDemand)
            await Preferences.UpdateAsync(s => s with { PrewarmIndex = false });
        ApplyPreferences(initial: true);
        Preferences.Changed += (_, _) => ApplyPreferences(initial: false);
        Search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Search.LoadIndexOnDemand) && Search.LoadIndexOnDemand == Preferences.Current.PrewarmIndex)
                _ = SavePreferenceAsync(s => s with { PrewarmIndex = !Search.LoadIndexOnDemand });
        };
        Jobs.BatchCompleted += OnBatchCompleted;
    }

    private async Task WarmIndexAsync(bool waitForFrame)
    {
        try
        {
            if (waitForFrame)
            {
                var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Rendered(object? sender, RenderedEventArgs args) => firstFrame.TrySetResult();
                CompositionTarget.Rendered += Rendered;
                try { await firstFrame.Task.WaitAsync(lifetime.Token); }
                finally { CompositionTarget.Rendered -= Rendered; }
            }
            var engine = indexRuntime!;
            if (await Task.Run(engine.HasSavedVolumeIndex, lifetime.Token).ConfigureAwait(false))
                await Task.Delay(TimeSpan.FromSeconds(3), lifetime.Token).ConfigureAwait(false);
            await engine.EnsureReadyAsync(null, lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception) { /* The search view presents the retained failure and an explicit retry. */ }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
}
