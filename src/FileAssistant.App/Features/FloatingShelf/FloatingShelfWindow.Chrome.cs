using System.Runtime.InteropServices;
using FileAssistant.App.Controls;
using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace FileAssistant.App.Features.FloatingShelf;

internal sealed partial class FloatingShelfWindow
{
    private (RectInt32 Bounds, FloatingShelfSurface Surface, bool Left)? lastShape;
    private int indicatorRadius;
    private RectInt32? indicatorTarget;

    private void CancelIndicatorResize()
    {
        if (indicatorTarget is null) return;
        WorkspaceMotion.CancelWidthAnimation(this);
        indicatorTarget = null;
    }

    private void ResizeIndicator(RectInt32 target)
    {
        if (indicatorTarget is { } pending && pending.Equals(target)) return;
        var start = Bounds;
        indicatorTarget = target;
        // Re-use the short-lived workspace animation. Resize the hit region with the
        // pixels so the slim resting handle never keeps an invisible wide hit box.
        WorkspaceMotion.AnimateWidth(frame.DispatcherQueue, this, 0, 1, 180, progress =>
        {
            int Lerp(int a, int b) => (int)Math.Round(a + (b - a) * progress);
            int width = Lerp(start.Width, target.Width);
            int height = Lerp(start.Height, target.Height);
            int x = left ? target.X : target.X + target.Width - width;
            SetBounds(new(x, Lerp(start.Y, target.Y), width, height));
        }, () => indicatorTarget = null);
    }

    private void SetBounds(RectInt32 bounds)
    {
        if (!Bounds.Equals(bounds) || !window.AppWindow.Position.Equals(new PointInt32(bounds.X, bounds.Y)) ||
            !window.AppWindow.Size.Equals(new SizeInt32(bounds.Width, bounds.Height)))
        {
            Bounds = bounds;
            window.AppWindow.MoveAndResize(bounds);
        }
        ApplyShape();
    }

    private void ApplyShape()
    {
        var nextShape = (Bounds, surface, left);
        if (lastShape is { } previousShape && previousShape.Equals(nextShape)) return;
        lastShape = nextShape;
        var display = DisplayArea.GetFromPoint(new PointInt32(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2), DisplayAreaFallback.Nearest);
        var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(display.DisplayId);
        double scale = NativeWindowChrome.GetScaleForMonitor(monitor, Hwnd);
        int width = Bounds.Width, height = Bounds.Height;
        int dip = surface == FloatingShelfSurface.Indicator ? FloatingShelfIndicator.Radius : 14;
        int radius = Math.Max(1, (int)Math.Round(dip * scale));
        if (surface == FloatingShelfSurface.Hand)
        {
            NativeWindowChrome.SetRoundRectRegion(Hwnd, width, height, 2 * radius);
            return;
        }

        // Move the two outer corners beyond the window. Only the inner arc is visible.
        indicatorRadius = radius;
        nint region = CreateRoundRectRgn(left ? -radius : 0, 0, width + (left ? 0 : radius) + 1,
            height + 1, 2 * radius, 2 * radius);
        if (region != 0 && SetWindowRgn(Hwnd, region, true) == 0) _ = DeleteObject(region);
    }

    private bool ContainsPoint(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Bounds.Width || y >= Bounds.Height) return false;
        if (surface != FloatingShelfSurface.Indicator) return true;
        double dx = Math.Max(0, indicatorRadius - (left ? Bounds.Width - x - .5 : x + .5));
        double dy = Math.Max(0, indicatorRadius - Math.Min(y + .5, Bounds.Height - y - .5));
        return dx * dx + dy * dy <= indicatorRadius * indicatorRadius;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)] private static extern nint CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
    [DllImport("gdi32.dll", ExactSpelling = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern int SetWindowRgn(nint hwnd, nint region, [MarshalAs(UnmanagedType.Bool)] bool redraw);
}
