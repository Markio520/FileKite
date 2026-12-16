using System.Runtime.InteropServices;

namespace FileAssistant.McpServer;

internal sealed partial class WindowShell
{
    private static class Native
    {
        internal const uint Dispatch = 0x8031, Close = 0x10;
        internal delegate nint Procedure(nint hwnd, uint message, nuint wParam, nint lParam);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        internal struct WindowClass
        {
            public uint Size, Style;
            public Procedure Procedure;
            public int ClassExtra, WindowExtra;
            public nint Instance, Icon, Cursor, Background;
            public string? Menu, Class;
            public nint SmallIcon;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct MinMax { public Point Reserved, MaxSize, MaxPosition, MinTrack, MaxTrack; }
        [StructLayout(LayoutKind.Sequential)] internal struct Message { public nint Hwnd; public uint Id; public nuint W; public nint L; public uint Time; public Point Point; public uint Private; }
        [StructLayout(LayoutKind.Sequential)] internal struct Paint
        {
            public nint Dc; public int Erase; public Rect Area; public int Restore, Update;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] Reserved;
        }
        [DllImport("kernel32", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandleW(string? name);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern ushort RegisterClassExW(ref WindowClass cls);
        [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern bool UnregisterClassW(string cls, nint instance);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint CreateWindowExW(uint exStyle, string cls, string text, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
        [DllImport("user32")] internal static extern nint DefWindowProcW(nint hwnd, uint msg, nuint w, nint l);
        [DllImport("user32")] internal static extern bool DestroyWindow(nint hwnd);
        [DllImport("user32")] internal static extern bool PostMessageW(nint hwnd, uint msg, nuint w, nint l);
        [DllImport("user32")] internal static extern nint SendMessageW(nint hwnd, uint msg, nuint w, nint l);
        [DllImport("user32")] internal static extern bool ReleaseCapture();
        [DllImport("user32")] internal static extern void PostQuitMessage(int code);
        [DllImport("user32")] internal static extern int GetMessageW(out Message msg, nint hwnd, uint first, uint last);
        [DllImport("user32")] internal static extern bool TranslateMessage(ref Message msg);
        [DllImport("user32")] internal static extern nint DispatchMessageW(ref Message msg);
        [DllImport("user32")] internal static extern bool ShowWindow(nint hwnd, int cmd);
        [DllImport("user32")] internal static extern bool SetForegroundWindow(nint hwnd);
        [DllImport("user32")] internal static extern bool BringWindowToTop(nint hwnd);
        [DllImport("user32")] internal static extern nint GetForegroundWindow();
        [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
        [DllImport("kernel32")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32")] internal static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32")] internal static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32")] internal static extern bool IsIconic(nint hwnd);
        [DllImport("user32")] internal static extern bool IsZoomed(nint hwnd);
        [DllImport("user32")] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
        [DllImport("user32")] internal static extern bool GetClientRect(nint hwnd, out Rect rect);
        [DllImport("user32")] internal static extern bool GetWindowRect(nint hwnd, out Rect rect);
        [DllImport("user32")] internal static extern nint LoadCursorW(nint instance, nint id);
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern nint LoadImageW(nint instance, string name, uint type, int cx, int cy, uint flags);
        [DllImport("user32")] internal static extern bool DestroyIcon(nint icon);
        [DllImport("user32")] internal static extern uint GetDpiForSystem();
        [DllImport("user32")] internal static extern uint GetDpiForWindow(nint hwnd);
        [DllImport("user32")] internal static extern nint SetThreadDpiAwarenessContext(nint context);
        [DllImport("user32")] internal static extern bool SystemParametersInfoW(uint action, uint flags, ref Rect rect, uint update);
        [DllImport("dwmapi")] internal static extern int DwmSetWindowAttribute(nint hwnd, uint attr, ref int value, int size);
        [DllImport("dwmapi")] internal static extern int DwmSetWindowAttribute(nint hwnd, uint attr, ref uint value, int size);
        [DllImport("user32")] internal static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
        [DllImport("user32")] internal static extern nint BeginPaint(nint hwnd, out Paint paint);
        [DllImport("user32")] internal static extern bool EndPaint(nint hwnd, ref Paint paint);
        [DllImport("user32")] internal static extern int FillRect(nint dc, ref Rect rect, nint brush);
        [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int DrawTextW(nint dc, string text, int length, ref Rect rect, uint flags);
        [DllImport("gdi32")] internal static extern int SetBkMode(nint dc, int mode);
        [DllImport("gdi32")] internal static extern uint SetTextColor(nint dc, uint color);
        [DllImport("gdi32")] internal static extern nint GetStockObject(int index);
        [DllImport("gdi32")] internal static extern nint SelectObject(nint dc, nint item);
        [DllImport("gdi32")] internal static extern bool DeleteObject(nint obj);
        [DllImport("gdi32")] internal static extern nint CreateSolidBrush(uint color);
        [DllImport("user32", SetLastError = true)] internal static extern bool OpenClipboard(nint hwnd);
        [DllImport("user32")] internal static extern bool CloseClipboard();
        [DllImport("user32", SetLastError = true)] internal static extern bool EmptyClipboard();
        [DllImport("user32", SetLastError = true)] internal static extern nint SetClipboardData(uint format, nint memory);
        [DllImport("kernel32", SetLastError = true)] internal static extern nint GlobalAlloc(uint flags, nuint bytes);
        [DllImport("kernel32", SetLastError = true)] internal static extern nint GlobalLock(nint memory);
        [DllImport("kernel32")] internal static extern bool GlobalUnlock(nint memory);
        [DllImport("kernel32")] internal static extern nint GlobalFree(nint memory);
    }
}
