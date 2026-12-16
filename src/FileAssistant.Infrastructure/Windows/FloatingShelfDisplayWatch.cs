using System.Runtime.InteropServices;
using static FileAssistant.Infrastructure.Windows.RadialWheelWin32;

namespace FileAssistant.Infrastructure.Windows;

public sealed class FloatingShelfDisplayWatch : IDisposable
{
    private readonly nint owner;
    private readonly Subclass handler;

    public FloatingShelfDisplayWatch(nint owner, Action changed)
    {
        this.owner = owner;
        handler = (hwnd, msg, wp, lp, id, data) =>
        {
            // Display topology, working area, DPI. Defer layout until Windows has moved the HWND.
            if (msg is 0x007E or 0x001A or 0x02E0) changed();
            return DefSubclassProc(hwnd, msg, wp, lp);
        };
        if (!SetWindowSubclass(owner, handler, 86, 0))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose() => RemoveWindowSubclass(owner, handler, 86);

    public static string? Identify(ShelfScreen screen)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!ReadMonitor(MonitorFromPoint(new(screen.Left, screen.Top), 2), ref info)) return null;
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        return EnumDisplayDevicesW(info.Name, 0, ref device, 1) && !string.IsNullOrEmpty(device.Path)
            ? device.Path : info.Name;
    }

    public static ShelfScreen Resolve(string? preferred)
    {
        var result = FloatingShelfHook.GetScreen(0, 0);
        if (preferred is null) return result;
        EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!ReadMonitor(monitor, ref info)) return true;
            var screen = FloatingShelfHook.GetScreen(info.Bounds.Left, info.Bounds.Top);
            if (!string.Equals(preferred, Identify(screen), StringComparison.OrdinalIgnoreCase)) return true;
            result = screen;
            return false;
        }, 0);
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    private delegate bool Visit(nint monitor, nint hdc, nint bounds, nint data);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] private static extern bool ReadMonitor(nint monitor, ref MonitorInfo info);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern bool EnumDisplayDevicesW(string name, uint index, ref DisplayDevice device, uint flags);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint hdc, nint clip, Visit visit, nint data);
}
