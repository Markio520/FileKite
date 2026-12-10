using System.Runtime.InteropServices;

namespace FileAssistant.Infrastructure.Windows;

/// <summary>
/// Optional double-tap Ctrl listener for summoning Floating Search without altering any existing shortcuts.
/// Strictly rejects modified chords (Ctrl+C/V/etc.), held auto-repeat, and slow gaps to prevent accidental triggers.
/// </summary>
public sealed class DoubleCtrlHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint VkLControl = 0xA2;
    private const uint VkRControl = 0xA3;
    private const uint LlkhfInjected = 0x10;
    private const long MaxTapDurationMs = 260;
    private const long MaxGapBetweenTapsMs = 320;

    private readonly Action onDoubleCtrl;
    private readonly LowLevelKeyboardProc callback;
    private nint hook;
    private bool disposed;

    private bool ctrlDown;
    private bool tapContaminated;
    private long ctrlDownTicks;
    private long lastCleanTapUpTicks;

    public DoubleCtrlHook(Action onDoubleCtrl)
    {
        this.onDoubleCtrl = onDoubleCtrl;
        callback = HookProc;
    }

    public bool IsActive => hook != 0;

    public void Configure(bool enabled)
    {
        if (disposed) return;
        if (enabled && hook == 0)
        {
            ResetState();
            hook = SetWindowsHookExW(WhKeyboardLl, callback, GetModuleHandleW(null), 0);
        }
        else if (!enabled && hook != 0)
        {
            UnhookWindowsHookEx(hook);
            hook = 0;
            ResetState();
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

    private void ResetState()
    {
        ctrlDown = false;
        tapContaminated = false;
        ctrlDownTicks = 0;
        lastCleanTapUpTicks = 0;
    }

    private nint HookProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            uint flags = (uint)Marshal.ReadInt32(lParam, 8);
            if ((flags & LlkhfInjected) == 0)
            {
                uint vkCode = (uint)Marshal.ReadInt32(lParam);
                int msg = (int)wParam;
                bool isCtrl = vkCode is VkLControl or VkRControl;
                if (!isCtrl)
                {
                    // Any other key (Ctrl+C, Ctrl+V, Alt+Tab, typing, etc.) immediately invalidates the tap sequence.
                    if (msg is WmKeyDown or WmSysKeyDown)
                    {
                        tapContaminated = true;
                        lastCleanTapUpTicks = 0;
                    }
                }
                else
                {
                    long now = Environment.TickCount64;
                    if (msg is WmKeyDown or WmSysKeyDown)
                    {
                        if (!ctrlDown)
                        {
                            ctrlDown = true;
                            ctrlDownTicks = now;
                            tapContaminated = OtherModifierDown();
                        }
                        else
                        {
                            // Auto-repeat while holding Ctrl is not a tap.
                            tapContaminated = true;
                        }
                    }
                    else if (msg is WmKeyUp or WmSysKeyUp)
                    {
                        if (ctrlDown)
                        {
                            ctrlDown = false;
                            bool clean = !tapContaminated && !OtherModifierDown() && (now - ctrlDownTicks) <= MaxTapDurationMs;
                            tapContaminated = false;
                            if (clean)
                            {
                                if (lastCleanTapUpTicks > 0 && (now - lastCleanTapUpTicks) <= MaxGapBetweenTapsMs)
                                {
                                    lastCleanTapUpTicks = 0;
                                    onDoubleCtrl();
                                }
                                else
                                {
                                    lastCleanTapUpTicks = now;
                                }
                            }
                            else
                            {
                                lastCleanTapUpTicks = 0;
                            }
                        }
                    }
                }
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    private static bool OtherModifierDown() =>
        (GetAsyncKeyState(0x10) & 0x8000) != 0 || // Shift
        (GetAsyncKeyState(0x12) & 0x8000) != 0 || // Alt
        (GetAsyncKeyState(0x5B) & 0x8000) != 0 || // LWin
        (GetAsyncKeyState(0x5C) & 0x8000) != 0;   // RWin

    private delegate nint LowLevelKeyboardProc(int nCode, nint wParam, nint lParam);

    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32", SetLastError = true)] private static extern nint SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32", SetLastError = true)] private static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32")] private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int vKey);
}
