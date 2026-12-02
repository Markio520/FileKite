using System.Runtime.InteropServices;

namespace FileAssistant.Cleanup.Integration;

// A real top-level window lets Restart Manager and CloseMainWindow exercise WM_CLOSE.
internal static class LocksmithHolder
{
    public static int Run(string path, bool ignoreClose)
    {
        var profile = Environment.GetEnvironmentVariable("FILEASSISTANT_PROFILE_DIRECTORY");
        if (profile is null || !File.Exists(Path.Join(profile, ".settings-ui-probe"))) return 2;
        var fixture = ignoreClose ? Path.Join(profile, "tray-folder", "locksmith-sample.txt") : Path.Join(profile, "locksmith-sample.txt");
        if (!Path.GetFullPath(path).Equals(fixture, StringComparison.OrdinalIgnoreCase)) return 2;
        using var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hwnd = CreateWindowExW(0, "STATIC", "FileKite · 占锁测试程序", 0x10CF0000, 8, 8, 220, 85, 0, 0, 0, 0);
        if (hwnd == 0) return 3;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (IsWindow(hwnd) && timer.Elapsed < TimeSpan.FromMinutes(3))
            {
                while (PeekMessageW(out var msg, 0, 0, 0, 1))
                {
                    if (ignoreClose && msg.Id == 0x0010) continue;
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                Thread.Sleep(10);
            }
            return 0;
        }
        finally { if (IsWindow(hwnd)) DestroyWindow(hwnd); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Hwnd; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X,Y; public uint Private; }
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern nint CreateWindowExW(int ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint module, nint param);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Msg msg, nint hwnd, uint first, uint last, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg msg);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Msg msg);
}
