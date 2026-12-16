using System.Numerics;
using FileAssistant.App.Controls;
using FileAssistant.App.Resources;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FileAssistant.App.Features.FloatingSearch;

public sealed partial class LauncherWindow
{
    private const int ShellCornerRadius = 16, ShellBorderThickness = 1;

    [Flags]
    private enum ResizeEdge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

    private bool positioned, manuallySized;
    private RectInt32 dragOrigin;
    private PointInt32 dragStart;
    private uint? dragPointer;
    private SizeInt32 regionSize;
    private uint regionDpi;

    private void FrameChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!released && (args.DidSizeChange || args.DidPositionChange)) UpdateRegion();
    }

    private void ConfigureFrame(nint hwnd)
    {
        NativeWindowChrome.ApplyBorderlessToolWindow(hwnd);
        // Paint the outline in the native region and clip the inset surface to the same curve.
        WindowBody.Margin = new Thickness(ShellBorderThickness);
        var visual = ElementCompositionPreview.GetElementVisual(WindowBody);
        var geometry = visual.Compositor.CreateRoundedRectangleGeometry();
        geometry.CornerRadius = new Vector2(ShellCornerRadius - ShellBorderThickness);
        visual.Clip = visual.Compositor.CreateGeometricClip(geometry);
        WindowBody.SizeChanged += (_, e) => geometry.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
        AppWindow.Changed += FrameChanged;

        WireDrag(CommandBar, ResizeEdge.None);
        foreach (var (edge, cursor) in new[]
        {
            (ResizeEdge.Left, InputSystemCursorShape.SizeWestEast),
            (ResizeEdge.Right, InputSystemCursorShape.SizeWestEast),
            (ResizeEdge.Top, InputSystemCursorShape.SizeNorthSouth),
            (ResizeEdge.Bottom, InputSystemCursorShape.SizeNorthSouth),
            (ResizeEdge.Left | ResizeEdge.Top, InputSystemCursorShape.SizeNorthwestSoutheast),
            (ResizeEdge.Right | ResizeEdge.Bottom, InputSystemCursorShape.SizeNorthwestSoutheast),
            (ResizeEdge.Right | ResizeEdge.Top, InputSystemCursorShape.SizeNortheastSouthwest),
            (ResizeEdge.Left | ResizeEdge.Bottom, InputSystemCursorShape.SizeNortheastSouthwest)
        })
        {
            bool left = edge.HasFlag(ResizeEdge.Left), right = edge.HasFlag(ResizeEdge.Right);
            bool top = edge.HasFlag(ResizeEdge.Top), bottom = edge.HasFlag(ResizeEdge.Bottom);
            bool corner = (left || right) && (top || bottom);
            var grip = new EdgeGrip(cursor)
            {
                Width = left || right ? (corner ? 17 : 6) : double.NaN,
                Height = top || bottom ? (corner ? 17 : 6) : double.NaN,
                HorizontalAlignment = left ? HorizontalAlignment.Left : right ? HorizontalAlignment.Right : HorizontalAlignment.Stretch,
                VerticalAlignment = top ? VerticalAlignment.Top : bottom ? VerticalAlignment.Bottom : VerticalAlignment.Stretch
            };
            if (right && bottom)
            {
                var glyph = ResizableDialogShell.CreateGripGlyph();
                glyph.Margin = new Thickness(0, 0, 4, 4);
                glyph.Stroke = WorkspaceMaterials.ThemeBrush(Surface.ActualTheme, "WorkspaceSecondaryBrush");
                glyph.Opacity = 0.45;
                Surface.ActualThemeChanged += (_, _) => glyph.Stroke = WorkspaceMaterials.ThemeBrush(Surface.ActualTheme, "WorkspaceSecondaryBrush");
                grip.Children.Add(glyph);
                ToolTipService.SetToolTip(grip, Settings.InterfaceText.Get("拖动边缘可调整窗口大小", "Drag edges to resize"));
            }
            Surface.Children.Add(grip);
            WireDrag(grip, edge);
        }
    }

    private sealed class EdgeGrip : Grid
    {
        public EdgeGrip(InputSystemCursorShape shape)
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            ProtectedCursor = InputSystemCursor.Create(shape);
        }
    }

    private void WireDrag(FrameworkElement zone, ResizeEdge edge)
    {
        zone.PointerPressed += (_, e) =>
        {
            if (dragPointer.HasValue || !e.GetCurrentPoint(zone).Properties.IsLeftButtonPressed ||
                edge == ResizeEdge.None && IsSearchControl(e.OriginalSource) ||
                !NativeWindowChrome.TryGetCursorPoint(out var sx, out var sy) || !zone.CapturePointer(e.Pointer)) return;
            dragStart = new PointInt32(sx, sy);
            dragPointer = e.Pointer.PointerId;
            var pos = AppWindow.Position;
            var size = AppWindow.Size;
            dragOrigin = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
            e.Handled = true;
        };
        zone.PointerMoved += (_, e) =>
        {
            if (dragPointer != e.Pointer.PointerId || !NativeWindowChrome.TryGetCursorPoint(out var cx, out var cy)) return;
            MoveFromDrag(edge, new PointInt32(cx, cy));
            e.Handled = true;
        };
        zone.PointerReleased += (_, e) =>
        {
            if (dragPointer != e.Pointer.PointerId) return;
            dragPointer = null;
            zone.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        };
        zone.PointerCaptureLost += (_, e) => { if (dragPointer == e.Pointer.PointerId) dragPointer = null; };
        zone.PointerCanceled += (_, e) => zone.ReleasePointerCapture(e.Pointer);
    }

    private bool IsSearchControl(object source)
    {
        for (var node = source as DependencyObject; node is not null && node != CommandBar; node = VisualTreeHelper.GetParent(node))
            if (node == Query || node == FilterButton) return true;
        return false;
    }

    private void MoveFromDrag(ResizeEdge edge, PointInt32 cursor)
    {
        int dx = cursor.X - dragStart.X, dy = cursor.Y - dragStart.Y;
        var work = ScreenWorkArea(edge == ResizeEdge.None
            ? DisplayArea.GetFromPoint(cursor, DisplayAreaFallback.Nearest)
            : DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
        if (edge == ResizeEdge.None)
        {
            MoveWithinWorkArea(new PointInt32(dragOrigin.X + dx, dragOrigin.Y + dy), work);
            return;
        }

        double scale = NativeWindowChrome.GetScaleForWindow(Hwnd);
        int minWidth = Math.Min((int)(480 * scale), dragOrigin.Width);
        int minHeight = Math.Min((int)(178 * scale), dragOrigin.Height);
        int left = dragOrigin.X, top = dragOrigin.Y, right = left + dragOrigin.Width, bottom = top + dragOrigin.Height;
        if (edge.HasFlag(ResizeEdge.Left)) left = Math.Clamp(left + dx, Math.Min(work.X, right - minWidth), right - minWidth);
        if (edge.HasFlag(ResizeEdge.Top)) top = Math.Clamp(top + dy, Math.Min(work.Y, bottom - minHeight), bottom - minHeight);
        if (edge.HasFlag(ResizeEdge.Right)) right = Math.Clamp(right + dx, left + minWidth, Math.Max(work.X + work.Width, left + minWidth));
        if (edge.HasFlag(ResizeEdge.Bottom)) bottom = Math.Clamp(bottom + dy, top + minHeight, Math.Max(work.Y + work.Height, top + minHeight));
        var size = new SizeInt32(right - left, bottom - top);
        if (AppWindow.Size.Equals(size)) return;
        manuallySized = true;
        AppWindow.MoveAndResize(new RectInt32(left, top, size.Width, size.Height));
        UpdateRegion();
    }

    private void FitWindow(bool onShow = false)
    {
        if (previewing || manuallySized && !onShow) return;
        var display = DisplayArea.GetFromWindowId(positioned ? AppWindow.Id : App.Window.AppWindow.Id, DisplayAreaFallback.Nearest);
        if (onShow && NativeWindowChrome.TryGetCursorPoint(out var x, out var y))
        {
            var cursorDisplay = DisplayArea.GetFromPoint(new PointInt32(x, y), DisplayAreaFallback.Nearest);
            if (display.DisplayId.Value != cursorDisplay.DisplayId.Value) positioned = false;
            display = cursorDisplay;
        }
        var work = ScreenWorkArea(display);
        var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(display.DisplayId);
        double scale = NativeWindowChrome.GetScaleForMonitor(monitor, positioned ? Hwnd : App.WindowHandle);
        int height;
        if (home)
        {
            int cols = Math.Max(4, gridColumns);
            int favRows = favorites.Length == 0 ? 0 : Math.Min(2, (favorites.Length + cols - 1) / cols);
            int favHeight = favRows == 0 ? 30 : favRows * 76 + 4;
            int recHeight = recentRows.Length == 0 ? 28 : Math.Min(recentRows.Length, 4) * 42 + 4;
            height = 108 + 30 + favHeight + 36 + recHeight;
        }
        else
        {
            height = 112 + Math.Clamp(currentRows.Length, 1, 9) * 42;
        }
        var size = manuallySized
            ? new SizeInt32(Math.Min(work.Width, AppWindow.Size.Width), Math.Min(work.Height, AppWindow.Size.Height))
            : new SizeInt32(Math.Min(work.Width, (int)Math.Round(680 * scale)),
            Math.Min(work.Height, (int)Math.Round(height * scale)));
        if (!AppWindow.Size.Equals(size)) AppWindow.Resize(size);
        var position = positioned ? AppWindow.Position : new PointInt32(work.X + (work.Width - size.Width) / 2,
            work.Y + (work.Height - size.Height) / 3);
        positioned = true;
        MoveWithinWorkArea(position, work);
        UpdateRegion();
    }

    private RectInt32 ExpandForPreview()
    {
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        var work = ScreenWorkArea(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
        var scale = NativeWindowChrome.GetScaleForWindow(Hwnd);
        int width = Math.Min(work.Width, Math.Max(size.Width, (int)Math.Ceiling(640 * scale)));
        int height = Math.Min(work.Height, Math.Max(size.Height, (int)Math.Ceiling(540 * scale)));
        var bounds = new RectInt32(position.X, position.Y, size.Width, size.Height);
        if (width != size.Width || height != size.Height)
        {
            AppWindow.Resize(new SizeInt32(width, height));
            MoveWithinWorkArea(position, work);
            UpdateRegion();
        }
        return bounds;
    }

    private void RestoreAfterPreview(RectInt32 bounds)
    {
        AppWindow.MoveAndResize(bounds);
        FitWindow();
        UpdateRegion();
    }

    private void MoveWithinWorkArea(PointInt32 point, RectInt32 work)
    {
        var size = AppWindow.Size;
        var position = new PointInt32(
            Math.Clamp(point.X, work.X, work.X + Math.Max(0, work.Width - size.Width)),
            Math.Clamp(point.Y, work.Y, work.Y + Math.Max(0, work.Height - size.Height)));
        if (!AppWindow.Position.Equals(position)) AppWindow.Move(position);
    }

    private static RectInt32 ScreenWorkArea(DisplayArea display) => display.WorkArea;

    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private void UpdateRegion()
    {
        var size = AppWindow.Size;
        var dpi = NativeWindowChrome.GetWindowDpi(Hwnd);
        if (size.Equals(regionSize) && dpi == regionDpi) return;
        int diameter = Math.Max(1, (int)Math.Round(2 * ShellCornerRadius * dpi / 96d));
        if (NativeWindowChrome.SetRoundRectRegion(Hwnd, size.Width, size.Height, diameter))
        {
            regionSize = size;
            regionDpi = dpi;
        }
        else
        {
            regionSize = default;
        }
    }
}
