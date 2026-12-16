using FileAssistant.Infrastructure.Windows;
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
        NativeWindowChrome.ApplyBorderlessToolWindow(Hwnd);
    }

    private void PositionAt(PointInt32 anchor)
    {
        var display = DisplayArea.GetFromPoint(anchor, DisplayAreaFallback.Nearest);
        var work = display.WorkArea;
        // WorkArea is relative to the display. Tray anchors use virtual desktop coordinates.
        work.X += display.OuterBounds.X;
        work.Y += display.OuterBounds.Y;
        var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(display.DisplayId);
        double scale = NativeWindowChrome.GetScaleForMonitor(monitor, Hwnd);
        var bounds = BoundsAt(anchor, work, scale);
        AppWindow.MoveAndResize(bounds);
        int diameter = (int)Math.Round(24 * scale);
        NativeWindowChrome.SetRoundRectRegion(Hwnd, bounds.Width, bounds.Height, diameter);
    }

    internal static RectInt32 BoundsAt(PointInt32 anchor, RectInt32 work, double scale)
    {
        int width = Math.Min(work.Width, (int)Math.Round(242 * scale));
        int height = Math.Min(work.Height, (int)Math.Round(349 * scale));
        int x = Math.Clamp(anchor.X - width / 2, work.X, work.X + work.Width - width);
        int bottom = Math.Min(work.Y + work.Height, anchor.Y) - (int)Math.Round(4 * scale);
        int y = Math.Clamp(bottom - height, work.Y, work.Y + work.Height - height);
        return new(x, y, width, height);
    }
}
