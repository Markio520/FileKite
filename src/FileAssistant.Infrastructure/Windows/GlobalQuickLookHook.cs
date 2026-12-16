using System.Runtime.InteropServices;
using System.Text;

namespace FileAssistant.Infrastructure.Windows;

/// <summary>
/// Lightweight system-wide Spacebar listener for Desktop and File Explorer quick preview.
/// Automatically skips text/search/rename inputs, modified key chords, and fullscreen DND states.
/// </summary>
public sealed class GlobalQuickLookHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint VkSpace = 0x20;
    private const uint LlkhfInjected = 0x10;

    private readonly Action<nint> onSpace;
    private readonly LowLevelKeyboardProc callback;
    private nint hook;
    private nint previewHwnd;
    private bool spaceHeld;
    private bool disposed;

    public GlobalQuickLookHook(Action<nint> onSpace)
    {
        this.onSpace = onSpace;
        callback = HookProc;
    }

    public bool IsActive => hook != 0;

    public void SetPreviewWindow(nint hwnd) => Volatile.Write(ref previewHwnd, hwnd);

    public void Configure(bool enabled)
    {
        if (disposed) return;
        if (enabled && hook == 0)
        {
            hook = SetWindowsHookExW(WhKeyboardLl, callback, GetModuleHandleW(null), 0);
        }
        else if (!enabled && hook != 0)
        {
            UnhookWindowsHookEx(hook);
            hook = 0;
            spaceHeld = false;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (hook != 0)
        {
            UnhookWindowsHookEx(hook);
            hook = 0;
        }
    }

    private nint HookProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            // Zero-allocation fast path: check vkCode at offset 0 before reading flags or checking focus.
            uint vkCode = (uint)Marshal.ReadInt32(lParam);
            if (vkCode == VkSpace)
            {
                uint flags = (uint)Marshal.ReadInt32(lParam, 8);
                if ((flags & LlkhfInjected) == 0)
                {
                    int msg = (int)wParam;
                    if (msg is WmKeyUp or WmSysKeyUp)
                    {
                        spaceHeld = false;
                    }
                    else if (msg is WmKeyDown or WmSysKeyDown)
                    {
                        if (spaceHeld)
                        {
                            var activePreview = Volatile.Read(ref previewHwnd);
                            if (activePreview != 0 && GetForegroundWindow() == activePreview) return 1;
                        }
                        else if (!AnyModifierDown())
                        {
                            var foreground = GetForegroundWindow();
                            var activePreview = Volatile.Read(ref previewHwnd);
                            if (activePreview != 0 && foreground == activePreview)
                            {
                                spaceHeld = true;
                                onSpace(foreground);
                                return 1;
                            }
                            if (CanTriggerForForeground(foreground))
                            {
                                spaceHeld = true;
                                onSpace(foreground);
                                return 1;
                            }
                        }
                    }
                }
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    public static bool CanTriggerForForeground(nint foreground)
    {
        if (foreground == 0) return false;
        var rootClass = GetWindowClass(foreground);
        if (!IsShellFileWindowClass(rootClass)) return false;

        var threadId = GetWindowThreadProcessId(foreground, out _);
        if (threadId == 0) return false;

        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(threadId, ref info)) return false;
        if ((info.Flags & 0x1C) != 0) return false; // Menu, system menu, popup menu.
        var focused = info.HwndFocus;
        if (focused == 0) return false;

        var focusClass = GetWindowClass(focused);
        return IsAllowedFileListFocusClass(rootClass, focusClass);
    }

    internal static uint ThreadAt(RadialWheelWin32.Point point) =>
        GetWindowThreadProcessId(WindowFromPoint(point), out _);

    // DoDragDrop holds mouse capture on an OLE window during the drag loop.
    // The actual payload is still checked by the target's StorageItems handler.
    internal static bool HasOleDragCapture(uint threadId)
    {
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(threadId, ref info) && info.HwndCapture != 0 &&
            GetWindowClass(info.HwndCapture) == "CLIPBRDWNDCLASS";
    }

    internal static bool IsShellFileWindowClass(string className) =>
        className is "Progman" or "WorkerW" or "CabinetWClass" or "ExploreWClass";

    internal static bool IsAllowedFileListFocusClass(string rootClass, string focusClass)
    {
        if (!IsShellFileWindowClass(rootClass) || string.IsNullOrEmpty(focusClass)) return false;
        // Explicitly reject rename boxes, search boxes, address bars, and modern WinUI XAML text boxes.
        if (focusClass.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
            focusClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) ||
            focusClass.StartsWith("ComboBox", StringComparison.OrdinalIgnoreCase) ||
            focusClass.Contains("InputSite", StringComparison.OrdinalIgnoreCase) ||
            focusClass.Contains("AutoSuggest", StringComparison.OrdinalIgnoreCase) ||
            focusClass.Contains("Breadcrumb", StringComparison.OrdinalIgnoreCase) ||
            focusClass.Contains("TravelBand", StringComparison.OrdinalIgnoreCase))
            return false;

        if (rootClass is "Progman" or "WorkerW")
            return focusClass is "SysListView32" or "SHELLDLL_DefView" or "FolderView";

        return focusClass is "DirectUIHWND" or "SysListView32" or "SHELLDLL_DefView" or "FolderView";
    }

    private static bool AnyModifierDown() =>
        (GetAsyncKeyState(0x10) & 0x8000) != 0 || // Shift
        (GetAsyncKeyState(0x11) & 0x8000) != 0 || // Ctrl
        (GetAsyncKeyState(0x12) & 0x8000) != 0 || // Alt
        (GetAsyncKeyState(0x5B) & 0x8000) != 0 || // LWin
        (GetAsyncKeyState(0x5C) & 0x8000) != 0;   // RWin

    private static string GetWindowClass(nint hwnd)
    {
        var sb = new StringBuilder(128);
        return GetClassNameW(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    private delegate nint LowLevelKeyboardProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint HwndActive, HwndFocus, HwndCapture, HwndMenuOwner, HwndMoveSize, HwndCaret;
        public Rect CaretRect;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(RadialWheelWin32.Point point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
