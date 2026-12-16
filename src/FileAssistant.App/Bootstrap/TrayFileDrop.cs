using System.Runtime.InteropServices;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace FileAssistant.App.Bootstrap;

/// <summary>The shell owns the notification area. A nonactivating app window accepts storage items over our icon during a drag.</summary>
internal sealed class TrayFileDrop : IDisposable
{
    private readonly DesktopShell shell;
    private readonly Func<IReadOnlyList<string>, Task> receive;
    private readonly DispatcherQueueTimer timer;
    private RadialWheelController? pressSource;
    private Window? target;
    private Border? frameBorder;
    private FontIcon? dropIcon;
    private bool previousDown, beganOutside, dropping;

    public TrayFileDrop(DesktopShell shell, Func<IReadOnlyList<string>, Task> receive)
    {
        this.shell = shell;
        this.receive = receive;
        timer = App.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(140);
        timer.Tick += Poll;
    }

    public void SetPressSource(RadialWheelController? source)
    {
        if (pressSource != null) pressSource.PrimaryPressed -= StartPolling;
        pressSource = source is { ObservesPrimaryPress: true } ? source : null;
        // Reuse the existing low-level hook. Keep the original fallback for users who disable both gestures.
        if (pressSource != null) pressSource.PrimaryPressed += StartPolling;
        if (pressSource == null || previousDown || NativeWindowChrome.IsPrimaryMouseButtonDown()) timer.Start();
        else timer.Stop();
    }

    private void StartPolling() => timer.Start();

    public bool BlocksIdle => dropping || target?.AppWindow.IsVisible == true;

    public void ReleaseHiddenTarget()
    {
        if (BlocksIdle || target == null) return;
        target.Content = null;
        target.Close();
        target = null;
        frameBorder = null;
        dropIcon = null;
    }

    private void Poll(DispatcherQueueTimer sender, object args)
    {
        if (dropping) return;
        var down = NativeWindowChrome.IsPrimaryMouseButtonDown();
        if (!down)
        {
            if (previousDown && target?.AppWindow.IsVisible == true) target.AppWindow.Hide();
            previousDown = beganOutside = false;
            if (pressSource != null) timer.Stop();
            if (target != null) _ = RetireTargetAsync(target);
            return;
        }
        if (!NativeWindowChrome.TryGetCursorPoint(out var ptX, out var ptY) || !shell.TryGetIconRect(out var rect)) return;
        var over = ptX >= rect.Left && ptX < rect.Right && ptY >= rect.Top && ptY < rect.Bottom;
        if (!previousDown) beganOutside = !over;
        previousDown = true;
        if (!beganOutside || !over)
        {
            if (target?.AppWindow.IsVisible == true) target.AppWindow.Hide();
            return;
        }
        if (target?.AppWindow.IsVisible == true) return;
        target ??= CreateTarget();
        ApplyChromeTheme(hovering: false);
        target.AppWindow.MoveAndResize(new(rect.Left, rect.Top, Math.Max(1, rect.Right - rect.Left), Math.Max(1, rect.Bottom - rect.Top)));
        target.AppWindow.Show(activateWindow: false);
    }

    private bool retiring;
    private async Task RetireTargetAsync(Window candidate)
    {
        if (retiring) return;
        retiring = true;
        try
        {
            await Task.Delay(3000, App.Stopping);
            if (target == candidate && !previousDown) ReleaseHiddenTarget();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { App.LogWarning("TrayDrop.Retire", error); }
        finally { retiring = false; }
    }

    private void ApplyChromeTheme(bool hovering)
    {
        if (target is null || frameBorder is null || dropIcon is null) return;
        var activeTheme = Resources.WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        frameBorder.RequestedTheme = activeTheme;
        frameBorder.Background = Resources.WorkspaceMaterials.ThemeBrush(activeTheme, hovering ? "WorkspaceAccentSoftBrush" : "WorkspaceCardBrush");
        frameBorder.BorderBrush = Resources.WorkspaceMaterials.ThemeBrush(activeTheme, hovering ? "WorkspaceAccentBrush" : "WorkspaceBorderBrush");
        dropIcon.Foreground = Resources.WorkspaceMaterials.ThemeBrush(activeTheme, hovering ? "WorkspaceAccentBrush" : "WorkspaceTextBrush");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(target);
        NativeWindowChrome.SetDwmDarkMode(hwnd, activeTheme == ElementTheme.Dark);
        // Align border tint with LauncherWindow rim colors (COLORREF is 0x00BBGGRR).
        NativeWindowChrome.SetDwmBorderColor(hwnd, activeTheme == ElementTheme.Dark ? 0x003D332E : 0x00D2DADD);
    }

    private Window CreateTarget()
    {
        var activeTheme = Resources.WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        dropIcon = new FontIcon
        {
            Glyph = "\uE896",
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        frameBorder = new Border
        {
            AllowDrop = true,
            RequestedTheme = activeTheme,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = dropIcon
        };
        frameBorder.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = InterfaceText.Get("加入纸鸢", "Add to FileKite");
            ApplyChromeTheme(hovering: true);
            e.Handled = true;
        };
        frameBorder.DragLeave += (_, _) => ApplyChromeTheme(hovering: false);
        frameBorder.Drop += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            dropping = true;
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var paths = await FileInputSources.ReadAsync(e.DataView);
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.Handled = true;
                target?.AppWindow.Hide();
                await receive(paths);
            }
            catch (Exception error) { App.ReportFailure(error); }
            finally
            {
                dropping = false;
                ApplyChromeTheme(hovering: false);
                target?.AppWindow.Hide();
                deferral.Complete();
            }
        };
        var window = new Window { Content = frameBorder };
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }
        NativeWindowChrome.ApplyBorderlessToolWindow(
            WinRT.Interop.WindowNative.GetWindowHandle(window),
            cornerPreference: NativeWindowChrome.DwmCornerRound,
            borderColor: null);
        return window;
    }

    public void Dispose()
    {
        if (pressSource != null) pressSource.PrimaryPressed -= StartPolling;
        timer.Stop();
        timer.Tick -= Poll;
        target?.Close();
        target = null;
        frameBorder = null;
        dropIcon = null;
    }
}
