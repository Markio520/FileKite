using System.Numerics;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.UI;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace FileAssistant.App.Features.Settings;

public sealed partial class WheelEditorView
{
    private const string DragFormat = "FileKite.WheelAction";
    private WheelAction? dragAction;
    private int? pressed;
    private uint? pointerId;
    private bool inGesture;
    private uint? libraryPointerId;
    private Point libraryOrigin;
    private bool libraryDragging;
    private bool externalDragging;
    private Border? dragGhost;
    private static readonly Brush Transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    private readonly Image hubIcon = new() { Width = 17, Height = 17 };
    private bool IsDragActive => libraryDragging || externalDragging || (pressed is >= 0 && inGesture);

    private readonly record struct DialBrushes(
        Brush Accent, Brush AccentText, Brush HoverFill, Brush DropFill,
        Brush HoverBorder, Brush DropBorder, Brush SubtleHoverBorder, Brush RimArc,
        Brush IconBadge, Brush IconBadgeHover, Brush HubCollar, Color DividerColor, Color ShadowColor);

    private DialBrushes ResolveDialBrushes()
    {
        var accentBrush = Ink("WheelAccent");
        if (accessibility.HighContrast || accentBrush is not SolidColorBrush solidAccent)
            return new(accentBrush, accentBrush, Ink("WheelTint"), Ink("WheelTint"),
                accentBrush, accentBrush, accentBrush, accentBrush,
                Ink("WheelSoft"), Ink("WheelSoft"), Ink("WheelSoft"),
                Color.FromArgb(0x40, 0x80, 0x80, 0x80), Color.FromArgb(0, 0, 0, 0));

        bool dark = ActualTheme == ElementTheme.Dark;
        var a = solidAccent.Color;
        static Color Blend(Color bg, Color fg, double t, byte alpha) => Color.FromArgb(
            alpha,
            (byte)Math.Clamp((int)Math.Round(bg.R + (fg.R - bg.R) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(bg.G + (fg.G - bg.G) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(bg.B + (fg.B - bg.B) * t), 0, 255));
        static Color Alpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

        var accentText = dark ? Blend(a, Color.FromArgb(255, 255, 255, 255), 0.24, 255) : a;
        var hoverFill = dark ? Color.FromArgb(0xF4, 0x2F, 0x34, 0x42) : Color.FromArgb(0xFA, 0xEA, 0xEA, 0xE5);
        var dropFill = dark ? Color.FromArgb(0xFC, 0x39, 0x3F, 0x50) : Color.FromArgb(0xFC, 0xDF, 0xDF, 0xD9);
        var hoverBorder = dark ? Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x2C, 0x25, 0x26, 0x20);
        var dropBorder = dark ? Color.FromArgb(0x56, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x46, 0x25, 0x26, 0x20);
        var subtleBorder = dark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1E, 0x25, 0x26, 0x20);
        var rimArc = Alpha(a, dark ? (byte)0xE8 : (byte)0xCC);
        var iconBadge = dark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0xF1, 0xF0, 0xEA);
        var iconBadgeHover = dark ? Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0xE2, 0xE1, 0xDB);
        var hubCollar = dark ? Color.FromArgb(0x88, 0x12, 0x15, 0x1C) : Color.FromArgb(0xA0, 0xEC, 0xEB, 0xE4);
        var dividerColor = dark ? Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x25, 0x26, 0x20);
        var shadowColor = dark ? Color.FromArgb(0x4A, 0x00, 0x00, 0x00) : Color.FromArgb(0x14, 0x1E, 0x20, 0x1B);
        return new(
            accentBrush,
            new SolidColorBrush(accentText),
            new SolidColorBrush(hoverFill),
            new SolidColorBrush(dropFill),
            new SolidColorBrush(hoverBorder),
            new SolidColorBrush(dropBorder),
            new SolidColorBrush(subtleBorder),
            new SolidColorBrush(rimArc),
            new SolidColorBrush(iconBadge),
            new SolidColorBrush(iconBadgeHover),
            new SolidColorBrush(hubCollar),
            dividerColor,
            shadowColor);
    }

    private void ShowDragGhost(WheelAction action, Point overlayPosition)
    {
        if (DragOverlay is null) return;
        if (dragGhost is null)
        {
            var pal = ResolveDialBrushes();
            var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            body.Children.Add(ActionIcon(action, 15));
            var label = Text(Label(action), 12, Foreground);
            label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            body.Children.Add(label);
            dragGhost = new Border
            {
                Background = Ink("WheelPanel"),
                BorderBrush = pal.DropBorder,
                BorderThickness = new(1),
                CornerRadius = new(10),
                Padding = new(10, 6, 12, 6),
                Opacity = 0.97,
                IsHitTestVisible = false,
                Shadow = new ThemeShadow(),
                Translation = new Vector3(0, 0, 20),
                Child = body
            };
            DragOverlay.Children.Add(dragGhost);
        }
        Canvas.SetLeft(dragGhost, overlayPosition.X + 12);
        Canvas.SetTop(dragGhost, overlayPosition.Y - 18);
    }

    private void ClearDragGhost()
    {
        if (dragGhost is not null && DragOverlay is not null)
            DragOverlay.Children.Remove(dragGhost);
        dragGhost = null;
    }

    private void BeginLibraryPointer(Border row, WheelAction action, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || libraryPointerId.HasValue) return;
        libraryPointerId = e.Pointer.PointerId;
        libraryOrigin = point.Position;
        libraryDragging = false;
        dragAction = action;
        row.CapturePointer(e.Pointer);
        row.Background = Ink("WheelTint");
        e.Handled = true;
    }

    private void MoveLibraryPointer(PointerRoutedEventArgs e)
    {
        if (libraryPointerId != e.Pointer.PointerId || dragAction is not { } action) return;
        var pos = e.GetCurrentPoint(this).Position;
        if (!libraryDragging)
        {
            if (batch) return;
            double dx = pos.X - libraryOrigin.X, dy = pos.Y - libraryOrigin.Y;
            if (dx * dx + dy * dy < 25) return;
            libraryDragging = true;
        }
        ShowDragGhost(action, pos);
        var dialPoint = e.GetCurrentPoint(Dial).Position;
        int slot = dialPoint.X >= 0 && dialPoint.Y >= 0 && dialPoint.X <= Dial.ActualWidth && dialPoint.Y <= Dial.ActualHeight
            ? Position(dialPoint).Slot : -1;
        SetHover(slot);
        e.Handled = true;
    }

    private async Task EndLibraryPointerAsync(Border row, WheelAction action, PointerRoutedEventArgs e)
    {
        if (libraryPointerId != e.Pointer.PointerId) return;
        bool wasDragging = libraryDragging;
        var dialPoint = e.GetCurrentPoint(Dial).Position;
        libraryPointerId = null;
        libraryDragging = false;
        dragAction = null;
        row.ReleasePointerCapture(e.Pointer);
        ClearDragGhost();
        SetHover(-1);
        e.Handled = true;
        if (wasDragging)
        {
            int slot = dialPoint.X >= 0 && dialPoint.Y >= 0 && dialPoint.X <= Dial.ActualWidth && dialPoint.Y <= Dial.ActualHeight
                ? Position(dialPoint).Slot : -1;
            if (slot >= 0)
            {
                int page = wheel.ActivePage;
                selected = -1;
                await save(w => w.Bind(page, slot, action));
            }
            else
            {
                row.Background = Transparent;
                row.BorderBrush = Transparent;
            }
        }
        else
        {
            row.Background = Transparent;
            row.BorderBrush = Transparent;
            await SelectAction(action);
        }
    }

    private void CancelLibraryPointer(Border row, PointerRoutedEventArgs e)
    {
        if (libraryPointerId != e.Pointer.PointerId) return;
        libraryPointerId = null;
        libraryDragging = false;
        dragAction = null;
        ClearDragGhost();
        SetHover(-1);
        row.Background = Transparent;
        row.BorderBrush = Transparent;
    }

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var geometry = new PathGeometry();
        for (int y = 8; y < e.NewSize.Height; y += 16)
        {
            var line = new PathFigure { StartPoint = new(8, y), IsClosed = false };
            line.Segments.Add(new LineSegment { Point = new(e.NewSize.Width, y) });
            geometry.Figures.Add(line);
        }
        Dots.Data = geometry;
    }

    private static Point At(double radius, double angle)
    {
        double a = (angle - 90) * Math.PI / 180;
        return new(180 + radius * Math.Cos(a), 180 + radius * Math.Sin(a));
    }

    private static Geometry Wedge(double inner, double outer, double start, double end, double corner = 7)
    {
        double maxOutDeg = Math.Max(0, (end - start) * 0.42);
        double maxInDeg = Math.Max(0, (end - start) * 0.42);
        double cr = Math.Clamp(corner, 0, Math.Min((outer - inner) * 0.35, 10));
        double dOut = Math.Min(cr / outer * (180 / Math.PI), maxOutDeg);
        double dIn = Math.Min(cr / inner * (180 / Math.PI), maxInDeg);
        if (cr < 0.5 || dOut <= 0.1 || dIn <= 0.1)
        {
            var raw = new PathFigure { StartPoint = At(outer, start), IsClosed = true };
            raw.Segments.Add(new ArcSegment { Point = At(outer, end), Size = new(outer, outer), SweepDirection = SweepDirection.Clockwise });
            raw.Segments.Add(new LineSegment { Point = At(inner, end) });
            raw.Segments.Add(new ArcSegment { Point = At(inner, start), Size = new(inner, inner), SweepDirection = SweepDirection.Counterclockwise });
            var rawGeo = new PathGeometry(); rawGeo.Figures.Add(raw); return rawGeo;
        }

        var figure = new PathFigure { StartPoint = At(outer, start + dOut), IsClosed = true };
        figure.Segments.Add(new ArcSegment { Point = At(outer, end - dOut), Size = new(outer, outer), SweepDirection = SweepDirection.Clockwise, IsLargeArc = (end - start - 2 * dOut) > 180 });
        figure.Segments.Add(new QuadraticBezierSegment { Point1 = At(outer, end), Point2 = At(outer - cr, end) });
        figure.Segments.Add(new LineSegment { Point = At(inner + cr, end) });
        figure.Segments.Add(new QuadraticBezierSegment { Point1 = At(inner, end), Point2 = At(inner, end - dIn) });
        figure.Segments.Add(new ArcSegment { Point = At(inner, start + dIn), Size = new(inner, inner), SweepDirection = SweepDirection.Counterclockwise, IsLargeArc = (end - start - 2 * dIn) > 180 });
        figure.Segments.Add(new QuadraticBezierSegment { Point1 = At(inner, start), Point2 = At(inner + cr, start) });
        figure.Segments.Add(new LineSegment { Point = At(outer - cr, start) });
        figure.Segments.Add(new QuadraticBezierSegment { Point1 = At(outer, start), Point2 = At(outer, start + dOut) });
        var geometry = new PathGeometry(); geometry.Figures.Add(figure); return geometry;
    }

    private (double Inner,double Outer,double Gap) Dimensions() =>
        RadialWheelSettings.GetStyleDimensions(wheel.Style);

    private (int Slot, bool Hub, int HubPage) Position(Point p) =>
        RadialWheelSettings.HitTest(p.X - 180, p.Y - 180, wheel.Style, wheel.Count, wheel.Pages.Length);

    private static void Put(Canvas target, UIElement element, double x, double y)
    {
        element.IsHitTestVisible = false;
        Canvas.SetLeft(element, x); Canvas.SetTop(element, y); target.Children.Add(element);
    }

    private static void Circle(Canvas target, double radius, Brush fill, Brush stroke, double weight = 1, bool dashed = false)
    {
        var circle = new Ellipse { Width = 2 * radius, Height = 2 * radius, Fill = fill, Stroke = stroke, StrokeThickness = weight };
        if (dashed) circle.StrokeDashArray = [3, 4];
        Put(target, circle, 180 - radius, 180 - radius);
    }

    private void Caption(Canvas target, string label, Point center, double y, double size, double width, Brush color)
    {
        var line = Text(label, size, color);
        line.TextAlignment = TextAlignment.Center; line.Width = width;
        Put(target, line, center.X - width / 2, center.Y + y);
    }

    private readonly Dictionary<string, BitmapImage> importedImages = new(StringComparer.OrdinalIgnoreCase);
    private FrameworkElement ActionIcon(WheelAction action, double size)
    {
        if (action.IconPath is { Length: > 0 } path && System.IO.Path.IsPathFullyQualified(path))
        {
            if (!importedImages.TryGetValue(path, out var bmp))
            {
                if (importedImages.Count >= 64) importedImages.Clear();
                bmp = new BitmapImage { DecodePixelWidth = 64, UriSource = new Uri(path) };
                importedImages[path] = bmp;
            }
            return new Image { Width = size, Height = size, Source = bmp, Stretch = Stretch.Uniform };
        }
        var icon = IconPaths.GetValueOrDefault(action.Icon, IconPaths["key"]);
        var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), icon);
        var vector = new ShapePath { Data = geometry, Fill = Ink("WheelAccent") };
        var viewport = new Canvas { Width = 24, Height = 24 };
        viewport.Children.Add(vector);
        return new Viewbox { Child = viewport, Width = size, Height = size };
    }

    private static void AddRimArc(Canvas target, double radius, double centerAngle, double spanDeg, Brush stroke, double thickness = 2.6)
    {
        double half = spanDeg * 0.5;
        var arc = new PathFigure { StartPoint = At(radius, centerAngle - half), IsClosed = false };
        arc.Segments.Add(new ArcSegment
        {
            Point = At(radius, centerAngle + half),
            Size = new(radius, radius),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = spanDeg > 180
        });
        var outline = new PathGeometry();
        outline.Figures.Add(arc);
        Put(target, new ShapePath
        {
            Data = outline,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        }, 0, 0);
    }

    private static void AddAmbientShadow(Canvas target, double radius, Color baseColor, double offsetY = 3.5)
    {
        if (baseColor.A == 0) return;
        (double Expand, double Factor)[] rings = [(9, 0.22), (5, 0.36), (2, 0.55)];
        foreach (var (expand, factor) in rings)
        {
            double r = radius + expand;
            byte a = (byte)Math.Clamp((int)Math.Round(baseColor.A * factor), 1, 255);
            var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = new SolidColorBrush(Color.FromArgb(a, baseColor.R, baseColor.G, baseColor.B)) };
            Put(target, e, 180 - r, 180 - r + offsetY);
        }
    }

    private static void AddFadedDivider(Canvas target, double rIn, double rOut, double angleDeg, Color color)
    {
        if (color.A == 0) return;
        var p1 = At(rIn, angleDeg);
        var p2 = At(rOut, angleDeg);
        double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            StartPoint = new(Math.Abs(dx) < 0.5 ? 0.5 : dx > 0 ? 0 : 1, Math.Abs(dy) < 0.5 ? 0.5 : dy > 0 ? 0 : 1),
            EndPoint = new(Math.Abs(dx) < 0.5 ? 0.5 : dx > 0 ? 1 : 0, Math.Abs(dy) < 0.5 ? 0.5 : dy > 0 ? 1 : 0)
        };
        var clear = Color.FromArgb(0, color.R, color.G, color.B);
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = clear });
        brush.GradientStops.Add(new GradientStop { Offset = 0.22, Color = color });
        brush.GradientStops.Add(new GradientStop { Offset = 0.78, Color = color });
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = clear });
        Put(target, new Line { X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y, Stroke = brush, StrokeThickness = 1 }, 0, 0);
    }

    private void DrawWheel()
    {
        if (Dial == null || DialRing == null || DialHub == null) return;
        DialRing.Children.Clear();
        DialHub.Children.Clear();
        var page = wheel.Pages[wheel.ActivePage];
        var (inner, outer, gap) = Dimensions();
        var panel = Ink("WheelFill"); var empty = Ink("WheelEmpty"); var border = Ink("WheelStroke");
        var faint = Ink("WheelFaint"); var muted = Ink("WheelMuted");
        var pal = ResolveDialBrushes();
        double step = 360d / wheel.Count;

        if (wheel.Style == WheelStyle.Disc)
        {
            AddAmbientShadow(DialRing, outer + 4, pal.ShadowColor, 4.0);
            Circle(DialRing, outer + 4, panel, border);
            for (int i = 0; i < wheel.Count; i++)
                AddFadedDivider(DialRing, inner + 8, outer - 4, i * step - step / 2, pal.DividerColor);
        }
        else if (wheel.Style == WheelStyle.Minimal)
        {
            AddAmbientShadow(DialRing, outer, pal.ShadowColor, 3.8);
            Circle(DialRing, outer, panel, border);
            for (int i = 0; i < wheel.Count; i++)
                AddFadedDivider(DialRing, inner + 9, outer - 9, i * step - step / 2, pal.DividerColor);
        }
        else if (wheel.Style == WheelStyle.Cards)
        {
            Circle(DialRing, 118, Transparent, border, 1, true);
        }
        else // Petals
        {
            AddAmbientShadow(DialRing, outer - 4, pal.ShadowColor, 3.5);
        }

        bool dragging = IsDragActive;
        for (int i = 0; i < wheel.Count; i++)
        {
            var action = page.Slots[i];
            bool isDrop = dragging && i == hovered;
            bool isSelected = i == selected;
            bool isHover = i == hovered;
            bool highlight = isDrop || isSelected || isHover;
            bool strong = isDrop || isSelected;
            double angle = i * step;
            Point pos;
            Shape shape;

            if (wheel.Style == WheelStyle.Cards)
            {
                double lift = strong ? 3.5 : isHover ? 2.0 : 0;
                pos = At((wheel.Count switch { 4 => 112, 6 => 118, _ => 124 }) + lift, angle);
                double width = wheel.Count == 8 ? 80 : 92;
                if (pal.ShadowColor.A > 0)
                {
                    var cardShadow = new Rectangle
                    {
                        Width = width + 2, Height = 56, RadiusX = 13, RadiusY = 13,
                        Fill = new SolidColorBrush(Color.FromArgb((byte)(pal.ShadowColor.A * 0.55), pal.ShadowColor.R, pal.ShadowColor.G, pal.ShadowColor.B))
                    };
                    Put(DialRing, cardShadow, pos.X - (width + 2) / 2, pos.Y - 27 + 2.5);
                }
                shape = new Rectangle { Width = width, Height = 54, RadiusX = 12, RadiusY = 12 };
                Put(DialRing, shape, pos.X - width / 2, pos.Y - 27);
                shape.Fill = strong ? pal.DropFill : isHover ? pal.HoverFill : action == null ? empty : panel;
                shape.Stroke = strong ? pal.DropBorder : isHover ? pal.HoverBorder : border;
                shape.StrokeThickness = strong ? 1.3 : 1;
                if (action == null && !highlight) shape.StrokeDashArray = [4, 3];
            }
            else if (wheel.Style == WheelStyle.Minimal)
            {
                pos = At((outer + inner) / 2, angle);
                shape = new ShapePath
                {
                    Data = Wedge(inner + 3, outer - 3, angle - step / 2 + 1.6, angle + step / 2 - 1.6),
                    StrokeLineJoin = PenLineJoin.Round
                };
                Put(DialRing, shape, 0, 0);
                shape.Fill = strong ? pal.DropFill : isHover ? pal.HoverFill : Transparent;
                shape.Stroke = strong ? pal.HoverBorder : isHover ? pal.SubtleHoverBorder : Transparent;
                shape.StrokeThickness = highlight ? 0.95 : 0;
            }
            else if (wheel.Style == WheelStyle.Disc)
            {
                pos = At((outer + inner) / 2, angle);
                shape = new ShapePath
                {
                    Data = Wedge(inner + 2, outer, angle - step / 2 + 1.2, angle + step / 2 - 1.2),
                    StrokeLineJoin = PenLineJoin.Round
                };
                Put(DialRing, shape, 0, 0);
                shape.Fill = strong ? pal.DropFill : isHover ? pal.HoverFill : Transparent;
                shape.Stroke = strong ? pal.HoverBorder : isHover ? pal.SubtleHoverBorder : Transparent;
                shape.StrokeThickness = highlight ? 0.95 : 0;
            }
            else // Petals
            {
                double lift = strong ? 3.5 : isHover ? 1.8 : 0;
                pos = At((outer + inner) / 2 + 2 + lift * 0.55, angle);
                shape = new ShapePath
                {
                    Data = Wedge(inner, outer + lift, angle - step / 2 + gap / 2, angle + step / 2 - gap / 2),
                    StrokeLineJoin = PenLineJoin.Round
                };
                Put(DialRing, shape, 0, 0);
                shape.Fill = strong ? pal.DropFill : isHover ? pal.HoverFill : action == null ? empty : panel;
                shape.Stroke = strong ? pal.DropBorder : isHover ? pal.HoverBorder : border;
                shape.StrokeThickness = 1.05;
                if (action == null && !highlight) shape.StrokeDashArray = [4, 3];
            }

            SetAccessibleName(shape, $"{i + 1} · " + (action == null ? T("空位", "Empty slot") : Label(action)), "Settings.Wheel.Slot." + i);
            if (action != null)
            {
                bool compactCard = wheel.Style == WheelStyle.Cards;
                double badgeSize = compactCard ? 24 : 30;
                double iconSize = compactCard ? 15 : 16;
                var badge = new Border
                {
                    Width = badgeSize,
                    Height = badgeSize,
                    CornerRadius = new(compactCard ? 7 : 9),
                    Background = highlight ? pal.IconBadgeHover : pal.IconBadge,
                    Child = ActionIcon(action, iconSize)
                };
                Put(DialRing, badge, pos.X - badgeSize / 2, pos.Y - (compactCard ? 21 : 25));
                var caption = Text(Label(action), compactCard ? 11 : 11.5, Foreground);
                caption.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
                caption.TextAlignment = TextAlignment.Center;
                caption.Width = compactCard ? 74 : 78;
                Put(DialRing, caption, pos.X - caption.Width / 2, pos.Y + (compactCard ? 6 : 9));
            }
            else if (isDrop)
            {
                Caption(DialRing, T("松手放入", "Drop here"), pos, -8, 11.5, 76, Foreground);
            }
            else
            {
                var plus = Text("+", wheel.Style == WheelStyle.Cards ? 17 : 18, highlight ? muted : faint);
                plus.FontWeight = Microsoft.UI.Text.FontWeights.Light;
                plus.Opacity = highlight ? 1.0 : 0.72;
                plus.TextAlignment = TextAlignment.Center;
                plus.Width = 44;
                Put(DialRing, plus, pos.X - 22, pos.Y + (highlight && wheel.Style != WheelStyle.Cards ? -18 : -13));
                if (highlight && wheel.Style != WheelStyle.Cards)
                {
                    var sub = Text(T("添加到此格", "Add here"), 9.5, muted);
                    sub.Opacity = 0.92;
                    sub.TextAlignment = TextAlignment.Center;
                    sub.Width = 72;
                    Put(DialRing, sub, pos.X - 36, pos.Y + 4);
                }
            }
        }

        // Recessed collar + floating hub + Variant B segmented circular page progress ring
        double hubR = inner - 5;
        if (wheel.Style is WheelStyle.Minimal or WheelStyle.Disc)
            Circle(DialHub, inner, pal.HubCollar, Transparent, 0);
        AddAmbientShadow(DialHub, hubR, pal.ShadowColor, 2.2);
        Circle(DialHub, hubR, Ink("WheelHub"), border, 1);

        int pageCount = Math.Max(1, wheel.Pages.Length);
        double progressR = hubR - 3.6;
        if (pageCount == 1)
        {
            Circle(DialHub, progressR, Transparent, pal.RimArc, 1.8);
        }
        else
        {
            double arcStep = 360d / pageCount;
            double gapDeg = Math.Min(16d, arcStep * 0.22);
            for (int p = 0; p < pageCount; p++)
            {
                bool isCur = p == wheel.ActivePage;
                bool isArcHover = !isCur && hoveredHubPage == p;
                double centerDeg = p * arcStep + arcStep * 0.5;
                var arcBrush = isCur ? pal.RimArc : isArcHover ? pal.AccentText : border;
                double arcThickness = isCur ? 2.4 : isArcHover ? 2.8 : 1.4;
                AddRimArc(DialHub, progressR, centerDeg, arcStep - gapDeg, arcBrush, arcThickness);
            }
        }

        var hub = new Point(180, 180);
        var hoverAction = hovered >= 0 && hovered < wheel.Count ? page.Slots[hovered] : null;
        if (hoverAction != null)
        {
            var title = Text(Label(hoverAction), 11.5, pal.AccentText);
            title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            title.TextAlignment = TextAlignment.Center;
            title.Width = 76;
            Put(DialHub, title, hub.X - 38, hub.Y - 14);
            Caption(DialHub, T("拖曳可互换", "Drag to swap"), hub, 3, 9, 76, muted);
        }
        else if (hoveredHubPage >= 0 && hoveredHubPage != wheel.ActivePage && pageCount > 1)
        {
            var targetTitle = Text(PageName(hoveredHubPage), 12, pal.AccentText);
            targetTitle.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            targetTitle.TextAlignment = TextAlignment.Center;
            targetTitle.Width = 76;
            Put(DialHub, targetTitle, hub.X - 38, hub.Y - 14);
            Caption(DialHub, T("点击跳转", "Click to jump"), hub, 3, 9.5, 76, muted);
        }
        else if (hubHovered && pageCount > 1)
        {
            var turnIcon = Text("↻", 15, pal.AccentText);
            turnIcon.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            turnIcon.TextAlignment = TextAlignment.Center;
            turnIcon.Width = 40;
            Put(DialHub, turnIcon, hub.X - 20, hub.Y - 19);
            Caption(DialHub, T("翻至下页", "Next page"), hub, 3, 10, 74, pal.AccentText);
        }
        else
        {
            AppIconAssets.SetImage(hubIcon, App.Preferences.Current.AppIcon);
            Put(DialHub, hubIcon, 171.5, 157);
            var pageLabel = Text($"{wheel.ActivePage + 1} / {pageCount}", 11.5, Foreground);
            pageLabel.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            pageLabel.TextAlignment = TextAlignment.Center;
            pageLabel.Width = 74;
            Put(DialHub, pageLabel, hub.X - 37, hub.Y + 4);
        }
    }

    private void SetHover(int slot)
    {
        if (hovered == slot) return;
        hovered = slot;
        UpdateHintText();
        DrawWheel();
    }

    private void Dial_Pressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Dial);
        if (!point.Properties.IsLeftButtonPressed || pointerId.HasValue) return;
        var hit = Position(point.Position);
        if (!hit.Hub && hit.Slot < 0) return;
        inGesture = false; pressed = hit.Hub ? -1 : hit.Slot; pointerId = e.Pointer.PointerId;
        Dial.CapturePointer(e.Pointer); e.Handled = true;
    }
    private void Dial_Moved(object sender, PointerRoutedEventArgs e)
    {
        if (pointerId.HasValue && pointerId != e.Pointer.PointerId) return;
        var hit = Position(e.GetCurrentPoint(Dial).Position);
        if (pointerId.HasValue && hit.Slot != pressed) inGesture = true;
        if (pressed is >= 0 and var startSlot && inGesture && wheel.Pages[wheel.ActivePage].Slots[startSlot] is { } moving)
            ShowDragGhost(moving, e.GetCurrentPoint(this).Position);
        bool nextHub = hit.Hub && !IsDragActive;
        int nextHubPage = nextHub ? hit.HubPage : -1;
        bool hubChanged = nextHub != hubHovered || nextHubPage != hoveredHubPage;
        hubHovered = nextHub;
        hoveredHubPage = nextHubPage;
        if (hovered != hit.Slot)
        {
            hovered = hit.Slot;
            UpdateHintText();
            DrawWheel();
        }
        else if (hubChanged)
        {
            DrawWheel();
        }
    }
    private void Dial_Exited(object sender, PointerRoutedEventArgs e)
    {
        if (!pointerId.HasValue && !libraryDragging && !externalDragging)
        {
            bool needDraw = hubHovered || hoveredHubPage != -1 || hovered != -1;
            hubHovered = false;
            hoveredHubPage = -1;
            hovered = -1;
            UpdateHintText();
            if (needDraw) DrawWheel();
        }
    }
    private async void Dial_Released(object sender, PointerRoutedEventArgs e)
    {
        if (pointerId != e.Pointer.PointerId || pressed is not {} start) return;
        var end = e.GetCurrentPoint(Dial).Position;
        bool moved = inGesture;
        pressed = null; pointerId = null; hovered = -1; hoveredHubPage = -1;
        Dial.ReleasePointerCapture(e.Pointer); ClearDragGhost(); e.Handled = true;
        await CompleteGesture(start, moved, end);
    }

    private async Task CompleteGesture(int start, bool moved, Point end)
    {
        var (target, hub, hubPage) = Position(end);
        if (hub && start == -1 && !moved)
        {
            if (hubPage >= 0 && hubPage != wheel.ActivePage) await JumpToPage(hubPage);
            else await Flip(1);
            return;
        }
        if (target >= 0)
        {
            if (start == target && !moved) selected = selected == target ? -1 : target;
            else if (start >= 0 && wheel.Pages[wheel.ActivePage].Slots[start] != null)
            {
                int page = wheel.ActivePage;
                await save(w => w.Swap(page, start, target));
            }
        }
        DrawWheel();
    }
    private void Dial_CaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (pointerId != e.Pointer.PointerId) return;
        pointerId = null; pressed = null; ClearDragGhost(); SetHover(-1);
    }
    private async void Dial_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var position = e.GetPosition(Dial);
        if (Position(position).Slot < 0) return;
        e.Handled = true; await ClearAt(position);
    }

    private async Task ClearAt(Point position)
    {
        var (slot, _, _) = Position(position);
        if (slot < 0) return;
        int page = wheel.ActivePage; await save(w => w.Bind(page, slot, null));
    }
    private async void Dial_Wheel(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Dial);
        if (Grid.GetRow(Library) > 0 && (point.Position.X < 0 || point.Position.Y < 0 ||
            point.Position.X > Dial.ActualWidth || point.Position.Y > Dial.ActualHeight)) return;
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0 || wheel.Pages.Length <= 1) return;
        e.Handled = true; await Flip(delta < 0 ? 1 : -1);
    }

    private void Dial_DragOver(object sender, DragEventArgs e)
    {
        bool canDrop = e.DataView.Contains(StandardDataFormats.StorageItems) || dragAction != null && e.DataView.Contains(DragFormat);
        externalDragging = canDrop;
        int slot = canDrop ? Position(e.GetPosition(Dial)).Slot : -1;
        SetHover(slot); e.AcceptedOperation = slot >= 0 ? DataPackageOperation.Copy : DataPackageOperation.None;
        e.DragUIOverride.IsCaptionVisible = false; e.Handled = true;
    }
    private void Dial_DragLeave(object sender, DragEventArgs e) { externalDragging = false; SetHover(-1); }
    private async void Dial_Drop(object sender, DragEventArgs e)
    {
        externalDragging = false;
        int slot = Position(e.GetPosition(Dial)).Slot, page = wheel.ActivePage;
        if (slot < 0) { SetHover(-1); return; }
        e.Handled = true; e.AcceptedOperation = DataPackageOperation.Copy;
        var deferral = e.GetDeferral();
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
                await BindStorageDrop(e.DataView, page, slot);
            else if (dragAction is {} action && e.DataView.Contains(DragFormat))
                await save(w => w.Bind(page, slot, action));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { Status(ex.Message); }
        finally { SetHover(-1); deferral.Complete(); }
    }

    private async Task BindStorageDrop(DataPackageView data, int page, int slot)
    {
        var files = await data.GetStorageItemsAsync();
        if (files.FirstOrDefault() is {} entry && !string.IsNullOrWhiteSpace(entry.Path))
            await save(w => w.Bind(page, slot, WheelCatalog.FromPath(entry.Path)));
    }
}

