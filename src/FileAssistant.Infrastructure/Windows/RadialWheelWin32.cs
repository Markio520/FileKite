using System.Runtime.InteropServices;

namespace FileAssistant.Infrastructure.Windows;

internal static class RadialWheelWin32
{
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct Point(int X, int Y);
    [StructLayout(LayoutKind.Sequential)] internal readonly record struct Size(int Width, int Height);
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Monitor { public int Bytes; public Rect Bounds, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] internal struct BitmapInfo
    {
        public int Size, Width, Height; public ushort Planes, Bits;
        public uint Compression, ImageSize; public int XPixels, YPixels; public uint Colors, Important;
    }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] internal struct Blend { public byte Op, Flags, Alpha, Format; }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate nint Hook(int code, nint msg, nint data);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate nint Subclass(nint hwnd, uint msg, nint wp, nint lp, nuint id, nuint data);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] internal delegate void WinEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32", SetLastError = true)] internal static extern nint SetWindowsHookExW(int type, Hook proc, nint module, uint thread);
    [DllImport("user32")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] internal static extern nint CallNextHookEx(nint hook, int code, nint wp, nint lp);
    [DllImport("user32", SetLastError = true)] internal static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32")] internal static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent proc, uint process, uint thread, uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(nint hook);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandleW(string? name);
    [DllImport("comctl32", SetLastError = true)] internal static extern bool SetWindowSubclass(nint hwnd, Subclass proc, nuint id, nuint data);
    [DllImport("comctl32")] internal static extern bool RemoveWindowSubclass(nint hwnd, Subclass proc, nuint id);
    [DllImport("comctl32")] internal static extern nint DefSubclassProc(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32")] internal static extern bool PostMessageW(nint hwnd, uint msg, nint wp, nint lp);
    [DllImport("user32")] internal static extern nuint SetTimer(nint hwnd, nuint id, uint elapseMs, nint proc);
    [DllImport("user32")] internal static extern bool KillTimer(nint hwnd, nuint id);
    [DllImport("user32")] internal static extern nint MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32")] internal static extern bool GetMonitorInfoW(nint monitor, ref Monitor info);
    [DllImport("shcore")] internal static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint CreateWindowExW(
        uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] internal static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32", SetLastError = true)] internal static extern bool UpdateLayeredWindow(nint hwnd, nint dcDst,
        in Point dst, in Size size, nint dcSrc, in Point src, uint key, in Blend blend, uint flags);
    [DllImport("gdi32", SetLastError = true)] internal static extern nint CreateDIBSection(nint dc, in BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] internal static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] internal static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] internal static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] internal static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] internal static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32")] internal static extern uint SetTextColor(nint dc, uint color);
    [DllImport("gdi32")] internal static extern bool GdiFlush();
    [DllImport("gdi32", CharSet = CharSet.Unicode)] internal static extern nint CreateFontW(int height, int width, int angle, int orient,
        int weight, uint italic, uint underline, uint strike, uint charset, uint output, uint clip, uint quality, uint pitch, string face);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int DrawTextW(nint dc, string text, int chars, ref Rect rect, uint flags);
}
