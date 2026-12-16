using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace FileAssistant.Infrastructure.Windows;

public static class ExplorerWheelSelection
{
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private const uint SvgIoSelection = 0x00000001;
    private const uint SvgIoAllView = 0x00000002;
    private const uint SvgIoFlagViewOrder = 0x80000000;
    private const uint SigdnFileSysPath = 0x80058000;

    public static string[] Read(nint foreground) => ReadWithViewOrder(foreground, includeViewOrder: false).Selected;

    public static (string[] Selected, string[] ViewOrder) ReadWithViewOrder(nint foreground, bool includeViewOrder = true, bool onlyWhenSelected = true, bool includeDesktop = true)
    {
        if (foreground == 0) return ([], []);
        var name = new StringBuilder(64);
        if (GetClassName(foreground, name, name.Capacity) == 0) return ([], []);
        var cls = name.ToString();
        bool desktop = cls is "Progman" or "WorkerW";
        if (desktop ? !includeDesktop : cls is not ("CabinetWClass" or "ExploreWClass")) return ([], []);
        return ReadExplorerWithViewOrderCore(foreground, desktop, includeViewOrder, onlyWhenSelected);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string[] Selected, string[] ViewOrder) ReadExplorerWithViewOrderCore(nint foreground, bool desktop, bool includeViewOrder, bool onlyWhenSelected)
    {
        dynamic? shell = null, windows = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
            windows = shell!.Windows();
            if (desktop)
            {
                object loc = 0, root = 0;
                dynamic? window = windows.FindWindowSW(ref loc, ref root, 8, out int _, 1);
                try
                {
                    if (window == null) return ([], []);
                    var selected = Selected((object)window);
                    var viewOrder = includeViewOrder && (!onlyWhenSelected || selected.Length > 0) ? ReadViewOrder((object)window) : [];
                    return (selected, viewOrder);
                }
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
                        var iid = typeof(OleWindow).GUID;
                        if (service.QueryService(in SidSTopLevelBrowser, in iid, out var view) >= 0 && view != null)
                        {
                            try { if (view.GetWindow(out var tab) >= 0 && !IsWindowVisible(tab)) continue; }
                            finally { Release(view); }
                        }
                    }
                    var selected = Selected(dispatch);
                    var viewOrder = includeViewOrder && (!onlyWhenSelected || selected.Length > 0) ? ReadViewOrder(dispatch) : [];
                    return (selected, viewOrder);
                }
                finally { Release(dispatch); }
            }
            return ([], []);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return ([], []); }
        finally { Release((object?)windows); Release((object?)shell); }
    }

    private static string[] ReadViewOrder(object dispatch)
    {
        if (dispatch is not RawServiceProvider service) return [];
        object? browserObj = null, shellViewObj = null, arrayObj = null;
        try
        {
            var browserIid = typeof(ShellBrowser).GUID;
            if (service.QueryService(in SidSTopLevelBrowser, in browserIid, out browserObj) < 0 || browserObj is not ShellBrowser browser)
                return [];
            if (browser.QueryActiveShellView(out shellViewObj) < 0 || shellViewObj is not FolderView folderView)
                return [];

            var arrayIid = typeof(ShellItemArray).GUID;
            if (folderView.Items(SvgIoAllView | SvgIoFlagViewOrder, in arrayIid, out arrayObj) < 0 || arrayObj is not ShellItemArray array)
                return [];
            if (array.GetCount(out var total) < 0 || total == 0) return [];

            int start = 0;
            int end = (int)Math.Min(total - 1, 299);
            if (total > 300)
            {
                int focus = -1;
                if (folderView.GetFocusedItem(out var focused) >= 0 && focused >= 0 && focused < total)
                    focus = focused;
                else if (folderView.GetSelectionMarkedItem(out var marked) >= 0 && marked >= 0 && marked < total)
                    focus = marked;

                if (focus >= 0)
                {
                    start = Math.Max(0, focus - 120);
                    end = Math.Min((int)total - 1, focus + 120);
                }
            }

            var paths = new List<string>(end - start + 1);
            for (int i = start; i <= end; i++)
            {
                ShellItem? item = null;
                try
                {
                    if (array.GetItemAt((uint)i, out item) >= 0 && item is not null &&
                        item.GetDisplayName(SigdnFileSysPath, out var path) >= 0 &&
                        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                    {
                        paths.Add(path);
                    }
                }
                finally { Release(item); }
            }
            return paths.ToArray();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return []; }
        finally
        {
            Release(arrayObj);
            Release(shellViewObj);
            Release(browserObj);
        }
    }

    private static bool TryReadSelectedFast(object dispatch, out string[] paths)
    {
        paths = [];
        if (dispatch is not RawServiceProvider service) return false;
        object? browserObj = null, shellViewObj = null, arrayObj = null;
        try
        {
            var browserIid = typeof(ShellBrowser).GUID;
            if (service.QueryService(in SidSTopLevelBrowser, in browserIid, out browserObj) < 0 || browserObj is not ShellBrowser browser)
                return false;
            if (browser.QueryActiveShellView(out shellViewObj) < 0 || shellViewObj is not FolderView folderView)
                return false;
            if (folderView.ItemCount(SvgIoSelection, out var selCount) >= 0 && selCount <= 0)
                return true;

            var arrayIid = typeof(ShellItemArray).GUID;
            if (folderView.Items(SvgIoSelection, in arrayIid, out arrayObj) < 0 || arrayObj is not ShellItemArray array)
                return false;
            if (array.GetCount(out var total) < 0 || total == 0)
                return true;

            var list = new List<string>((int)Math.Min(total, 4096));
            for (uint i = 0; i < total; i++)
            {
                ShellItem? item = null;
                try
                {
                    if (array.GetItemAt(i, out item) >= 0 && item is not null &&
                        item.GetDisplayName(SigdnFileSysPath, out var path) >= 0 &&
                        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                    {
                        list.Add(path);
                    }
                }
                finally { Release(item); }
            }
            paths = list.ToArray();
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { return false; }
        finally
        {
            Release(arrayObj);
            Release(shellViewObj);
            Release(browserObj);
        }
    }

    private static string[] Selected(dynamic window)
    {
        if (window is object obj && TryReadSelectedFast(obj, out var fastPaths))
            return fastPaths;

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

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface RawServiceProvider { [PreserveSig] int QueryService(in Guid service, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object? ppv); }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface OleWindow { [PreserveSig] int GetWindow(out nint window); [PreserveSig] int ContextSensitiveHelp(bool enter); }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ShellBrowser
    {
        [PreserveSig] int GetWindow(out nint window);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
        [PreserveSig] int InsertMenusSB(nint hmenuShared, nint lpMenuWidths);
        [PreserveSig] int SetMenuSB(nint hmenuShared, nint holemenuRes, nint hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(nint hmenuShared);
        [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string? pszStatusText);
        [PreserveSig] int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool fEnable);
        [PreserveSig] int TranslateAcceleratorSB(nint pmsg, ushort wID);
        [PreserveSig] int BrowseObject(nint pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out nint ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out nint lphwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, nint wParam, nint lParam, out nint pret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object? ppshv);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface FolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint viewMode);
        [PreserveSig] int GetFolder(in Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
        [PreserveSig] int Item(int iItemIndex, out nint ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ShellItemArray
    {
        [PreserveSig] int BindToHandler(nint pbc, in Guid bhid, in Guid riid, out nint ppvOut);
        [PreserveSig] int GetPropertyStore(int flags, in Guid riid, out nint ppv);
        [PreserveSig] int GetPropertyDescriptionList(nint keyType, in Guid riid, out nint ppv);
        [PreserveSig] int GetAttributes(int attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int GetCount(out uint pdwNumItems);
        [PreserveSig] int GetItemAt(uint dwIndex, [MarshalAs(UnmanagedType.Interface)] out ShellItem? ppsi);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ShellItem
    {
        [PreserveSig] int BindToHandler(nint pbc, in Guid bhid, in Guid riid, out nint ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out ShellItem? ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszName);
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder text, int length);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
}
