using System.Runtime.InteropServices;
using System.Text;

namespace FileAssistant.Infrastructure.Windows;

public static class ExplorerWheelSelection
{
    public static string[] Read(nint foreground)
    {
        var name = new StringBuilder(64);
        if (GetClassName(foreground, name, name.Capacity) == 0) return [];
        bool desktop = name.ToString() is "Progman" or "WorkerW";
        if (!desktop && name.ToString() is not ("CabinetWClass" or "ExploreWClass")) return [];
        dynamic? shell = null, windows = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            windows = shell!.Windows();
            if (desktop)
            {
                object loc = 0, root = 0;
                dynamic? window = windows.FindWindowSW(ref loc, ref root, 8, out int _, 1);
                try { return window == null ? [] : Selected((object)window); }
                finally { Release((object?)window); }
            }
            int count = windows.Count;
            for (int i = 0; i < count; i++)
            {
                object? dispatch = windows.Item(i);
                if (dispatch is null) continue;
                dynamic window = dispatch;
                try
                {
                    if ((nint)(long)window.HWND != foreground) continue;
                    // Windows 11 exposes one automation object per Explorer tab, all with the same frame HWND.
                    if (dispatch is Services service)
                    {
                        var browser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
                        var iid = typeof(OleWindow).GUID;
                        if (service.QueryService(in browser, in iid, out var view) >= 0 && view != null)
                        {
                            try { if (view.GetWindow(out var tab) >= 0 && !IsWindowVisible(tab)) continue; }
                            finally { Release(view); }
                        }
                    }
                    return Selected(dispatch);
                }
                finally { Release(dispatch); }
            }
            return [];
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return []; }
        finally { Release((object?)windows); Release((object?)shell); }
    }

    private static string[] Selected(dynamic window)
    {
        dynamic? doc = null, items = null;
        try
        {
            doc = window.Document;
            items = doc.SelectedItems();
            var paths = new List<string>();
            int count = items.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic? item = items.Item(i);
                try { if (item?.Path is string path && Path.IsPathFullyQualified(path)) paths.Add(path); }
                finally { Release((object?)item); }
            }
            return paths.ToArray();
        }
        finally { Release((object?)items); Release((object?)doc); }
    }
    private static void Release(object? value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface Services { [PreserveSig] int QueryService(in Guid service, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out OleWindow view); }
    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface OleWindow { [PreserveSig] int GetWindow(out nint window); [PreserveSig] int ContextSensitiveHelp(bool enter); }
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int length);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
}
