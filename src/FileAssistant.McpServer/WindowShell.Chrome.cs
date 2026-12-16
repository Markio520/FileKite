using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using FileAssistant.Core.Settings;
using Microsoft.Win32;

namespace FileAssistant.McpServer;

internal sealed partial class WindowShell
{
    private readonly record struct PaletteSpec(string Id, bool IsDark, Color ShellBg, uint ShellBgr, uint BorderBgr)
    {
        public static PaletteSpec FromCore(PaletteChromeSpec c) => new(
            c.Id,
            c.IsDark,
            Color.FromArgb(255, (int)((c.ShellArgb >> 16) & 0xFF), (int)((c.ShellArgb >> 8) & 0xFF), (int)(c.ShellArgb & 0xFF)),
            c.ShellBgr,
            c.BorderBgr);
    }

    private readonly string className = "FileKiteWorkbench-" + Guid.NewGuid().ToString("N");
    private Native.Procedure? procedure;
    private FileSystemWatcher? settingsWatcher;
    private bool dark, pinned, closing, initialized, manualThemeOverride;
    private string palette = WorkspacePalettes.DefaultLight;
    private string preferredLightPalette = WorkspacePalettes.DefaultLight;
    private string preferredDarkPalette = WorkspacePalettes.DefaultDark;
    private string appIcon = AppIconCatalog.Default;
    private string linkedClient = "";
    private nint smallIcon, bigIcon;
    private int width, height;
    private static readonly string Locale = CultureInfo.CurrentUICulture.Name;
    private static string L(string cn, string tw, string en) => Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
        ? Locale.Contains("TW") || Locale.Contains("HK") || Locale.Contains("Hant") ? tw : cn : en;
    private static string Title => L("纸鸢 · FileKite AI 工作台", "紙鳶 · FileKite AI 工作台", "FileKite AI Workbench");
    private int Px(int dip) => (int)Math.Round(dip * ((hwnd == 0 ? Native.GetDpiForSystem() : Native.GetDpiForWindow(hwnd)) / 96.0));
    private PaletteSpec ActivePalette => PaletteSpec.FromCore(WorkspacePalettes.Resolve(palette, dark));

    private void CreateWindow()
    {
        LoadHostAppearance();
        procedure = WndProc;
        var cls = new Native.WindowClass
        {
            Size = (uint)Marshal.SizeOf<Native.WindowClass>(),
            Procedure = procedure,
            Instance = Native.GetModuleHandleW(null),
            Class = className,
            Cursor = Native.LoadCursorW(0, 32512)
        };
        if (Native.RegisterClassExW(ref cls) == 0) throw new Win32Exception();
        var rect = new Native.Rect();
        Native.SystemParametersInfoW(48, 0, ref rect, 0);
        int workW = Math.Max(360, rect.Right - rect.Left);
        int workH = Math.Max(340, rect.Bottom - rect.Top);
        int w = Math.Min(workW, Px(840)), h = Math.Min(workH, Px(640));
        int x = rect.Left + (workW - w) / 2, y = rect.Top + (workH - h) / 2;
        if (TryLoadBounds(out var saved))
        {
            w = Math.Clamp(saved.Width, Math.Min(workW, Px(360)), workW);
            h = Math.Clamp(saved.Height, Math.Min(workH, Px(340)), workH);
            x = Math.Clamp(saved.X, rect.Left, Math.Max(rect.Left, rect.Right - w));
            y = Math.Clamp(saved.Y, rect.Top, Math.Max(rect.Top, rect.Bottom - h));
        }
        hwnd = Native.CreateWindowExW(0x40000, className, Title,
            0x80000000 | 0x40000 | 0x20000 | 0x10000 | 0x80000 | 0x02000000,
            x, y, w, h, 0, 0, cls.Instance, 0);
        if (hwnd == 0) throw new Win32Exception();
        ApplyWindowIcons();
        ApplyWindowVisuals();
        StartSettingsWatcher();
        Resize();
        BringToFront();
    }

    private void BringToFront()
    {
        if (hwnd == 0) return;
        Native.AllowSetForegroundWindow(-1);
        Native.ShowWindow(hwnd, Native.IsIconic(hwnd) ? 9 : 5);
        // Topmost pulse defeats Windows foreground lock when launched from background Node/Electron MCP hosts (e.g. DSH).
        Native.SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x0043);
        if (!pinned)
            Native.SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x0043);

        nint foreground = Native.GetForegroundWindow();
        uint currentThread = Native.GetCurrentThreadId();
        uint foreThread = foreground != 0 ? Native.GetWindowThreadProcessId(foreground, out _) : 0;
        bool attached = foreThread != 0 && foreThread != currentThread && Native.AttachThreadInput(currentThread, foreThread, true);
        try
        {
            Native.BringWindowToTop(hwnd);
            Native.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) Native.AttachThreadInput(currentThread, foreThread, false);
        }
    }

    private void Resize()
    {
        if (hwnd == 0) return;
        Native.GetClientRect(hwnd, out var rect);
        width = rect.Right;
        height = rect.Bottom;
        if (controller != null) controller.Bounds = new Rectangle(0, 0, width, height);
        Native.InvalidateRect(hwnd, 0, true);
    }

    private void SetTheme(bool isDark, string? requestedPalette = null)
    {
        dark = isDark;
        if (!string.IsNullOrWhiteSpace(requestedPalette) && WorkspacePalettes.All.TryGetValue(requestedPalette, out var chosen) && chosen.IsDark == isDark)
        {
            palette = chosen.Id;
        }
        else
        {
            palette = isDark ? preferredDarkPalette : preferredLightPalette;
        }
        if (dark) preferredDarkPalette = palette;
        else preferredLightPalette = palette;
        ApplyWindowVisuals();
    }

    private void ApplyWindowVisuals()
    {
        if (hwnd == 0) return;
        var spec = ActivePalette;
        int corners = 2; // DWMWCP_ROUND
        _ = Native.DwmSetWindowAttribute(hwnd, 33, ref corners, 4);
        int darkMode = spec.IsDark ? 1 : 0;
        _ = Native.DwmSetWindowAttribute(hwnd, 20, ref darkMode, 4);
        uint border = spec.BorderBgr;
        _ = Native.DwmSetWindowAttribute(hwnd, 34, ref border, 4);
        if (controller != null)
        {
            try { controller.DefaultBackgroundColor = spec.ShellBg; } catch { }
        }
        Native.InvalidateRect(hwnd, 0, true);
    }

    private void TogglePin()
    {
        if (hwnd == 0) return;
        pinned = !pinned;
        Native.SetWindowPos(hwnd, pinned ? -1 : -2, 0, 0, 0, 0, 3);
        PublishShell();
    }

    private WorkbenchAppearance? hostAppearance;

    private void LoadHostAppearance(WorkbenchAppearance? updated = null)
    {
        var appearance = hostAppearance = updated ?? WorkbenchProfile.Resolve(profile).ReadAppearance();
        appIcon = AppIconCatalog.Normalize(appearance.AppIcon);
        bool isDark = appearance.Mode switch
        {
            "light" => false,
            "dark" => true,
            _ => !SystemUsesLightTheme()
        };
        if (!string.IsNullOrWhiteSpace(appearance.Palette) && WorkspacePalettes.All.TryGetValue(appearance.Palette, out var spec))
        {
            if (spec.IsDark) preferredDarkPalette = spec.Id;
            else preferredLightPalette = spec.Id;
            palette = spec.IsDark == isDark ? spec.Id : (isDark ? preferredDarkPalette : preferredLightPalette);
        }
        else
        {
            palette = isDark ? preferredDarkPalette : preferredLightPalette;
        }
        dark = isDark;
    }

    private static bool SystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value != 0;
        }
        catch { }
        return true;
    }

    private void StartSettingsWatcher()
    {
        try
        {
            if (!Directory.Exists(profile)) return;
            settingsWatcher = new FileSystemWatcher(profile, "settings*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size
            };
            FileSystemEventHandler handler = (_, _) => Post(OnSettingsFileChanged);
            RenamedEventHandler renamed = (_, _) => Post(OnSettingsFileChanged);
            settingsWatcher.Changed += handler;
            settingsWatcher.Created += handler;
            settingsWatcher.Renamed += renamed;
            settingsWatcher.EnableRaisingEvents = true;
        }
        catch { }
    }

    private void OnSettingsFileChanged()
    {
        if (closing) return;
        var next = WorkbenchProfile.Resolve(profile).ReadAppearance();
        if (next == hostAppearance) return;
        var prevIcon = appIcon;
        if (hostAppearance?.Mode == next.Mode && hostAppearance.Palette == next.Palette)
        {
            hostAppearance = next;
            appIcon = AppIconCatalog.Normalize(next.AppIcon);
        }
        else
        {
            manualThemeOverride = false;
            LoadHostAppearance(next);
        }
        if (!string.Equals(prevIcon, appIcon, StringComparison.OrdinalIgnoreCase)) ApplyWindowIcons();
        ApplyWindowVisuals();
        if (connected) PublishShell();
    }

    private string? FindAppIconPath(string extension)
    {
        var name = AppIconCatalog.Normalize(appIcon) + extension;
        var candidate = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcons", name);
        return File.Exists(candidate) ? candidate : null;
    }

    private bool HasAppIconPng() => FindAppIconPath(".png") is not null;

    private bool TryReadAppIconPng(out byte[] bytes)
    {
        var path = FindAppIconPath(".png");
        if (path is not null)
        {
            try
            {
                bytes = File.ReadAllBytes(path);
                return bytes.Length > 0;
            }
            catch { }
        }
        bytes = [];
        return false;
    }

    private void ApplyWindowIcons()
    {
        if (hwnd == 0) return;
        var ico = FindAppIconPath(".ico");
        if (ico is null) return;
        nint nextSmall = Native.LoadImageW(0, ico, 1, Px(16), Px(16), 0x0010);
        nint nextBig = Native.LoadImageW(0, ico, 1, Px(32), Px(32), 0x0010);
        if (nextSmall != 0)
        {
            Native.SendMessageW(hwnd, 0x0080, 0, nextSmall);
            if (smallIcon != 0) Native.DestroyIcon(smallIcon);
            smallIcon = nextSmall;
        }
        if (nextBig != 0)
        {
            Native.SendMessageW(hwnd, 0x0080, 1, nextBig);
            if (bigIcon != 0) Native.DestroyIcon(bigIcon);
            bigIcon = nextBig;
        }
    }

    private nint WndProc(nint handle, uint msg, nuint w, nint l)
    {
        switch (msg)
        {
            case Native.Dispatch:
                while (actions.TryDequeue(out var action))
                    try { action(); } catch (Exception e) { Fail(e); }
                return 0;
            case 5: // WM_SIZE
                if (!closing) SetMinimized(w == 1);
                if (w == 1) return 0;
                Resize();
                if (connected) PublishShell();
                return 0;
            case 3: // WM_MOVE
                controller?.NotifyParentWindowPositionChanged();
                return 0;
            case 7: // WM_SETFOCUS
                controller?.MoveFocus(Microsoft.Web.WebView2.Core.CoreWebView2MoveFocusReason.Programmatic);
                return 0;
            case 0x14: // WM_ERASEBKGND
                if (w != 0 && Native.GetClientRect(handle, out var eraseRect))
                    Fill((nint)w, eraseRect, ActivePalette.ShellBgr);
                return 1;
            case 0x24: // WM_GETMINMAXINFO
                var limits = Marshal.PtrToStructure<Native.MinMax>(l);
                limits.MinTrack = new Native.Point { X = Px(360), Y = Px(340) };
                Marshal.StructureToPtr(limits, l, false);
                return 0;
            case 0x02e0: // WM_DPICHANGED
                var target = Marshal.PtrToStructure<Native.Rect>(l);
                Native.SetWindowPos(handle, 0, target.Left, target.Top, target.Right - target.Left, target.Bottom - target.Top, 0x14);
                Resize();
                return 0;
            case 0x111: // WM_COMMAND (kept for external UIA / probe automation compatibility)
                switch ((int)(w & 0xffff))
                {
                    case 1: TogglePin(); return 0;
                    case 2: Native.ShowWindow(handle, 6); return 0;
                    case 3: Native.PostMessageW(handle, Native.Close, 0, 0); return 0;
                }
                break;
            case 0xf: // WM_PAINT
                var dc = Native.BeginPaint(handle, out var paint);
                try
                {
                    var rect = new Native.Rect { Right = width, Bottom = height };
                    Fill(dc, rect, ActivePalette.ShellBgr);
                    if (restoringRenderer)
                    {
                        Native.SetBkMode(dc, 1);
                        Native.SetTextColor(dc, dark ? 0x00E2E2E2u : 0x00404040u);
                        var oldFont = Native.SelectObject(dc, Native.GetStockObject(17));
                        try
                        {
                            Native.DrawTextW(dc, L("正在恢复视图…", "正在還原檢視…", "Restoring view…"),
                                -1, ref rect, 0x01 | 0x04 | 0x20);
                        }
                        finally { if (oldFont != 0) Native.SelectObject(dc, oldFont); }
                    }
                }
                finally { Native.EndPaint(handle, ref paint); }
                return 0;
            case Native.Close:
                SaveBounds(handle);
                closing = true;
                if (initialized) Native.DestroyWindow(handle);
                else { ready.TrySetCanceled(); pageReady.TrySetCanceled(); Native.ShowWindow(handle, 0); }
                return 0;
            case 2: // WM_DESTROY
                Native.PostQuitMessage(0);
                return 0;
        }
        return Native.DefWindowProcW(handle, msg, w, l);
    }

    private sealed record SavedWindowBounds(int X, int Y, int Width, int Height);
    private string BoundsFile => Path.Combine(profile, "workbench-window.json");

    private bool TryLoadBounds(out SavedWindowBounds bounds)
    {
        bounds = new(0, 0, 0, 0);
        try
        {
            if (!File.Exists(BoundsFile)) return false;
            var loaded = JsonSerializer.Deserialize<SavedWindowBounds>(File.ReadAllText(BoundsFile), McpSession.Json);
            if (loaded is null || loaded.Width < 300 || loaded.Height < 280) return false;
            bounds = loaded;
            return true;
        }
        catch { return false; }
    }

    private void SaveBounds(nint handle)
    {
        try
        {
            if (handle == 0 || Native.IsIconic(handle) || Native.IsZoomed(handle) || !Native.GetWindowRect(handle, out var rect)) return;
            int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
            if (w < 300 || h < 280) return;
            Directory.CreateDirectory(profile);
            var temp = BoundsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new SavedWindowBounds(rect.Left, rect.Top, w, h), McpSession.Json), new System.Text.UTF8Encoding(false));
            if (File.Exists(BoundsFile)) File.Replace(temp, BoundsFile, null);
            else File.Move(temp, BoundsFile);
        }
        catch { }
    }

    private static void Fill(nint dc, Native.Rect rect, uint color)
    {
        var brush = Native.CreateSolidBrush(color);
        Native.FillRect(dc, ref rect, brush);
        Native.DeleteObject(brush);
    }

    private void ReleaseWindow()
    {
        Volatile.Write(ref hwnd, 0);
        try { settingsWatcher?.Dispose(); } catch { }
        settingsWatcher = null;
        if (smallIcon != 0) { Native.DestroyIcon(smallIcon); smallIcon = 0; }
        if (bigIcon != 0) { Native.DestroyIcon(bigIcon); bigIcon = 0; }
        Native.UnregisterClassW(className, Native.GetModuleHandleW(null));
        GC.KeepAlive(procedure);
    }

    private void CopyText(string text)
    {
        if (!Native.OpenClipboard(hwnd)) throw new Win32Exception();
        nint memory = 0;
        try
        {
            memory = Native.GlobalAlloc(2, (nuint)((text.Length + 1) * sizeof(char)));
            if (memory == 0) throw new OutOfMemoryException();
            var buffer = Native.GlobalLock(memory);
            if (buffer == 0) throw new Win32Exception();
            try { Marshal.Copy((text + '\0').ToCharArray(), 0, buffer, text.Length + 1); }
            finally { Native.GlobalUnlock(memory); }
            if (!Native.EmptyClipboard() || Native.SetClipboardData(13, memory) == 0) throw new Win32Exception();
            memory = 0; // Clipboard owns this block now.
        }
        finally { if (memory != 0) Native.GlobalFree(memory); Native.CloseClipboard(); }
    }
}
