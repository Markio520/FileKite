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
        timer.Start();
    }

    private void Poll(DispatcherQueueTimer sender, object args)
    {
        if (dropping) return;
        var down = (GetAsyncKeyState(1) & 0x8000) != 0;
        if (!down)
        {
            if (previousDown && target?.AppWindow.IsVisible == true) target.AppWindow.Hide();
            previousDown = beganOutside = false;
            return;
        }
        if (!GetCursorPos(out var point) || !shell.TryGetIconRect(out var rect)) return;
        var over = point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom;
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

    private void ApplyChromeTheme(bool hovering)
    {
        if (target is null || frameBorder is null || dropIcon is null) return;
        var activeTheme = Resources.WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        frameBorder.RequestedTheme = activeTheme;
        frameBorder.Background = Resources.WorkspaceMaterials.ThemeBrush(activeTheme, hovering ? "WorkspaceAccentSoftBrush" : "WorkspaceCardBrush");
        frameBorder.BorderBrush = Resources.WorkspaceMaterials.ThemeBrush(activeTheme, hovering ? "WorkspaceAccentBrush" : "WorkspaceBorderBrush");
        dropIcon.Foreground = Resources.WorkspaceMaterials.ThemeBrush(activeTheme, hovering ? "WorkspaceAccentBrush" : "WorkspaceTextBrush");

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(target);
        int dark = activeTheme == ElementTheme.Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        // Align border tint with LauncherWindow rim colors (COLORREF is 0x00BBGGRR).
        int borderColor = activeTheme == ElementTheme.Dark ? 0x003D332E : 0x00D2DADD;
        _ = DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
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
        window.AppWindow.IsShownInSwitchers = false;
        if (window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }
        ConfigureNativeFrame(WinRT.Interop.WindowNative.GetWindowHandle(window));
        return window;
    }

    private static void ConfigureNativeFrame(nint hwnd)
    {
        const int style = -16, extended = -20;
        const int caption = 0x00C00000, thickFrame = 0x00040000, toolWindow = 0x0080, appWindow = 0x00040000;
        const int dialogFrame = 0x0001, windowEdge = 0x0100, clientEdge = 0x0200, staticEdge = 0x00020000;
        SetWindowLong(hwnd, style, GetWindowLong(hwnd, style) & ~(caption | thickFrame));
        SetWindowLong(hwnd, extended, (GetWindowLong(hwnd, extended)
            & ~(appWindow | dialogFrame | windowEdge | clientEdge | staticEdge)) | toolWindow);
        _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, 0x0037);
        // Native Win11 rounded corners (DWMWCP_ROUND = 2) with DWM drop shadow.
        int rounded = 2;
        _ = DwmSetWindowAttribute(hwnd, 33, ref rounded, sizeof(int));
    }

    public void Dispose() { timer.Stop(); timer.Tick -= Poll; target?.Close(); target = null; frameBorder = null; dropIcon = null; }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointInt32 point);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
