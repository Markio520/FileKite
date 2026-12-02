using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace FileAssistant.App.Features.Tray;

public sealed partial class TrayMenuWindow
{
    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private void ConfigureFrame()
    {
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMinimizable = presenter.IsMaximizable = false;
        presenter.IsAlwaysOnTop = true;
        // WS_EX_TOOLWINDOW excludes the HWND from both switchers, including shell-less desktops.
        const int style = -16, extended = -20;
        const int caption = 0x00C00000, thickFrame = 0x40000, toolWindow = 0x80;
        const int appWindow = 0x40000, dialogFrame = 1, windowEdge = 0x100, clientEdge = 0x200, staticEdge = 0x20000;
        SetWindowLong(Hwnd, style, GetWindowLong(Hwnd, style) & ~(caption | thickFrame));
        SetWindowLong(Hwnd, extended, (GetWindowLong(Hwnd, extended) & ~(appWindow | dialogFrame | windowEdge | clientEdge | staticEdge)) | toolWindow);
        SetWindowPos(Hwnd, 0, 0, 0, 0, 0, 0x37); // Refresh non-client frame without moving, activating or changing z-order.
        int square = 1, noBorder = unchecked((int)0xFFFFFFFE);
        DwmSetWindowAttribute(Hwnd, 33, ref square, sizeof(int));
        DwmSetWindowAttribute(Hwnd, 34, ref noBorder, sizeof(int));
    }

    private void PositionAt(PointInt32 anchor)
    {
        var display = DisplayArea.GetFromPoint(anchor, DisplayAreaFallback.Nearest);
        var work = display.WorkArea;
        work.X += display.OuterBounds.X;
        work.Y += display.OuterBounds.Y;
        // The menu may still be on a different monitor from the one containing the tray.
        var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(display.DisplayId);
        if (GetDpiForMonitor(monitor, 0, out uint dpi, out _) != 0 || dpi == 0)
        {
            AppWindow.Move(new PointInt32(work.X, work.Y));
            dpi = GetDpiForWindow(Hwnd);
        }
        double scale = Math.Max(1, dpi / 96d);
        var bounds = BoundsAt(anchor, work, scale);
        AppWindow.MoveAndResize(bounds);
        int diameter = (int)Math.Round(24 * scale);
        var region = CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, diameter, diameter);
        if (region != 0 && SetWindowRgn(Hwnd, region, true) == 0) DeleteObject(region);
    }

    internal static RectInt32 BoundsAt(PointInt32 anchor, RectInt32 work, double scale)
    {
        int width = Math.Min(work.Width, (int)Math.Round(242 * scale));
        int height = Math.Min(work.Height, (int)Math.Round(315 * scale));
        int x = Math.Clamp(anchor.X - width / 2, work.X, work.X + work.Width - width);
        int bottom = Math.Min(work.Y + work.Height, anchor.Y) - (int)Math.Round(4 * scale);
        int y = Math.Clamp(bottom - height, work.Y, work.Y + work.Height - height);
        return new(x, y, width, height);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
