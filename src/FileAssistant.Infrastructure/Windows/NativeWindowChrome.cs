using System.Runtime.InteropServices;

namespace FileAssistant.Infrastructure.Windows;

/// <summary>
/// Shared Win32, DWM, GDI, and per-monitor DPI window chrome helpers for floating and borderless windows.
/// </summary>
public static class NativeWindowChrome
{
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;

    private const int WsCaption = 0x00C00000;
    private const int WsThickFrame = 0x00040000;

    private const int WsExDlgModalFrame = 0x00000001;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExWindowEdge = 0x00000100;
    private const int WsExClientEdge = 0x00000200;
    private const int WsExStaticEdge = 0x00020000;
    private const int WsExAppWindow = 0x00040000;
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HighContrastOn = 0x00000001;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpShowWindow = 0x0040;
    private const uint RefreshFrameFlags = SwpFrameChanged | SwpNoActivate | SwpNoZOrder | SwpNoMove | SwpNoSize;

    private const nint HwndTopMost = -1;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;

    public const int DwmCornerDoNotRound = 1;
    public const int DwmCornerRound = 2;
    public const int DwmColorNone = unchecked((int)0xFFFFFFFE);

    public static bool IsHighContrastEnabled()
    {
        uint size = (uint)Marshal.SizeOf<HighContrast>();
        var settings = new HighContrast { Size = size };
        return SystemParametersInfoW(SpiGetHighContrast, size, ref settings, 0) && (settings.Flags & HighContrastOn) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast
    {
        public uint Size, Flags;
        public nint Scheme;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, ref HighContrast data, uint flags);

    /// <summary>
    /// Strips Win32 caption/sizing frame, hides the HWND from Alt+Tab/taskbar via WS_EX_TOOLWINDOW,
    /// refreshes the non-client frame, and applies DWM corner/border preferences.
    /// </summary>
    public static void ApplyBorderlessToolWindow(
        nint hwnd,
        int cornerPreference = DwmCornerDoNotRound,
        int? borderColor = DwmColorNone)
    {
        if (hwnd == 0) return;
        int style = GetWindowLongW(hwnd, GwlStyle) & ~(WsCaption | WsThickFrame);
        int exStyle = (GetWindowLongW(hwnd, GwlExStyle)
            & ~(WsExAppWindow | WsExDlgModalFrame | WsExWindowEdge | WsExClientEdge | WsExStaticEdge))
            | WsExToolWindow;
        _ = SetWindowLongW(hwnd, GwlStyle, style);
        _ = SetWindowLongW(hwnd, GwlExStyle, exStyle);
        _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, RefreshFrameFlags);

        if (cornerPreference >= 0)
        {
            int corner = cornerPreference;
            _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        }

        if (borderColor is { } border)
        {
            int color = border;
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref color, sizeof(int));
        }
    }

    public static void EnsureToolWindowExStyle(nint hwnd)
    {
        if (hwnd == 0) return;
        nint ex = GetWindowLongPtrW(hwnd, GwlExStyle);
        _ = SetWindowLongPtrW(hwnd, GwlExStyle, ex | WsExToolWindow);
    }

    public static void SetDwmDarkMode(nint hwnd, bool dark)
    {
        if (hwnd == 0) return;
        int flag = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref flag, sizeof(int));
    }

    public static void SetDwmBorderColor(nint hwnd, int colorRef)
    {
        if (hwnd == 0) return;
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref colorRef, sizeof(int));
    }

    public static bool SetRoundRectRegion(nint hwnd, int width, int height, int diameter)
    {
        if (hwnd == 0 || width <= 0 || height <= 0) return false;
        int d = Math.Max(1, diameter);
        nint region = CreateRoundRectRgn(0, 0, width + 1, height + 1, d, d);
        if (region == 0) return false;
        if (SetWindowRgn(hwnd, region, redraw: true) != 0)
            return true;
        _ = DeleteObject(region);
        return false;
    }

    public static uint GetWindowDpi(nint hwnd) => hwnd != 0 ? GetDpiForWindow(hwnd) : 96u;

    public static double GetScaleForWindow(nint hwnd)
    {
        uint dpi = GetWindowDpi(hwnd);
        return dpi > 0 ? Math.Max(1.0, dpi / 96.0) : 1.0;
    }

    public static double GetScaleForMonitor(nint hMonitor, nint fallbackHwnd = 0)
    {
        if (hMonitor != 0 && GetDpiForMonitor(hMonitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
            return Math.Max(1.0, dpiX / 96.0);
        return GetScaleForWindow(fallbackHwnd);
    }

    public static bool TryGetCursorPoint(out int x, out int y)
    {
        if (GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        x = 0;
        y = 0;
        return false;
    }

    public static bool IsPrimaryMouseButtonDown() => (GetAsyncKeyState(1) & 0x8000) != 0;

    public static bool SetForeground(nint hwnd) => hwnd != 0 && SetForegroundWindow(hwnd);

    public static nint GetForeground() => GetForegroundWindow();

    public static void BeginNativeDragMove(nint hwnd)
    {
        if (hwnd == 0) return;
        _ = ReleaseCapture();
        _ = SendMessageW(hwnd, 0x00A1, 2, 0); // WM_NCLBUTTONDOWN, HTCAPTION
    }

    public static void MoveTopMost(nint hwnd, int x, int y, int width, int height, bool activate)
    {
        if (hwnd == 0) return;
        uint flags = SwpShowWindow | (activate ? 0u : SwpNoActivate);
        _ = SetWindowPos(hwnd, HwndTopMost, x, y, width, height, flags);
    }

    public static void ResizeNoActivate(nint hwnd, int width, int height)
    {
        if (hwnd == 0) return;
        _ = SetWindowPos(hwnd, 0, 0, 0, width, height, SwpNoMove | SwpNoZOrder | SwpNoActivate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative { public int X, Y; }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetWindowLongPtrW(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowRgn(nint hWnd, nint hRgn, [MarshalAs(UnmanagedType.Bool)] bool redraw);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointNative lpPoint);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);
}
