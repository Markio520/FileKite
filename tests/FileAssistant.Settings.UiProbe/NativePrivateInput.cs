using System.Runtime.InteropServices;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint processId);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd,uint message,nint wp,nint lp);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint key,uint mapType);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref MousePoint point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref MousePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePoint { public int X, Y; }

    private static async Task<bool> TargetedClickAsync(Microsoft.UI.Xaml.FrameworkElement element, Windows.Foundation.Point point,
        bool doubleClick, Func<bool> observed)
    {
        var target = GetFocus();
        if (!desktop.StartsWith("FileAssistant-Test-", StringComparison.Ordinal) || target == 0 ||
            GetWindowThreadProcessId(target, out var pid) != GetCurrentThreadId() || pid != Environment.ProcessId) return false;
        var location = element.TransformToVisual(null).TransformPoint(point);
        double scale = element.XamlRoot.RasterizationScale;
        var pixel = new MousePoint { X = (int)Math.Round(location.X * scale), Y = (int)Math.Round(location.Y * scale) };
        if (!ClientToScreen(WindowHandle, ref pixel) || !ScreenToClient(target, ref pixel)) return false;
        var packed = (nint)((pixel.X & 0xffff) | (pixel.Y << 16));
        PostMessageW(target, 0x0200, 0, packed);
        PostMessageW(target, 0x0201, 1, packed);
        PostMessageW(target, 0x0202, 0, packed);
        if (doubleClick)
        {
            await Task.Delay(65);
            PostMessageW(target, 0x0203, 1, packed);
            PostMessageW(target, 0x0202, 0, packed);
        }
        for (int i = 0; i < 25 && !observed(); i++) await Task.Delay(20);
        return observed();
    }

    private static async Task<bool> TargetedKeyAsync(int key,int modifier,Func<bool> observed)
    {
        var target = GetFocus();
        if (!desktop.StartsWith("FileAssistant-Test-",StringComparison.Ordinal) || target==0 ||
            GetWindowThreadProcessId(target,out var pid)!=GetCurrentThreadId() || pid!=Environment.ProcessId) return false;
        var previous=new byte[256];
        if(!GetKeyboardState(previous)) return false;
        var pressed=(byte[])previous.Clone();
        if(modifier!=0) pressed[modifier]=0x80;
        bool system = modifier==0x12;
        var scan=(nint)(1u|(MapVirtualKeyW((uint)key,0)<<16)|(system?0x20000000u:0));
        try
        {
            if(!SetKeyboardState(pressed)) return false;
            PostMessageW(target,system?0x0104u:0x0100u,key,scan);
            for(int i=0;i<45 && !observed();i++) await Task.Delay(20);
            return observed();
        }
        finally { PostMessageW(target,system?0x0105u:0x0101u,key,scan|unchecked((nint)0xC0000000)); SetKeyboardState(previous); }
    }
}
