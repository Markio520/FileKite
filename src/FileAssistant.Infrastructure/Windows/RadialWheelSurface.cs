using System.ComponentModel;
using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;
using static FileAssistant.Infrastructure.Windows.RadialWheelWin32;

namespace FileAssistant.Infrastructure.Windows;
/// <summary>One premultiplied BGRA DIB supplies all four wheel shapes to the compositor.</summary>
internal sealed unsafe class RadialWheelSurface : IDisposable
{
    private sealed class Dib : IDisposable
    {
        public readonly int Width, Height;
        public readonly nint Dc, Bits;
        private readonly nint bitmap, original;
        public Dib(int width, int height)
        {
            Width = width;
            Height = height;
            Dc = CreateCompatibleDC(0);
            var info = new BitmapInfo
            {
                Size = Marshal.SizeOf<BitmapInfo>(),
                Width = width,
                Height = -height,
                Planes = 1,
                Bits = 32
            };
            bitmap = CreateDIBSection(Dc, info, 0, out Bits, 0, 0);
            if (bitmap != 0 && Dc != 0)
                original = SelectObject(Dc, bitmap);
            if (original == 0 || original == -1)
            {
                Dispose();
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        public void Dispose()
        {
            if (original != 0 && original != -1)
                SelectObject(Dc, original);
            if (bitmap != 0)
                DeleteObject(bitmap);
            if (Dc != 0)
                DeleteDC(Dc);
        }
    }

    private readonly int size;
    private readonly Point topLeft;
    private readonly double scale;
    private readonly Dib bitmap, mask;
    private readonly Dictionary<(string Face, int Height, int Weight), nint> fonts = [];
    private readonly string iconDirectory;
    private readonly Dictionary<WheelAction, ShellFileIcon.Pixels?> icons = [];
    private uint? themeAccentArgb;
    private string? configuredBrandPath;
    private string? cachedBrandPath;
    private ShellFileIcon.Pixels? cachedBrandIcon;
    private WheelAction?[]? displayedSlots;
    private string textFace = "Segoe UI";
    private nint window;
    private WheelMotion motion = WheelMotion.Identity;

    internal readonly record struct WheelMotion(
        double RingAngleRad,
        double RingScale,
        double RingOpacity,
        int DisplayPage,
        int PrevHover,
        double HoverProgress,
        double PrevHoverProgress,
        double HubPulse)
    {
        public static readonly WheelMotion Identity = new(0, 1, 1, -1, -1, 1, 0, 0);
    }

    internal void SetMotion(WheelMotion next) => motion = next;

    internal static RadialWheelSurface AtCursor(Point at, string iconDirectory)
    {
        nint monitor = MonitorFromPoint(at, 2);
        var info = new RadialWheelWin32.Monitor
        {
            Bytes = Marshal.SizeOf<RadialWheelWin32.Monitor>()
        };
        if (!GetMonitorInfoW(monitor, ref info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        uint dpi = GetDpiForMonitor(monitor, 0, out uint actual, out _) == 0 ? actual : 96;
        return new(at, info.Work, dpi, iconDirectory);
    }

    internal RadialWheelSurface(Point at, Rect work, uint dpi, string iconDirectory)
    {
        this.iconDirectory = iconDirectory;
        // Bound the physical backing even on a high-density screen. The shape and text
        // use this same scale, so clipping, pointer geometry and rasterization agree.
        size = Math.Min(Math.Min(work.Right - work.Left, work.Bottom - work.Top), Math.Clamp((int)(360 * dpi / 96), 240, 448));
        if (size < 32)
            throw new InvalidOperationException("No usable work area for the shortcut wheel.");
        scale = size / 360d;
        topLeft = new(Math.Clamp(at.X - size / 2, work.Left, work.Right - size),
            Math.Clamp(at.Y - size / 2, work.Top, work.Bottom - size));
        bitmap = new(size, size);
        try
        {
            mask = new((int)Math.Ceiling(106 * scale), (int)Math.Ceiling(30 * scale));
            window = CreateWindowExW(0x00080000 | 0x08000000 | 0x80 | 0x8 | 0x20, "STATIC", "FileKite.RadialWheel",
                0x80000000, topLeft.X, topLeft.Y, size, size, 0, 0, GetModuleHandleW(null), 0);
            if (window == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            SetBkMode(mask.Dc, 1);
            SetTextColor(mask.Dc, 0x00FFFFFF);
        }
        catch
        {
            mask?.Dispose();
            bitmap.Dispose();
            throw;
        }
    }

    private static (double Inner, double Outer) Radii(WheelStyle style)
    {
        var (inner, outer, _) = RadialWheelSettings.GetStyleDimensions(style);
        return (inner, outer);
    }

    private (double X, double Y) Local(Point p) => ((p.X - topLeft.X) / scale - 180, (p.Y - topLeft.Y) / scale - 180);

    public bool InCenter(Point p, WheelStyle style)
    {
        var (x, y) = Local(p);
        return RadialWheelSettings.HitTest(x, y, style, 8, 1).Hub;
    }

    public int HitHubPage(Point p, WheelStyle style, int pageCount)
    {
        var (x, y) = Local(p);
        return RadialWheelSettings.HitTest(x, y, style, 8, pageCount).HubPage;
    }

    public int Hit(Point p, WheelStyle style, int count)
    {
        var (x, y) = Local(p);
        return RadialWheelSettings.HitTest(x, y, style, count, 1).Slot;
    }

    private static int Slot(double angle, int count) => RadialWheelSettings.SlotFromAngle(angle, count);

    private readonly record struct Palette(
        uint Fill, uint Empty, uint Stroke, uint Divider, uint Hub, uint HubStroke,
        uint Accent, uint AccentText, uint Selected, uint SelectedOuter, uint HoverStroke, uint RimArc,
        uint Text, uint Muted, uint Faint)
    {
        public static Palette For(bool dark, uint? accentArgb = null)
        {
            uint accent = accentArgb is > 0 ? (0xFF000000u | (accentArgb.Value & 0x00FFFFFFu)) : (dark ? 0xFFC24B44u : 0xFF292E25u);
            uint accentText = dark ? BlendArgb(accent, 0xFFFFFFFFu, 0.24, 0xFFu) : accent;
            uint selected = dark ? 0xF42E3341u : 0xF5EAEAE5u;
            uint selectedOuter = dark ? 0xFC363C4Cu : 0xFCE2E2DCu;
            uint hoverStroke = dark ? 0x3AFFFFFFu : 0x2C252620u;
            uint rimArc = WithAlpha(accent, dark ? 0xE8u : 0xCCu);
            return dark
                ? new(0xF2212530u, 0xD8191D26u, 0x26FFFFFFu, 0x18FFFFFFu, 0xF81B1F28u, 0x2EFFFFFFu,
                    accent, accentText, selected, selectedOuter, hoverStroke, rimArc,
                    0xFFF2F3F7u, 0xFF9EA4B3u, 0xFF707686u)
                : new(0xFAFFFFFFu, 0xE8F6F5F0u, 0x24252620u, 0x16252620u, 0xFCFFFFFFu, 0x26252620u,
                    accent, accentText, selected, selectedOuter, hoverStroke, rimArc,
                    0xFF22241Eu, 0xFF65685Eu, 0xFF94978Cu);
        }

        public static uint BlendArgb(uint bg, uint fg, double ratio, uint alpha)
        {
            int br = (int)((bg >> 16) & 255), bgc = (int)((bg >> 8) & 255), bb = (int)(bg & 255);
            int fr = (int)((fg >> 16) & 255), fgc = (int)((fg >> 8) & 255), fb = (int)(fg & 255);
            uint r = (uint)Math.Clamp((int)Math.Round(br + (fr - br) * ratio), 0, 255);
            uint g = (uint)Math.Clamp((int)Math.Round(bgc + (fgc - bgc) * ratio), 0, 255);
            uint b = (uint)Math.Clamp((int)Math.Round(bb + (fb - bb) * ratio), 0, 255);
            return ((alpha & 255) << 24) | (r << 16) | (g << 8) | b;
        }

        public static uint LerpArgb(uint a, uint b, double t)
        {
            int aa = (int)((a >> 24) & 255), ar = (int)((a >> 16) & 255), ag = (int)((a >> 8) & 255), ab = (int)(a & 255);
            int ba = (int)((b >> 24) & 255), br = (int)((b >> 16) & 255), bg = (int)((b >> 8) & 255), bb = (int)(b & 255);
            uint oa = (uint)Math.Clamp((int)Math.Round(aa + (ba - aa) * t), 0, 255);
            uint or = (uint)Math.Clamp((int)Math.Round(ar + (br - ar) * t), 0, 255);
            uint og = (uint)Math.Clamp((int)Math.Round(ag + (bg - ag) * t), 0, 255);
            uint ob = (uint)Math.Clamp((int)Math.Round(ab + (bb - ab) * t), 0, 255);
            return (oa << 24) | (or << 16) | (og << 8) | ob;
        }

        public static uint WithAlpha(uint argb, uint alpha) =>
            ((alpha & 255) << 24) | (argb & 0x00FFFFFFu);

        public static uint MulAlpha(uint argb, double factor)
        {
            uint a = (uint)Math.Clamp((int)Math.Round(((argb >> 24) & 255) * factor), 0, 255);
            return (a << 24) | (argb & 0x00FFFFFFu);
        }
    }

    internal void ConfigureTheme(uint? accentArgb, string? brandIconPath)
    {
        themeAccentArgb = accentArgb;
        configuredBrandPath = brandIconPath;
    }

    public void Paint(RadialWheelSettings settings, int page, int hover, bool dark, InterfaceLanguage language, Func<WheelAction, string> label, int hoverHubPage = -1)
    {
        textFace = language switch
        {
            InterfaceLanguage.TraditionalChinese => "Microsoft JhengHei UI",
            InterfaceLanguage.SimplifiedChinese => "Microsoft YaHei UI",
            _ => "Segoe UI"
        };
        var colors = Palette.For(dark, themeAccentArgb);
        var m = motion;
        int renderPage = m.DisplayPage >= 0 && m.DisplayPage < settings.Pages.Length ? m.DisplayPage : page;
        double ringScale = m.RingScale > 0.05 ? m.RingScale : 1.0;
        double ringOpacity = Math.Clamp(m.RingOpacity, 0, 1);
        var slots = settings.Pages[renderPage].Slots;
        int count = settings.Count;
        var style = settings.Style;
        if (!ReferenceEquals(displayedSlots, slots))
        {
            icons.Clear();
            displayedSlots = slots;
        }

        DrawShapes(style, count, slots, hover, page, settings.Pages.Length, hoverHubPage, colors, dark, m, ringScale, ringOpacity);
        var (inner, outer) = Radii(style);
        bool cards = style == WheelStyle.Cards;
        string Lang(string simplified, string traditional, string english) => language switch
        {
            InterfaceLanguage.TraditionalChinese => traditional,
            InterfaceLanguage.English => english,
            _ => simplified
        };
        if (ringOpacity > 0.02)
        {
            for (int i = 0; i < count; i++)
            {
                double fw = i == hover ? m.HoverProgress : i == m.PrevHover ? m.PrevHoverProgress : 0;
                double a = i * Math.Tau / count + m.RingAngleRad;
                double baseR = cards ? CardRadius(count) : (inner + outer) / 2 + (style == WheelStyle.Petals ? 2 : 0);
                double lift = (style is WheelStyle.Petals or WheelStyle.Cards ? 2.6 : 0.8) * fw;
                double r = (baseR + lift) * ringScale;
                double x = 180 + r * Math.Sin(a), y = 180 - r * Math.Cos(a);
                uint fg = colors.Text;
                if (slots[i] is { } action)
                {
                    if (!DrawIcon(action, x, y - 11, ringOpacity))
                        Text(Glyph(action.Icon), x, y - 11, 19, 22, colors.AccentText, icon: true, opacity: ringOpacity);
                    Text(label(action), x, y + 14, 11.5, cards ? 78 : 80, fg, opacity: ringOpacity);
                }
                else
                {
                    uint plusColor = fw > 0.01 ? Palette.LerpArgb(colors.Faint, colors.Muted, fw) : colors.Faint;
                    Text("+", x, y - (fw > 0.05 && !cards ? 7 : 1), 18, 30, plusColor, opacity: ringOpacity * (0.72 + 0.28 * fw));
                    if (fw > 0.05 && !cards)
                        Text(Lang("未配置", "未設定", "Empty"), x, y + 13, 10.5, 70, colors.Muted, opacity: ringOpacity * fw);
                }
            }
        }

        var selected = hover >= 0 && renderPage == page ? slots[hover] : null;
        if (selected != null)
        {
            Text(label(selected), 180, 173, 12.5, 80, colors.AccentText);
            Text(selected.Id == "wheel-next" ? Lang("松手翻页", "放開翻頁", "Release to turn") :
                Lang("松手执行", "放開執行", "Release to run"), 180, 191, 10.5, 82, colors.Muted);
        }
        else if (hoverHubPage >= 0 && hoverHubPage != page && settings.Pages.Length > 1)
        {
            Text(Lang($"第 {hoverHubPage + 1} 页", $"第 {hoverHubPage + 1} 頁", $"Page {hoverHubPage + 1}"), 180, 173, 12.5, 80, colors.AccentText);
            Text(Lang("点击跳转", "點擊跳轉", "Click to jump"), 180, 191, 10.5, 82, colors.Muted);
        }
        else
        {
            if (!DrawBrandIcon(configuredBrandPath, 180, 166, 20))
                DrawKite(colors.Accent);
            Text($"{page + 1} / {settings.Pages.Length}", 180, 192, 12, 74, colors.Text);
        }

        var zero = new Point(0, 0);
        var blend = new Blend
        {
            Alpha = 255,
            Format = 1
        };
        if (!UpdateLayeredWindow(window, 0, topLeft, new Size(size, size), bitmap.Dc, zero, 0, blend, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        ShowWindow(window, 8); // SW_SHOWNA
    }

    private static double CardRadius(int count) => count switch
    {
        4 => 112,
        6 => 118,
        _ => 124
    };
    // Signed-distance coverage yields a one-device-pixel antialiased edge with no multisample buffer.
    private static uint Shape(uint below, double distance, uint fill, uint border, double stroke, double scale)
    {
        double coverage = Math.Clamp(.5 - (distance - stroke / 2) * scale, 0, 1);
        if (coverage == 0)
            return below;
        double inside = Math.Clamp(.5 - (distance + stroke / 2) * scale, 0, 1);
        return Over(Over(below, fill, inside), border, coverage - inside);
    }

    // below is already premultiplied; paint is straight ARGB.
    private static uint Over(uint below, uint paint, double coverage)
    {
        uint a = (uint)((paint >> 24) * coverage + .5);
        if (a == 0) return below;
        uint inv = 255 - a;
        uint b = ((below & 255) * inv + (paint & 255) * a + 127) / 255;
        uint g = (((below >> 8) & 255) * inv + ((paint >> 8) & 255) * a + 127) / 255;
        uint r = (((below >> 16) & 255) * inv + ((paint >> 16) & 255) * a + 127) / 255;
        return ((a + ((below >> 24) * inv + 127) / 255) << 24) | (r << 16) | (g << 8) | b;
    }

    private static double RoundedWedge(double r, double inner, double outer, double relative, double halfSector, double corner)
    {
        double dIn = inner - r;
        double dOut = r - outer;
        double dRad = (Math.Abs(relative) - halfSector) * r;
        if (corner <= 0)
            return Math.Max(Math.Max(dIn, dOut), dRad);
        double qRadial = Math.Max(dIn + corner, dOut + corner);
        double qRad = dRad + corner;
        double ox = Math.Max(qRadial, 0), oy = Math.Max(qRad, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qRadial, qRad), 0) - corner;
    }

    private static double ArcPillCoverage(double r, double relative, double arcR, double arcHalf, double halfThick, double scale)
    {
        double absRel = Math.Abs(relative);
        double dist;
        if (absRel <= arcHalf)
            dist = Math.Abs(r - arcR);
        else
        {
            double dAng = absRel - arcHalf;
            double d2 = r * r + arcR * arcR - 2 * r * arcR * Math.Cos(dAng);
            dist = Math.Sqrt(Math.Max(0, d2));
        }
        return Math.Clamp(0.5 + (halfThick - dist) * scale, 0, 1);
    }

    private void DrawShapes(WheelStyle style, int count, WheelAction?[] slots, int hover, int page, int pageCount, int hoverHubPage, Palette p, bool dark,
        WheelMotion m, double ringScale, double ringOpacity)
    {
        var (inner, outer) = Radii(style);
        double hubBase = inner - 5;
        double hub = hubBase * (1 + 0.025 * m.HubPulse);
        double step = Math.Tau / count;
        double halfStep = step * 0.5;
        double petalGap = 4.4 * Math.PI / 360;
        uint shadowTint = dark ? 0x42000000u : 0x161E201Bu;
        uint hubShadowTint = dark ? 0x36000000u : 0x121E201Bu;
        uint hubStroke = p.HubStroke;

        Span<double> centersX = stackalloc double[8], centersY = stackalloc double[8], slotFocus = stackalloc double[8];
        for (int i = 0; i < count; i++)
        {
            double fw = i == hover ? m.HoverProgress : i == m.PrevHover ? m.PrevHoverProgress : 0;
            slotFocus[i] = fw;
            double cardR = (CardRadius(count) + 3.2 * fw) * ringScale;
            double a = i * step + m.RingAngleRad;
            centersX[i] = cardR * Math.Sin(a);
            centersY[i] = -cardR * Math.Cos(a);
        }

        double maxR = 178;
        double maxRSq = maxR * maxR;
        double invRingScale = 1.0 / ringScale;
        uint* target = (uint*)bitmap.Bits;
        for (int iy = 0; iy < size; iy++)
        {
            double y = (iy + .5) / scale - 180;
            double ySq = y * y;
            for (int ix = 0; ix < size; ix++)
            {
                double x = (ix + .5) / scale - 180;
                double rSq = x * x + ySq;
                if (rSq > maxRSq)
                {
                    *target++ = 0;
                    continue;
                }

                double r = Math.Sqrt(rSq);
                uint pix = 0;
                double rRing = r * invRingScale;

                // Soft ambient floating shadow behind wheel perimeter
                double shadowEdge = style == WheelStyle.Disc ? outer + 4 : outer;
                if (style != WheelStyle.Cards && ringOpacity > 0.02 && rRing > shadowEdge - 1 && rRing < shadowEdge + 12)
                {
                    double t = 1 - Math.Clamp((rRing - (shadowEdge - 1)) / 13d, 0, 1);
                    pix = Over(0, shadowTint, t * t * ringOpacity);
                }

                if (r <= hub + 1)
                {
                    pix = Shape(pix, r - hub, p.Hub, hubStroke, 1.05, scale);
                    double progR = hub - 3.6;
                    if (Math.Abs(r - progR) < 2.6)
                    {
                        if (pageCount <= 1)
                        {
                            double cov = Math.Clamp(0.5 + (0.9 - Math.Abs(r - progR)) * scale, 0, 1);
                            if (cov > 0) pix = Over(pix, p.RimArc, cov);
                        }
                        else
                        {
                            double aHub = Math.Atan2(x, -y);
                            if (aHub < 0) aHub += Math.Tau;
                            double arcStep = Math.Tau / pageCount;
                            int seg = Math.Min(pageCount - 1, (int)(aHub / arcStep));
                            double rel = aHub - (seg + 0.5) * arcStep;
                            double gapRad = Math.Min(16.0 * Math.PI / 180.0, arcStep * 0.22);
                            double arcHalf = (arcStep - gapRad) * 0.5;
                            bool isCur = seg == page;
                            bool isArcHover = !isCur && seg == hoverHubPage;
                            double halfThick = isCur ? 1.2 : isArcHover ? 1.45 : 0.72;
                            uint arcColor = isCur ? p.RimArc : isArcHover ? Palette.LerpArgb(p.Stroke, p.RimArc, 0.85) : p.Stroke;
                            double cov = ArcPillCoverage(r, rel, progR, arcHalf, halfThick, scale);
                            if (cov > 0) pix = Over(pix, arcColor, cov);
                        }
                    }
                    *target++ = pix;
                    continue;
                }

                // Subtle soft halo around center hub
                if (r > hub && r < hub + 5.5)
                {
                    double t = 1 - Math.Clamp((r - hub) / 5.5, 0, 1);
                    pix = Over(pix, hubShadowTint, t * t);
                }

                if (ringOpacity > 0.02)
                {
                    double angle = Math.Atan2(x, -y);
                    double angleRing = angle - m.RingAngleRad;
                    int slot = Slot(angleRing, count);
                    double fw = slotFocus[slot];
                    bool empty = slots[slot] == null;

                    if (style == WheelStyle.Cards)
                    {
                        if (Math.Abs(rRing - 118) < 1.2 && ((int)((angleRing + Math.PI) * 118) / 4 & 1) == 0)
                            pix = Over(pix, p.Stroke, Math.Clamp(1.2 - Math.Abs(rRing - 118), 0, 1) * ringOpacity);

                        double halfW = ((count == 8 ? 40 : 46) + 1.4 * fw) * ringScale;
                        double halfH = (27 + 1.1 * fw) * ringScale;
                        double corner = 12 * ringScale;
                        double qx = Math.Abs(x - centersX[slot]) - halfW + corner;
                        double qy = Math.Abs(y - centersY[slot]) - halfH + corner;
                        double dx = Math.Max(qx, 0), dy = Math.Max(qy, 0);
                        double d = Math.Sqrt(dx * dx + dy * dy) + Math.Min(Math.Max(qx, qy), 0) - corner;

                        if (d > 0 && d < 7)
                        {
                            double st = 1 - d / 7.0;
                            pix = Over(pix, shadowTint, st * st * (0.75 + 0.55 * fw) * ringOpacity);
                        }

                        uint restFill = empty ? p.Empty : p.Fill;
                        uint fill = fw > 0.001 ? Palette.LerpArgb(restFill, p.SelectedOuter, fw) : restFill;
                        uint restStroke = empty && ((int)((x + y + 400) / 5) & 1) == 0 ? 0u : p.Stroke;
                        uint border = fw > 0.001 ? Palette.LerpArgb(restStroke, p.HoverStroke, fw) : restStroke;
                        pix = Shape(pix, d, Palette.MulAlpha(fill, ringOpacity), Palette.MulAlpha(border, ringOpacity), 1.0 + 0.15 * fw, scale);
                    }
                    else
                    {
                        double relative = Math.IEEERemainder(angleRing - slot * step, Math.Tau);
                        double tRad = Math.Clamp((rRing - inner) / (outer - inner), 0, 1);

                        if (style == WheelStyle.Disc)
                        {
                            pix = Shape(pix, rRing - outer - 4, Palette.MulAlpha(p.Fill, ringOpacity), Palette.MulAlpha(p.Stroke, ringOpacity), 1, scale);
                            // Whisper-thin radial slot dividers
                            if (rRing > inner + 6 && rRing < outer - 2)
                            {
                                double bDist = (halfStep - Math.Abs(relative)) * rRing;
                                if (bDist < 1.2)
                                {
                                    double cov = Math.Clamp(0.5 - (bDist - 0.45) * scale, 0, 1);
                                    pix = Over(pix, p.Divider, cov * ringOpacity);
                                }
                            }
                            if (fw > 0.001)
                            {
                                double dInset = RoundedWedge(rRing, inner + 2, outer, relative, halfStep - 1.2 * Math.PI / 180, 6.0);
                                uint hiFill = Palette.BlendArgb(p.Selected, p.SelectedOuter, tRad, (uint)Math.Round(248 * fw * ringOpacity));
                                uint hiBorder = Palette.MulAlpha(p.HoverStroke, 0.55 * fw * ringOpacity);
                                pix = Shape(pix, dInset, hiFill, hiBorder, 0.9, scale);
                            }
                        }
                        else if (style == WheelStyle.Minimal)
                        {
                            uint minBase = dark ? 0xE61C202Au : 0xF2FCFBF8u;
                            pix = Shape(pix, rRing - outer, Palette.MulAlpha(minBase, ringOpacity), Palette.MulAlpha(p.Stroke, ringOpacity), 1, scale);
                            if (rRing < inner)
                            {
                                uint collar = dark ? 0x8812151Cu : 0x90ECEBE4u;
                                pix = Over(pix, collar, Math.Clamp(.5 + (inner - rRing) * scale, 0, 1) * ringOpacity);
                            }
                            // Whisper-thin radial slot dividers
                            if (rRing > inner + 9 && rRing < outer - 9)
                            {
                                double bDist = (halfStep - Math.Abs(relative)) * rRing;
                                if (bDist < 1.2)
                                {
                                    double edgeFade = Math.Clamp(Math.Min(rRing - (inner + 9), (outer - 9) - rRing) / 16.0, 0, 1);
                                    double cov = Math.Clamp(0.5 - (bDist - 0.45) * scale, 0, 1);
                                    pix = Over(pix, p.Divider, cov * edgeFade * ringOpacity);
                                }
                            }
                            if (fw > 0.001)
                            {
                                double dInset = RoundedWedge(rRing, inner + 3, outer - 3, relative, halfStep - 1.5 * Math.PI / 180, 7.0);
                                uint hiFill = Palette.BlendArgb(p.Selected, p.SelectedOuter, tRad, (uint)Math.Round(246 * fw * ringOpacity));
                                uint hiBorder = Palette.MulAlpha(p.HoverStroke, 0.42 * fw * ringOpacity);
                                pix = Shape(pix, dInset, hiFill, hiBorder, 0.85, scale);
                            }
                        }
                        else // Petals
                        {
                            double lift = 3.5 * fw;
                            double dPetal = RoundedWedge(rRing, inner, outer + lift, relative, halfStep - petalGap, 7.5);
                            uint restFill = empty ? p.Empty : p.Fill;
                            uint hiFill = Palette.BlendArgb(p.Selected, p.SelectedOuter, tRad, (uint)((p.SelectedOuter >> 24) & 255));
                            uint fill = fw > 0.001 ? Palette.LerpArgb(restFill, hiFill, fw) : restFill;
                            uint restStroke = empty && ((int)((rRing + (angleRing + Math.PI) * rRing) / 5) & 1) == 0 ? 0u : p.Stroke;
                            uint border = fw > 0.001 ? Palette.LerpArgb(restStroke, p.HoverStroke, fw) : restStroke;
                            pix = Shape(pix, dPetal, Palette.MulAlpha(fill, ringOpacity), Palette.MulAlpha(border, ringOpacity), 1.0, scale);
                        }
                    }
                }

                *target++ = pix;
            }
        }
    }

    private void Dot(double cx, double cy, double r, uint color)
    {
        int top = (int)((cy - r) * scale) - 1, left = (int)((cx - r) * scale) - 1;
        for (int y = top; y < (cy + r) * scale + 1; y++)
            for (int x = left; x < (cx + r) * scale + 1; x++)
            {
                double dx = (x + .5) / scale - cx, dy = (y + .5) / scale - cy;
                double coverage = Math.Clamp(.5 + (r - Math.Sqrt(dx * dx + dy * dy)) * scale, 0, 1);
                uint* pixel = (uint*)bitmap.Bits + y * size + x;
                *pixel = Over(*pixel, color, coverage);
            }
    }

    private void DrawKite(uint color)
    {
        // The reference mark has two nested four-sided paths in a 24-unit view box.
        const double svgScale = .68;
        for (int y = (int)(157 * scale); y < 175 * scale; y++)
        {
            for (int x = (int)(172 * scale); x < 189 * scale; x++)
            {
                double dx = Math.Abs(((x + .5) / scale - 172) / svgScale - 12);
                double localY = ((y + .5) / scale - 158) / svgScale;
                double outside = Math.Max((2 + dx - localY) / Math.Sqrt(2), (localY - 22 + 1.5 * dx) / Math.Sqrt(3.25));
                const double innerSlope = 7.4 / 4.8;
                double inside = Math.Max((5.4 + dx - localY) / Math.Sqrt(2), (localY - 17.6 + innerSlope * dx) / Math.Sqrt(1 + innerSlope * innerSlope));
                double coverage = Math.Clamp(.5 - Math.Max(outside, -inside) * scale * svgScale, 0, 1);
                uint* pixel = (uint*)bitmap.Bits + y * size + x;
                *pixel = Over(*pixel, color, coverage);
            }
        }
    }

    private bool DrawBrandIcon(string? brandIconPath, double x, double y, double logicalSize)
    {
        string? resolved = !string.IsNullOrWhiteSpace(brandIconPath) && File.Exists(brandIconPath)
            ? brandIconPath
            : DefaultBrandIconPath();
        if (!string.Equals(cachedBrandPath, resolved, StringComparison.OrdinalIgnoreCase))
        {
            cachedBrandPath = resolved;
            cachedBrandIcon = RadialWheelIconCache.ReadBrandIcon(resolved, (int)Math.Ceiling(logicalSize * scale * 2));
        }
        return cachedBrandIcon is { } image && BlitImage(image, x, y, logicalSize);
    }

    private static string? DefaultBrandIconPath()
    {
        foreach (var name in new[] { "cobalt.png", "charcoal.png", "pine.png", "vermilion.png", "amber.png" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcons", name);
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private void Text(string text, double x, double y, double height, int width, uint color, bool icon = false, double opacity = 1)
    {
        if (opacity <= 0.01) return;
        var key = (icon ? "Segoe Fluent Icons" : textFace, (int)Math.Round(height * scale), icon ? 400 : 500);
        if (!fonts.TryGetValue(key, out var font))
        {
            font = CreateFontW(-key.Item2, 0, 0, 0, key.Item3, 0, 0, 0, 1, 0, 0, 4, 0, key.Item1);
            if (font == 0)
                return;
            fonts.Add(key, font);
        }

        int w = Math.Clamp((int)Math.Round(width * scale), 1, mask.Width);
        int h = Math.Clamp((int)Math.Ceiling((height + 6) * scale), 1, mask.Height);
        var rect = new Rect
        {
            Right = w,
            Bottom = h
        };
        var pixels = (uint*)mask.Bits;
        new Span<uint>(pixels, mask.Width * mask.Height).Clear();
        var original = SelectObject(mask.Dc, font);
        DrawTextW(mask.Dc, text, text.Length, ref rect, 0x1 | 0x4 | 0x20 | 0x800 | 0x8000); // centered, single line, no mnemonic, ellipsis
        SelectObject(mask.Dc, original);
        GdiFlush();
        int left = (int)Math.Round(x * scale - w / 2d), top = (int)Math.Round(y * scale - h / 2d);
        double inv255 = opacity / 255d;
        for (int iy = 0; iy < h; iy++)
        {
            int dy = iy + top;
            if ((uint)dy >= (uint)size) continue;
            uint* dest = (uint*)bitmap.Bits + dy * size;
            uint* src = pixels + iy * mask.Width;
            for (int ix = 0; ix < w; ix++)
            {
                int dx = ix + left;
                if ((uint)dx >= (uint)size) continue;
                uint alpha = src[ix] & 255;
                if (alpha != 0)
                    dest[dx] = Over(dest[dx], color, alpha * inv255);
            }
        }
    }

    private bool DrawIcon(WheelAction action, double x, double y, double opacity = 1)
    {
        if (!icons.TryGetValue(action, out var image))
            icons[action] = image = RadialWheelIconCache.Read(action, iconDirectory);
        return image != null && BlitImage(image, x, y, 20, opacity);
    }

    private bool BlitImage(ShellFileIcon.Pixels image, double x, double y, double logicalSize, double opacity = 1)
    {
        if (opacity <= 0.01) return true;
        double fit = logicalSize * scale / Math.Max(image.Width, image.Height);
        int width = Math.Max(1, (int)Math.Round(image.Width * fit)), height = Math.Max(1, (int)Math.Round(image.Height * fit));
        int left = (int)Math.Round(x * scale - width / 2d), top = (int)Math.Round(y * scale - height / 2d);
        var src = image.Bgra;
        for (int iy = 0; iy < height; iy++)
        {
            int dy = top + iy;
            if ((uint)dy >= (uint)size) continue;
            double sy = (iy + 0.5) * image.Height / height - 0.5;
            int y0 = Math.Clamp((int)Math.Floor(sy), 0, image.Height - 1);
            int y1 = Math.Min(y0 + 1, image.Height - 1);
            double wy = Math.Clamp(sy - y0, 0, 1);
            for (int ix = 0; ix < width; ix++)
            {
                int dx = left + ix;
                if ((uint)dx >= (uint)size) continue;
                double sx = (ix + 0.5) * image.Width / width - 0.5;
                int x0 = Math.Clamp((int)Math.Floor(sx), 0, image.Width - 1);
                int x1 = Math.Min(x0 + 1, image.Width - 1);
                double wx = Math.Clamp(sx - x0, 0, 1);

                int i00 = 4 * (y0 * image.Width + x0);
                int i10 = 4 * (y0 * image.Width + x1);
                int i01 = 4 * (y1 * image.Width + x0);
                int i11 = 4 * (y1 * image.Width + x1);
                double w00 = (1 - wx) * (1 - wy), w10 = wx * (1 - wy), w01 = (1 - wx) * wy, w11 = wx * wy;

                double rawB = src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11;
                double rawG = src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11;
                double rawR = src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11;
                double rawA = src[i00 + 3] * w00 + src[i10 + 3] * w10 + src[i01 + 3] * w01 + src[i11 + 3] * w11;
                uint a = (uint)Math.Clamp((int)Math.Round(rawA * opacity), 0, 255);
                if (a == 0) continue;
                uint bSrc = (uint)Math.Clamp((int)Math.Round(rawB * opacity), 0, (int)a);
                uint gSrc = (uint)Math.Clamp((int)Math.Round(rawG * opacity), 0, (int)a);
                uint rSrc = (uint)Math.Clamp((int)Math.Round(rawR * opacity), 0, (int)a);
                uint inv = 255 - a;
                uint* dest = (uint*)bitmap.Bits + dy * size + dx;
                uint back = *dest;
                uint b = bSrc + ((back & 255) * inv + 127) / 255;
                uint g = gSrc + (((back >> 8) & 255) * inv + 127) / 255;
                uint r = rSrc + (((back >> 16) & 255) * inv + 127) / 255;
                *dest = ((a + ((back >> 24) * inv + 127) / 255) << 24) | (r << 16) | (g << 8) | b;
            }
        }
        return true;
    }

    private static string Glyph(string key) => key switch
    {
        "search" => "\uE721",
        "staging" or "clip" => "\uE77F",
        "convert" => "\uE8AB",
        "rename" => "\uE8AC",
        "dup" => "\uE8C8",
        "space" => "\uEDA2",
        "unlock" => "\uE785",
        "broom" => "\uE75C",
        "next" => "\uE72A",
        "folder" => "\uE8B7",
        "file" => "\uE7C3",
        "app" => "\uECAA",
        "shot" => "\uEE6D",
        "desk" => "\uE7F4",
        "term" => "\uE756",
        "mute" => "\uE74F",
        "lock" => "\uE72E",
        "bolt" => "\uE945",
        "star" => "\uE734",
        "play" => "\uE768",
        "pin" => "\uE718",
        "globe" => "\uE774",
        _ => "\uE765"
    };

    public void Dispose()
    {
        if (window != 0)
        {
            DestroyWindow(window);
            window = 0;
        }

        foreach (var font in fonts.Values)
            DeleteObject(font);
        fonts.Clear();
        icons.Clear();
        mask.Dispose();
        bitmap.Dispose();
    }
}
