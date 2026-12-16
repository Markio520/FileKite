using System.ComponentModel;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.App.Resources;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;
using static FileAssistant.App.Features.Settings.InterfaceText;

namespace FileAssistant.App.Features.Tray;

public sealed partial class TrayMenuWindow : Window
{
    private readonly Action<TrayCommand> execute;
    private readonly DispatcherQueueTimer statusTimer;
    private CancellationTokenSource? retireCts;
    private bool shown, readingStatus, released, indexDirty;
    private int generation, dismissVersion;
    private (long Items, int Ready, int Selected, bool Updating) indexState;

    internal bool IsShown => shown;
    internal event Action? Released;

    internal TrayMenuWindow(Action<TrayCommand> execute)
    {
        this.execute = execute;
        InitializeComponent();
        ConfigureFrame();
        // Deactivation and Escape dismiss this HWND. InputLightDismissAction can fail
        // during native teardown when a non-activating shelf remains on screen.
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) => { args.Handled = true; HideMenu(); };
        Surface.KeyboardAccelerators.Add(escape);
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) QueueDismiss();
            else dismissVersion++;
        };
        AppWindow.Closing += (_, args) =>
        {
            // A system close must not destroy the HWND that App will reuse on the next right click.
            if (released) return;
            args.Cancel = true;
            QueueDismiss();
        };
        statusTimer = DispatcherQueue.CreateTimer();
        statusTimer.Interval = TimeSpan.FromSeconds(1);
        statusTimer.Tick += (_, _) =>
        {
            // IsUpdating only checks in-memory flags. Read published volume metadata on a transition.
            bool updating = App.Index?.IsUpdating == true;
            if (updating && !indexState.Updating) { indexState.Updating = true; RenderIndex(); }
            else if (!updating && (indexDirty || indexState.Updating)) _ = RefreshIndexAsync();
        };
        Closed += (_, _) =>
        {
            StopWatching();
            if (released) return;
            released = true;
            retireCts?.Cancel();
            Released?.Invoke();
        };
    }

    private void QueueDismiss()
    {
        if (!shown || released) return;
        // Finish WinUI's activation/close callback before hiding the native input window.
        int request = ++dismissVersion;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (request == dismissVersion && shown && !released) HideMenu();
        });
    }

    internal void ShowAt(PointInt32 anchor)
    {
        if (released) return;
        dismissVersion++;
        retireCts?.Cancel();
        if (!shown)
        {
            shown = true;
            App.Preferences.Changed += PreferencesChanged;
            App.GlobalInputPauseChanged += RenderIndex;
            ((FrameworkElement)App.Window.Content).ActualThemeChanged += MainThemeChanged;
            App.Workspace.PropertyChanged += StagingChanged;
            statusTimer.Start();
        }
        RefreshAppearance();
        RefreshStaging();
        PositionAt(anchor);
        if (!AppWindow.IsVisible) AppWindow.Show();
        Activate();
        NativeWindowChrome.SetForeground(Hwnd);
        _ = RefreshIndexAsync();
    }

    private void HideMenu()
    {
        if (!shown) return;
        StopWatching();
        AppWindow.Hide();
        RetireWhenIdle();
    }

    internal void RetireWhenIdle()
    {
        if (!shown && !released) _ = RetireAfterIdleAsync();
    }

    private async Task RetireAfterIdleAsync()
    {
        retireCts?.Cancel();
        using var cts = new CancellationTokenSource();
        retireCts = cts;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);
            // A reopen or shutdown can cancel an already queued continuation.
            if (retireCts != cts || cts.IsCancellationRequested) return;
            // Closing the hidden tray during an active settings input session
            // can fail inside WinUI's native window teardown.
            if (!shown && !released && !SettingsDialog.IsOpen) Release();
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally { if (retireCts == cts) retireCts = null; }
    }

    internal void Release()
    {
        if (released) return;
        released = true;
        retireCts?.Cancel();
        StopWatching();
        Content = null;
        Close();
        Released?.Invoke();
    }

    internal void HideForShutdown()
    {
        retireCts?.Cancel();
        if (!shown) return;
        StopWatching();
        AppWindow.Hide();
    }

    private void StopWatching()
    {
        if (!shown) return;
        shown = false;
        generation++;
        statusTimer.Stop();
        App.Preferences.Changed -= PreferencesChanged;
        App.GlobalInputPauseChanged -= RenderIndex;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged -= MainThemeChanged;
        App.Workspace.PropertyChanged -= StagingChanged;
    }

    private void Action_Click(object sender, RoutedEventArgs args)
    {
        var command = Enum.Parse<TrayCommand>((string)((Button)sender).Tag);
        HideMenu();
        execute(command);
    }

    private async void Mode_Click(object sender, RoutedEventArgs args)
    {
        var mode = Enum.Parse<AppearanceMode>((string)((Button)sender).Tag);
        await App.SavePreferenceAsync(settings => settings with { Mode = mode });
    }

    private void PreferencesChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() => { if (shown) RefreshAppearance(); });
    private void MainThemeChanged(FrameworkElement sender, object args) { if (shown) RefreshAppearance(); }

    private void RefreshAppearance()
    {
        var settings = App.Preferences.Current;
        Surface.RequestedTheme = WorkspaceMaterials.IsActiveLightTheme(settings) ? ElementTheme.Light : ElementTheme.Dark;
        Brand.Text = InterfaceText.Brand;
        OpenAction.Content = Get("打开主窗口", "Open main window");
        LauncherAction.Content = Get("悬浮搜索", "Floating search");
        IndexAction.Content = Get("搜索与索引", "Search and indexing");
        StagingAction.Content = Get("文件暂存区", "File staging");
        SettingsAction.Content = Get("设置", "Settings");
        ExitAction.Content = Get("彻底退出纸鸢", "Quit FileKite");
        SetShortcut(OpenAction, OpenKeys, settings.Shortcuts.ToggleWindow);
        SetShortcut(LauncherAction, SearchKeys, settings.Shortcuts.GlobalSearch);
        AppearanceLabel.Text = Get("外观", "Appearance");
        LightMode.Content = Get("浅", "Light");
        DarkMode.Content = Get("深", "Dark");
        SystemMode.Content = Get("自动", "Auto");
        foreach (var button in new[] { LightMode, DarkMode, SystemMode })
        {
            bool active = Equals(button.Tag, settings.Mode.ToString());
            button.Background = active ? Brush("TraySelected") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.Foreground = Brush(active ? "TrayText" : "TrayMuted");
            button.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Medium;
            AutomationProperties.SetItemStatus(button, active ? Get("已选择", "Selected") : "");
        }
        AppIconAssets.SetImage(BrandIcon, settings.AppIcon);
        RenderIndex();
    }

    private static void SetShortcut(Button action, TextBlock label, string chord)
    {
        label.Text = chord.Replace("Shift+", "⇧+", StringComparison.OrdinalIgnoreCase);
        AutomationProperties.SetAcceleratorKey(action, chord);
    }

    private Brush Brush(string name) =>
        (Brush)((ResourceDictionary)Surface.Resources.ThemeDictionaries[Surface.RequestedTheme.ToString()])[name];

    private void StagingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(WorkspaceViewModel.CollectionRevision)) RefreshStaging();
    }

    private void RefreshStaging()
    {
        int count = App.Workspace.HasSamples ? 0 : App.Workspace.TotalReferenceCount;
        StagedCount.Text = count.ToString("N0");
        CountBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void InvalidateIndex() => indexDirty = shown;

    private async Task RefreshIndexAsync()
    {
        if (!shown) return;
        if (readingStatus) { indexDirty = true; return; }
        indexDirty = false;
        readingStatus = true;
        int opening = generation;
        try
        {
            var state = await Task.Run(SettingsOperations.GetIndexStatus);
            if (shown && opening == generation) { indexState = state; RenderIndex(); }
        }
        catch (Exception error)
        {
            App.ReportFailure(error);
            if (shown && opening == generation) { indexState = default; RenderIndex(); }
        }
        finally { readingStatus = false; }
    }

    private void RenderIndex()
    {
        var shelf = App.Preferences.Current.FloatingShelf;
        var configure = !shelf.Enabled || shelf.PauseWhenGlobalInputPaused && App.GlobalInputPaused;
        var command = configure ? TrayCommand.ShelfSettings : App.IsTrayPaused || !App.ShelfVisible ? TrayCommand.ShowShelf : TrayCommand.HideShelf;
        ShelfSettingsAction.Visibility = configure ? Visibility.Collapsed : Visibility.Visible;
        var settingsLabel = Get("文件筐设置", "File shelf settings");
        AutomationProperties.SetName(ShelfSettingsAction, settingsLabel);
        ToolTipService.SetToolTip(ShelfSettingsAction, settingsLabel);
        ShelfAction.Tag = command.ToString();
        ShelfAction.Content = command switch
        {
            TrayCommand.HideShelf => Get("暂停文件筐唤起", "Pause shelf gestures"),
            TrayCommand.ShowShelf when App.IsTrayPaused => Get("恢复文件筐唤起", "Resume shelf gestures"),
            TrayCommand.ShowShelf => Get("显示文件筐", "Show file shelf"),
            _ => Get("文件筐设置", "File shelf settings")
        };
        ToolTipService.SetToolTip(ShelfAction, !shelf.Enabled ? Get("文件筐已关闭，前往设置开启", "The shelf is off. Open settings to enable it.") :
            configure ? Get("免打扰期间已暂停，前往设置调整", "Paused during Do Not Disturb. Open shelf settings.") :
            App.IsTrayPaused ? Get("唤起已暂停。点击恢复并展开文件筐。", "Gestures paused. Click to resume and open the shelf.") :
            command == TrayCommand.HideShelf ? Get("本次运行中暂停唤起，保留所有引用。可从托盘恢复。", "Pause shelf gestures for this session and keep all references. Restore from the tray.") :
            Get("文件筐正在待机，仍可用快捷键或手势唤起。", "The shelf is idle. Shortcuts and gestures are still available."));
        if (App.CurrentFocusPause != FocusPauseReason.None)
        {
            IndexStatus.Text = Get("免打扰", "Paused");
            StatusPill.Background = Brush("TrayBadge");
            StatusDot.Fill = IndexStatus.Foreground = Brush("TraySecondary");
            ToolTipService.SetToolTip(StatusPill, Get("全局快捷键与轮盘已暂停", "Global hotkeys and the wheel are paused"));
            return;
        }
        ToolTipService.SetToolTip(StatusPill, null);
        bool ready = !indexState.Updating && indexState.Selected > 0 && indexState.Ready == indexState.Selected;
        IndexStatus.Text = indexState.Updating ? Get("索引中…", "Indexing…") :
            ready ? Get("索引就绪", "Index ready") : Get("未就绪", "Not ready");
        StatusPill.Background = Brush(ready ? "TrayOkSoft" : "TrayBadge");
        StatusDot.Fill = IndexStatus.Foreground = Brush(ready ? "TrayOk" : "TraySecondary");
    }
}
