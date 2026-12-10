using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.SpaceAnalysis;
using FileAssistant.App.Resources;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace FileAssistant.App.Features.Workspace;

public sealed partial class WorkspacePage : Page
{
    private const string RailWidthPreferenceKey = "Workspace.NavigationRail";
    private const double ExpandedRailWidth = 192;
    private const double EnglishExpandedRailWidth = 216;
    private const double MinimumExpandedRailWidth = 156;
    private const double MaximumExpandedRailWidth = 320;
    private const double CompactRailWidth = 56;
    private static readonly string[] PageOrder = ["workspace", "search", "convert", "naming", "organize", "space", "duplicates", "cleanup", "outputs"];

    public UIElement TitleBarElement => WorkspaceTitleBar;
    public WorkspaceViewModel ViewModel => App.Workspace;
    public WorkspaceViewModel CopyViewModel => App.CopyInput;
    public Outputs.OutputsViewModel Outputs => App.Outputs;
    public Tasks.ProcessingJobsViewModel Jobs => App.Jobs;
    public AppearanceViewModel Appearance => App.Appearance;

    private SettingsDialog? settingsDialog;
    private SpaceAnalysisView? spacePanel;
    private Duplicates.DuplicateView? duplicatePanel;
    private Cleanup.CleanupView? cleanupPanel;
    private readonly DropTargetHighlight navDropHighlight = new();
    private readonly DispatcherQueueTimer navTransitionTimer;
    private readonly DispatcherQueueTimer indicatorTimer;
    private readonly DispatcherQueueTimer taskDoneResetTimer;
    private readonly DispatcherQueueTimer taskHoverOpenTimer;
    private readonly DispatcherQueueTimer taskHoverCloseTimer;
    private bool isPointerOverTaskTrigger;
    private bool isPointerOverTaskFlyout;
    private bool releasingMemory;
    private Action<double>? activeTransitionStep;
    private Action? activeTransitionComplete;
    private long transitionStartTicks;
    private double transitionDurationMs;
    private CompositionScopedBatch? modeBatch;
    private readonly List<(UIElement Element, Vector3KeyFrameAnimation Animation, Vector3 RestingValue)> modeTransforms = [];
    private long modeStart;
    private double modeDurationMs;
    private float modeFrom, modeTo;
    private long indicatorStartTicks;
    private double fromLeftIndicatorY, toLeftIndicatorY;
    private double fromTopIndicatorX, toTopIndicatorX, fromTopIndicatorW, toTopIndicatorW;
    private bool? userLeftRailCollapsed;
    private double? preferredRailWidth;
    private string currentPage = "workspace";
    private int lastStagingCount;
    private int lastOutputsCount;
    private bool wasRunningJobs;
    private bool isShowingTaskDone;
    private UIElement? hoveredDropNav;

    public WorkspacePage()
    {
        InitializeComponent();
        // When staging is the startup view, create it before the first layout pass.
        // Other startup modules can leave the file list uninstantiated until navigation.
        if (StartupPage() == "workspace" && FindName(nameof(StagingPanel)) is UIElement staging)
            staging.Visibility = Visibility.Visible;
        LeftRailResizeHandle.Translation = new System.Numerics.Vector3(0, 0, 12);
        ApplyBrand(App.Preferences.Current);

        navTransitionTimer = DispatcherQueue.CreateTimer();
        navTransitionTimer.Interval = TimeSpan.FromMilliseconds(8);
        navTransitionTimer.IsRepeating = true;
        navTransitionTimer.Tick += NavTransitionTimer_Tick;

        indicatorTimer = DispatcherQueue.CreateTimer();
        indicatorTimer.Interval = TimeSpan.FromMilliseconds(8);
        indicatorTimer.IsRepeating = true;
        indicatorTimer.Tick += IndicatorTimer_Tick;

        taskDoneResetTimer = DispatcherQueue.CreateTimer();
        taskDoneResetTimer.Interval = TimeSpan.FromSeconds(2.8);
        taskDoneResetTimer.IsRepeating = false;
        taskDoneResetTimer.Tick += (_, _) => ResetTaskIdleIcons();

        taskHoverOpenTimer = DispatcherQueue.CreateTimer();
        taskHoverOpenTimer.Interval = TimeSpan.FromMilliseconds(115);
        taskHoverOpenTimer.IsRepeating = false;
        taskHoverOpenTimer.Tick += (_, _) =>
        {
            if (isPointerOverTaskTrigger && !TaskCenterDialog.IsOpen && !SettingsDialog.IsOpen)
                ViewModel.IsQueueExpanded = true;
        };

        taskHoverCloseTimer = DispatcherQueue.CreateTimer();
        taskHoverCloseTimer.Interval = TimeSpan.FromMilliseconds(240);
        taskHoverCloseTimer.IsRepeating = false;
        taskHoverCloseTimer.Tick += (_, _) =>
        {
            if (isPointerOverTaskTrigger || isPointerOverTaskFlyout) return;
            if (HasNestedFlyoutOpenAboveTaskQueue())
            {
                taskHoverCloseTimer.Start();
                return;
            }
            ViewModel.IsQueueExpanded = false;
        };

        foreach (var trigger in new UIElement[] { LeftTasksButton, TopTasksButton })
        {
            trigger.PointerEntered += (_, _) =>
            {
                isPointerOverTaskTrigger = true;
                taskHoverCloseTimer.Stop();
                if (!ViewModel.IsQueueExpanded && !TaskCenterDialog.IsOpen && !SettingsDialog.IsOpen)
                    taskHoverOpenTimer.Start();
            };
            trigger.PointerExited += (_, _) =>
            {
                isPointerOverTaskTrigger = false;
                taskHoverOpenTimer.Stop();
                if (ViewModel.IsQueueExpanded) taskHoverCloseTimer.Start();
            };
        }
        TaskQueueScroll.PointerEntered += (_, _) => { isPointerOverTaskFlyout = true; taskHoverCloseTimer.Stop(); };
        TaskQueueScroll.PointerExited += (_, _) => { isPointerOverTaskFlyout = false; if (ViewModel.IsQueueExpanded) taskHoverCloseTimer.Start(); };

        foreach (var btn in AllNavigationButtons) WorkspaceMotion.AttachTactilePress(btn, 0.968f);
        foreach (var chrome in new UIElement[] { TitleMemoryReleaseButton, TitlePinButton, NavModeToggleButton, TitleAppearanceButton, TitleSettingsButton, LeftTasksButton, TopTasksButton })
            WorkspaceMotion.AttachTactilePress(chrome, 0.94f);

        Loaded += (_, _) =>
        {
            App.Window?.SetTitleBar(WorkspaceTitleBar);
            DialogDismiss.RegisterWindowRoot(this);
            preferredRailWidth = App.PaneWidths.GetWidth(RailWidthPreferenceKey);
            lastStagingCount = ViewModel.TotalReferenceCount;
            lastOutputsCount = Outputs.TotalCount;
            wasRunningJobs = Jobs.HasRunningJobs;

            ViewModel.PropertyChanged += QueueStateChanged;
            Outputs.PropertyChanged += OutputsChanged;
            Jobs.PropertyChanged += JobsChanged;
            Appearance.PropertyChanged += AppearanceChanged;

            App.PaneWidths.Reset += ResetRailWidth;
            WorkspaceLocalization.LanguageChanged += OnLanguageChanged;
            if (!initialModuleApplied)
            {
                initialModuleApplied = true;
                NavigateTo(StartupPage());
            }
            UpdateAppearanceGlyph();
            ApplyAlwaysOnTop(App.Preferences.Current.AlwaysOnTop);
            UpdateTaskTriggerVisuals();
            UpdateNavigationLayout(animate: false);
            WorkspaceMotion.AlignSingleLineInputs(StagingPanel);
            DispatcherQueue.TryEnqueue(() => UpdateSlidingIndicators(animate: false));
            UpdateTaskQueue();
        };
        Unloaded += (_, _) =>
        {
            StopTransition();
            StopModeMotion();
            indicatorTimer.Stop();
            taskDoneResetTimer.Stop();
            taskHoverOpenTimer.Stop();
            taskHoverCloseTimer.Stop();
            ViewModel.PropertyChanged -= QueueStateChanged;
            Outputs.PropertyChanged -= OutputsChanged;
            Jobs.PropertyChanged -= JobsChanged;
            Appearance.PropertyChanged -= AppearanceChanged;
            App.PaneWidths.Reset -= ResetRailWidth;
            WorkspaceLocalization.LanguageChanged -= OnLanguageChanged;
            navDropHighlight.Clear();
            TaskQueueFlyout.Hide();
        };
        ActualThemeChanged += (_, _) =>
        {
            UpdateAppearanceGlyph(animate: IsLoaded);
            ApplyAlwaysOnTop(App.Preferences.Current.AlwaysOnTop, animate: false);
            UpdateTaskTriggerVisuals();
            UpdateQueueLayout();
        };
        LeftNavigationScroll.ViewChanged += (_, _) => UpdateSlidingIndicators(animate: false);
        SizeChanged += (_, _) =>
        {
            UpdateQueueLayout();
            if (!navTransitionTimer.IsRunning) UpdateNavigationLayout(animate: false);
            UpdateSlidingIndicators(animate: false);
        };
        App.Conversion.OutputsRequested += (_, task) => { App.Outputs.TaskId = task; NavigateTo("outputs"); };
        App.Copy.OutputsRequested += (_, task) => { App.Outputs.TaskId = task; NavigateTo("outputs"); };
        App.Naming.OutputsRequested += (_, task) => { App.Outputs.TaskId = task; NavigateTo("outputs"); };
        App.Cleanup.FilesRequested += (_, _) => NavigateTo("cleanup");
        App.Conversion.EngineManagementRequested += async (_, _) => await OpenSettingsAsync(selectEngines: true);

        RebindShortcuts();
        AllowDrop = true;
        DragOver += External_DragOver;
        Drop += External_Drop;
    }

    private ToggleButton[] AllNavigationButtons =>
    [
        LeftWorkspaceNav, LeftSearchNav, LeftConversionNav, LeftNamingNav, LeftCopyNav, LeftSpaceNav, LeftDuplicateNav, LeftCleanupNav, LeftOutputsNav,
        TopWorkspaceNav, TopSearchNav, TopConversionNav, TopNamingNav, TopCopyNav, TopSpaceNav, TopDuplicateNav, TopCleanupNav, TopOutputsNav
    ];

    private void Navigation_Click(object sender, RoutedEventArgs e) => NavigateTo((string)((ToggleButton)sender).Tag);

    private static string StartupPage()
    {
        var settings = App.Preferences.Current;
        return settings.StartupModule == "last" ? settings.LastModule : settings.StartupModule;
    }

    internal void ShowStaging() => NavigateTo("workspace");

    internal void PauseSearchForTray() => SearchPanel?.Deactivate();

    internal void ResumeSearchFromTray()
    {
        if (currentPage == "search") SearchPanel?.Activate(focusQuery: false);
    }

    internal async Task WaitUntilLoadedAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsLoaded) return;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLoaded(object sender, RoutedEventArgs args) => ready.TrySetResult();
        Loaded += OnLoaded;
        try { await ready.Task.WaitAsync(token); }
        finally { Loaded -= OnLoaded; }
    }

    internal void NavigateTo(string page)
    {
        if (SpaceHost is null) return;
        var prevPage = currentPage;
        var prevIndex = Array.IndexOf(PageOrder, currentPage);
        var nextIndex = Array.IndexOf(PageOrder, page);
        var changed = !string.Equals(currentPage, page, StringComparison.Ordinal);
        currentPage = page;
        if (changed && initialModuleApplied) _ = App.SavePreferenceAsync(s => s with { LastModule = page });

        foreach (var button in AllNavigationButtons)
            button.IsChecked = Equals(button.Tag, page);

        var searching = page is "search";
        var copying = page is "organize";
        var converting = page is "convert";
        var outputs = page is "outputs";
        var naming = page is "naming";
        var space = page is "space";
        var duplicates = page is "duplicates";
        var cleanup = page is "cleanup";

        // FindName realizes the deferred XAML once, including its declarative event handlers.
        var deferredPanel = page switch
        {
            "workspace" => nameof(StagingPanel), "search" => nameof(SearchPanel), "organize" => nameof(CopyPanel),
            "convert" => nameof(ConversionPanel), "naming" => nameof(NamingPanel),
            "outputs" => nameof(OutputsPanel), _ => null
        };
        if (deferredPanel is not null) FindName(deferredPanel);
        if (!searching) SearchPanel?.Deactivate();
        if (StagingPanel is not null) StagingPanel.Visibility = page is "workspace" ? Visibility.Visible : Visibility.Collapsed;
        if (NamingPanel is not null) NamingPanel.Visibility = naming ? Visibility.Visible : Visibility.Collapsed;
        if (CopyPanel is not null) CopyPanel.Visibility = copying ? Visibility.Visible : Visibility.Collapsed;
        if (SearchPanel is not null) SearchPanel.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        if (ConversionPanel is not null) ConversionPanel.Visibility = converting ? Visibility.Visible : Visibility.Collapsed;
        if (OutputsPanel is not null) OutputsPanel.Visibility = outputs ? Visibility.Visible : Visibility.Collapsed;

        if (space && spacePanel is null)
        {
            spacePanel = new SpaceAnalysisView();
            spacePanel.NavigateRequested += (_, destination) => NavigateTo(destination);
            SpaceHost.Content = spacePanel;
        }
        SpaceHost.Visibility = space ? Visibility.Visible : Visibility.Collapsed;
        spacePanel?.SetActive(space);

        if (duplicates && duplicatePanel is null)
        {
            duplicatePanel = new Duplicates.DuplicateView();
            DuplicateHost.Content = duplicatePanel;
        }
        DuplicateHost.Visibility = duplicates ? Visibility.Visible : Visibility.Collapsed;
        duplicatePanel?.SetVisible(duplicates);

        if (cleanup && cleanupPanel is null)
        {
            cleanupPanel = new Cleanup.CleanupView();
            CleanupHost.Content = cleanupPanel;
        }
        CleanupHost.Visibility = cleanup ? Visibility.Visible : Visibility.Collapsed;
        cleanupPanel?.SetActive(cleanup);

        if (searching) SearchPanel?.Activate();
        if (converting) App.Conversion.RefreshCapabilities();
        ConversionPanel?.SetActive(converting);
        CopyPanel?.SetActive(copying);
        NamingPanel?.SetActive(naming);

        UpdateSlidingIndicators(animate: IsLoaded);
        if (changed && IsLoaded)
        {
            UIElement? activeStage = page switch
            {
                "search" => SearchPanel,
                "convert" => ConversionPanel,
                "naming" => NamingPanel,
                "organize" => CopyPanel,
                "outputs" => OutputsPanel,
                "space" => SpaceHost,
                "duplicates" => DuplicateHost,
                "cleanup" => CleanupHost,
                _ => StagingPanel
            };
            WorkspaceMotion.AlignSingleLineInputs(activeStage);
            WorkspaceMotion.PlayStageEntrance(activeStage, nextIndex >= prevIndex ? 1 : -1);
        }
    }

    private bool? lastAppearanceIsLight;
    private void UpdateAppearanceGlyph(bool animate = false)
    {
        if (TitleAppearanceIcon is null || SunVectorIcon is null || MoonVectorIcon is null) return;
        bool isLight = ActualTheme == ElementTheme.Light;
        bool changed = lastAppearanceIsLight.HasValue && lastAppearanceIsLight.Value != isLight;
        lastAppearanceIsLight = isLight;
        SunVectorIcon.Visibility = isLight ? Visibility.Visible : Visibility.Collapsed;
        MoonVectorIcon.Visibility = isLight ? Visibility.Collapsed : Visibility.Visible;
        if (animate && changed) WorkspaceMotion.PlayIconSwapSpin(TitleAppearanceIcon);
    }

    internal void ApplyAlwaysOnTop(bool pinned, bool animate = false)
    {
        if (TitlePinButton is null || TitlePinIcon is null) return;
        TitlePinButton.IsChecked = pinned;
        TitlePinIcon.Glyph = pinned ? "\uE840" : "\uE718";
        WorkspaceMotion.SetOrAnimateRotation(TitlePinIcon, pinned ? -45f : 0f, animate);
        var label = pinned ? "取消固定窗口（当前已置顶）" : "固定窗口（置顶显示）";
        Controls.WorkspaceLocalization.SetName(TitlePinButton, label);
        Controls.WorkspaceLocalization.SetTip(TitlePinButton, label);
    }

    private async void TitleMemoryRelease_Click(object sender, RoutedEventArgs e) => await ReleaseWorkspaceMemoryAsync();

    internal async Task ReleaseWorkspaceMemoryAsync()
    {
        if (releasingMemory) return;
        releasingMemory = true;
        try
        {
            WorkspaceMotion.PlayPopBounce(TitleMemoryReleaseIcon, 1.24f);
            double beforeMb = Bootstrap.MemoryReclaimer.GetWorkingSetMb();
            bool spacePreservedPending = App.Space.Snapshot is not null && !App.Space.CanEndAnalysis && App.Space.Pending.Count > 0;

            if (App.Space.CanEndAnalysis)
                await App.Space.EndAnalysisAsync();
            spacePanel?.ReleaseVisualTreeCache();

            if (duplicatePanel is not null)
                await duplicatePanel.ReleaseAnalysisAsync();

            SearchPanel?.ReleaseCachedResults();

            if (Application.Current is App app)
                app.ReleaseIdleLauncher();

            // Let WinUI visual trees release their old ItemsSource & bitmap references before reclaiming memory.
            await Task.Yield();
            await Task.Delay(50);
            await Bootstrap.MemoryReclaimer.TrimAsync(compactLoh: true);
            // Wait for the foreground UI frame to fault back active rendering pages so the reported
            // Private Working Set matches Windows Task Manager accurately instead of showing a transient 5 MB dip.
            UpdateLayout();
            await Task.Delay(320);

            double afterMb = Bootstrap.MemoryReclaimer.GetWorkingSetMb();
            double freedMb = Math.Max(0, beforeMb - afterMb);
            string title = InterfaceText.Get("已结束分析并释放内存", "Analysis cleared & memory freed");
            string detail = freedMb >= 2.0
                ? InterfaceText.Get($"私有工作集 {beforeMb:0.0} MB → {afterMb:0.0} MB（释放 {freedMb:0.0} MB）", $"Memory {beforeMb:0.0} MB → {afterMb:0.0} MB (freed {freedMb:0.0} MB)")
                : InterfaceText.Get($"当前占用 {afterMb:0.0} MB", $"Current memory: {afterMb:0.0} MB");
            if (spacePreservedPending)
                detail += InterfaceText.Get(" · 空间分析待处理清单已保留", " · Space pending list kept");

            WorkspaceToast.Show(XamlRoot, ActualTheme, title, detail, InfoBarSeverity.Success, durationMs: 2800);
        }
        catch (Exception error)
        {
            App.LogWarning("WorkspacePage.ReleaseMemory", error);
        }
        finally
        {
            releasingMemory = false;
        }
    }

    private async void TitlePin_Click(object sender, RoutedEventArgs e)
    {
        var pinned = TitlePinButton.IsChecked == true;
        ApplyAlwaysOnTop(pinned, animate: true);
        await App.SavePreferenceAsync(s => s with { AlwaysOnTop = pinned });
    }

    private void NavModeToggle_Click(object sender, RoutedEventArgs e)
    {
        var toTop = Appearance.Navigation != NavigationPlacement.Top;
        Appearance.Navigation = toTop ? NavigationPlacement.Top : NavigationPlacement.Left;
        WorkspaceMotion.PlayIconFlip90(NavModeGlyph, clockwise: toTop);
    }

    private void RailCollapse_Click(object sender, RoutedEventArgs e) => ToggleLeftRail();

    private async void TitleAppearance_Click(object sender, RoutedEventArgs e)
    {
        var next = ActualTheme == ElementTheme.Light ? WorkspaceAppearance.CharcoalGlass : WorkspaceAppearance.Light;
        if (App.Window is MainWindow main && main.Content is UIElement root)
        {
            var origin = TitleAppearanceButton.TransformToVisual(root)
                .TransformPoint(new Point(TitleAppearanceButton.ActualWidth / 2, TitleAppearanceButton.ActualHeight / 2));
            await main.SwitchAppearanceWithRippleAsync(next, origin);
        }
        else Appearance.Style = next;
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        WorkspaceMotion.PlaySpinOnce(TitleSettingsIcon, 360f, 440);
        await OpenSettingsAsync();
    }

    private void AppearanceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppearanceViewModel.Navigation))
        {
            TaskQueueFlyout.Hide();
            UpdateNavigationLayout(animate: IsLoaded);
        }
    }
}
