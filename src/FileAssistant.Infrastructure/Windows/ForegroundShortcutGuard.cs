using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.Windows;

public enum FocusPauseReason { None, Manual, ExcludedProcess, Fullscreen }

// WinEvent callbacks run on the message-pumping thread that installed the hooks.
// Only the foreground process needs a geometry hook (e.g. F11 without a focus change).
internal sealed class ForegroundShortcutGuard : IDisposable
{
    private readonly WinEventCallback callback;
    private readonly Action<FocusPauseReason> changed;
    private readonly Action wake;
    private nint foregroundHook, locationHook, lastForeground;
    private uint watchedPid;
    private Timer? expiration;
    private ShortcutFocusSettings settings = new();
    private bool disposed;

    internal ForegroundShortcutGuard(Action<FocusPauseReason> changed, Action wake, ShortcutFocusSettings initial)
    {
        this.changed = changed;
        this.wake = wake;
        callback = OnEvent;
        Configure(initial);
    }

    internal void Configure(ShortcutFocusSettings next)
    {
        settings = next;
        expiration?.Dispose();
        expiration = null;
        var now = DateTimeOffset.UtcNow;
        if (next.Duration == PauseDuration.OneHour && next.IsManuallyPaused(now) && next.ResumeAt is { } deadline)
        {
            var wait = deadline - now;
            expiration = new Timer(_ => wake(), null,
                TimeSpan.FromMilliseconds(Math.Clamp(Math.Ceiling(wait.TotalMilliseconds), 1, TimeSpan.FromDays(1).TotalMilliseconds)), Timeout.InfiniteTimeSpan);
        }
        if (next.PauseInFullscreen || next.ExcludedProcesses.Length != 0)
        {
            if (foregroundHook == 0) foregroundHook = SetWinEventHook(3, 3, 0, callback, 0, 0, 0);
        }
        else
        {
            Unhook(ref foregroundHook);
            WatchLocation(0);
        }
        Refresh();
    }

    internal void TimeChanged() => Configure(settings);

    private void OnEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (disposed) return;
        if (evt == 3)
        {
            lastForeground = hwnd;
            Refresh();
        }
        else if (hook == locationHook && obj == 0 && child == 0 && hwnd == CurrentForeground()) Refresh();
    }

    private nint CurrentForeground()
    {
        var window = GetForegroundWindow();
        return window != 0 ? window : lastForeground;
    }

    internal void Refresh()
    {
        if (disposed) return;
        var reason = FocusPauseReason.None;
        if (settings.IsManuallyPaused(DateTimeOffset.UtcNow)) reason = FocusPauseReason.Manual;
        else if (foregroundHook != 0)
        {
            var hwnd = CurrentForeground();
            uint pid = 0;
            if (hwnd != 0) GetWindowThreadProcessId(hwnd, out pid);
            if (pid == Environment.ProcessId || hwnd == 0 || IsDesktop(hwnd))
                WatchLocation(0);
            else
            {
                WatchLocation(settings.PauseInFullscreen ? pid : 0);
                if (settings.ExcludedProcesses.Length != 0 && ProcessName(pid) is { } name &&
                    settings.ExcludedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase))
                    reason = FocusPauseReason.ExcludedProcess;
                else if (settings.PauseInFullscreen && IsFullscreen(hwnd))
                    reason = FocusPauseReason.Fullscreen;
            }
        }
        changed(reason);
    }

    private static string? ProcessName(uint id)
    {
        try { using var process = Process.GetProcessById((int)id); return process.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static bool IsDesktop(nint hwnd)
    {
        var className = new StringBuilder(64);
        GetClassName(hwnd, className, className.Capacity);
        return className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    private static bool IsFullscreen(nint hwnd)
    {
        if (SHQueryUserNotificationState(out int state) == 0 && state is 3 or 4) return true; // D3D fullscreen / presentation
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return false;
        if (DwmGetWindowAttribute(hwnd, 9, out var bounds, Marshal.SizeOf<Rect>()) != 0 && !GetWindowRect(hwnd, out bounds)) return false;
        // A maximized captioned app can cover the whole work area when the taskbar auto-hides.
        if (IsZoomed(hwnd) && (GetWindowLong(hwnd, -16) & 0x00c00000) == 0x00c00000) return false;
        var monitor = info.Monitor;
        return bounds.Left <= monitor.Left && bounds.Top <= monitor.Top && bounds.Right >= monitor.Right && bounds.Bottom >= monitor.Bottom;
    }

    private void WatchLocation(uint pid)
    {
        if (watchedPid == pid) return;
        Unhook(ref locationHook);
        watchedPid = pid;
        if (pid != 0) locationHook = SetWinEventHook(0x800B, 0x800B, 0, callback, pid, 0, 0);
    }

    private static void Unhook(ref nint handle)
    {
        if (handle != 0) UnhookWinEvent(handle);
        handle = 0;
    }

    public void Dispose()
    {
        disposed = true;
        Unhook(ref foregroundHook);
        Unhook(ref locationHook);
        expiration?.Dispose();
    }

    private delegate void WinEventCallback(nint hook, uint evt, nint window, int objectId, int childId, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint handle);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder text, int size);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attr, out Rect rect, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
}
