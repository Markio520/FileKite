using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;

namespace FileAssistant.Infrastructure.Windows;

public static class WheelSystemActions
{
    public static void OpenPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) && !Directory.Exists(path))
            throw new FileNotFoundException(null, path);
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public static void Execute(WheelAction action)
    {
        switch (action.Id)
        {
            case "file": OpenPath(action.Value); return;
            case "f-doc": OpenPath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)); return;
            case "f-desk": OpenPath(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)); return;
            case "f-dl":
                var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(in downloads, 0, 0, out var path));
                try { OpenPath(Marshal.PtrToStringUni(path)!); }
                finally { Marshal.FreeCoTaskMem(path); }
                return;
            case "sys-term":
                var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "wt.exe");
                OpenPath(File.Exists(wt) ? wt : Path.Combine(Environment.SystemDirectory, "cmd.exe"));
                return;
            case "sys-lock":
                if (!LockWorkStation()) throw new Win32Exception();
                return;
            case "sys-mute": SendChord(new(0, 0xAD)); return;
        }
        var chord = action.Id switch
        {
            "sys-shot" => "Win+Shift+S", "sys-clip" => "Win+V", "sys-desk" => "Win+D",
            "hk-copy" => "Ctrl+C", "hk-paste" => "Ctrl+V", "hk-undo" => "Ctrl+Z",
            _ when WheelCatalog.IsCustom(action) => action.Value, _ => null
        };
        if (ShortcutChord.TryParse(chord, out var parsed)) SendChord(parsed);
    }

    // Send one indivisible sequence. Temporarily release only physical modifiers that
    // would change this chord (notably Alt after Alt+Q), then restore their exact sides.
    private static void SendChord(ShortcutChord chord)
    {
        (ushort Left, ushort Right, uint Bit)[] modifiers = [(0xA2, 0xA3, 2), (0xA0, 0xA1, 4), (0xA4, 0xA5, 1), (0x5B, 0x5C, 8)];
        var released = new List<ushort>();
        var added = new List<ushort>();
        foreach (var (left, right, bit) in modifiers)
        {
            bool leftDown = GetAsyncKeyState(left) < 0, rightDown = GetAsyncKeyState(right) < 0;
            if ((chord.Modifiers & bit) != 0)
            {
                if (!leftDown && !rightDown) added.Add(left);
            }
            else
            {
                if (leftDown) released.Add(left);
                if (rightDown) released.Add(right);
            }
        }
        var input = new List<NativeInput>();
        void Key(ushort key, bool up)
        {
            bool extended = key is 0xA3 or 0xA5 or 0x5B or 0x5C or 0xAD or >= 0x21 and <= 0x28 or 0x2D or 0x2E;
            input.Add(new() { Type = 1, Data = new() { Keyboard = new() { Key = key, Flags = (up ? 2u : 0u) | (extended ? 1u : 0u) } } });
        }
        foreach (var key in released) Key(key, true);
        foreach (var key in added) Key(key, false);
        Key((ushort)chord.Key, false); Key((ushort)chord.Key, true);
        for (int i = added.Count - 1; i >= 0; i--) Key(added[i], true);
        foreach (var key in released) Key(key, false);
        if (SendInput((uint)input.Count, input.ToArray(), Marshal.SizeOf<NativeInput>()) != input.Count)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeInput { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData
    {
        [FieldOffset(0)] public KeyInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public nuint Info; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public nuint Info; }
    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, NativeInput[] inputs, int size);
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32", SetLastError = true)] private static extern bool LockWorkStation();
    [DllImport("shell32")] private static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
