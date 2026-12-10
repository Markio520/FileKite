using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.Settings.UiProbe;
/// <summary>Exercises the installed hooks' callbacks on a private desktop without sending input to the user's desktop.</summary>
internal static class RadialWheelNativeProbe
{
    private const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;
    private const uint WheelMessage = 0x8000 + 184;
    private static readonly Type Controller = typeof(RadialWheelController);

    internal static object Run(nint owner, string directory)
    {
        using var proc = Process.GetCurrentProcess();
        var processHandle = proc.Handle;
        long PrivateBytes()
        {
            // Read this process directly. Process.Refresh queries the system process list on Windows.
            var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            if (!GetProcessMemoryInfo(processHandle, ref counters, counters.Size))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return (long)counters.PrivateUsage;
        }
        var log = new List<string>();
        var pages = new WheelPage[]
        {
            new(),
            new()
        };
        string[] bindings = ["fk-search", "fk-stage", "fk-convert", "fk-rename", "fk-dup", "fk-space", "fk-unlock", "wheel-next"];
        for (int i = 0; i < 8; i++)
        {
            pages[0].Slots[i] = WheelCatalog.BuiltIns.Single(a => a.Id == bindings[i]);
            pages[1].Slots[i] = WheelCatalog.BuiltIns.Single(a => a.Id == bindings[(i + 1) % 8]);
        }

        var settings = new RadialWheelSettings
        {
            Enabled = true,
            Trigger = WheelTrigger.X1,
            Pages = pages,
            Count = 8
        };
        string iconDirectory = Path.Join(directory, "probe-native-icons");
        using var wheel = new RadialWheelController(owner, a => log.Add(a.Id), a => WheelCatalog.Label(a, false), iconDirectory);
        Exception? callbackError = null;
        wheel.Failed += error => callbackError = error;
        void Verify(bool value, string reason)
        {
            if (callbackError != null)
                throw new InvalidOperationException("Native callback failed", callbackError);
            if (!value)
                throw new InvalidDataException(reason);
        }

        object Field(object instance, string name) => instance.GetType().GetField(name, Fields | BindingFlags.Public)!.GetValue(instance)!;
        object? Surface() => Controller.GetField("surface", Fields)!.GetValue(wheel);
        int Page() => (int)Field(wheel, "page");
        void Pump()
        {
            while (PeekMessageW(out var message, owner, WheelMessage, WheelMessage, 1))
                DispatchMessageW(ref message);
            Verify(true, "");
        }

        var mouse = Controller.GetMethod("MouseEvent", Fields)!;
        var key = Controller.GetMethod("KeyEvent", Fields)!;
        nint data = Marshal.AllocHGlobal(32);
        void Mouse(uint msg, int x, int y, int wheelOrButton = 0, bool pump = true)
        {
            Marshal.WriteInt32(data, x);
            Marshal.WriteInt32(data, 4, y);
            Marshal.WriteInt32(data, 8, wheelOrButton << 16);
            mouse.Invoke(wheel, [0, (nint)msg, data]);
            if (pump)
                Pump();
        }

        void Key(int vk, bool down)
        {
            Marshal.WriteInt32(data, vk);
            key.Invoke(wheel, [0, (nint)(down ? 0x100 : 0x101), data]);
            Pump();
        }

        void Snapshot(string name, object? target = null)
        {
            var surface = target ?? Surface()!;
            var buffer = Field(surface, "bitmap");
            int size = (int)Field(surface, "size");
            var bytes = new byte[size * size * 4];
            Marshal.Copy((nint)Field(buffer, "Bits"), bytes, 0, bytes.Length);
            int covered = 0;
            for (int i = 3; i < bytes.Length; i += 4)
            {
                int alpha = bytes[i];
                if (alpha == 0) continue;
                covered++;
                // The compositor takes premultiplied BGRA. BMP V4 stores straight alpha.
                if (alpha < 255)
                    for (int channel = i - 3; channel < i; channel++)
                        bytes[channel] = (byte)Math.Min(255, (bytes[channel] * 255 + alpha / 2) / alpha);
            }

            Verify(covered > size * size / 7 && bytes[3] == 0, "The wheel lost its shapes or transparent corners.");
            using var stream = new BinaryWriter(File.Create(Path.Join(directory, name + ".bmp")));
            stream.Write((ushort)0x4D42);
            stream.Write(122 + bytes.Length);
            stream.Write(0);
            stream.Write(122);
            stream.Write(108);
            stream.Write(size);
            stream.Write(-size);
            stream.Write((ushort)1);
            stream.Write((ushort)32);
            stream.Write(3);
            stream.Write(bytes.Length);
            for (int i = 0; i < 4; i++)
                stream.Write(0);
            stream.Write(0xFF0000u);
            stream.Write(0xFF00u);
            stream.Write(0xFFu);
            stream.Write(0xFF000000u);
            stream.Write(0x73524742u);
            stream.Write(new byte[48]);
            stream.Write(bytes);
        }

        void Center(out int x, out int y, out int radial)
        {
            nint handle = (nint)Field(Surface()!, "window");
            Verify(GetWindowRect(handle, out var rect), "Missing layered HWND.");
            x = (rect.Left + rect.Right) / 2;
            y = (rect.Bottom + rect.Top) / 2;
            radial = (rect.Right - rect.Left) * 110 / 360;
        }

        try
        {
            wheel.Configure(settings, false, false, InterfaceLanguage.SimplifiedChinese);
            Verify(wheel.LastRegistrationError == 0 && !wheel.IsOpen, "Mouse trigger failed to register or allocated an idle HWND.");
            int idleGdi = GetGuiResources(proc.Handle, 0);
            long coldBefore = PrivateBytes();
            Mouse(0x20B, 50, 50, 1);
            Verify(wheel.IsOpen, "The X1 callback did not create the wheel.");
            long coldShown = PrivateBytes();
            nint first = (nint)Field(Surface()!, "window");
            Verify((GetWindowLongPtrW(first, -20).ToInt64() & 0x08080080) == 0x08080080, "Popup activation/layer style is wrong.");
            Verify(GetWindowRect(first, out var bounds) && bounds.Left >= 0 && bounds.Top >= 0, "Wheel clipped at the primary monitor corner.");
            Center(out int cx, out int cy, out int r);
            Mouse(0x20C, 50, 50, 1);
            Verify(!wheel.IsOpen && log.Count == 0 && !IsWindow(first), "An unarmed near-edge release executed an action.");
            long maxWarmDelta = 0, backingBytes = 0;
            var warmSamples = new List<object>();
            foreach (WheelStyle style in Enum.GetValues<WheelStyle>())
            {
                foreach (int count in new[] { 4, 6, 8 })
                {
                    settings = settings with
                    {
                        Style = style,
                        Count = count
                    };
                    wheel.Configure(settings, false, false, InterfaceLanguage.SimplifiedChinese);
                    long before = PrivateBytes();
                    Mouse(0x20B, cx, cy, 1);
                    Center(out cx, out cy, out r);
                    long delta = PrivateBytes() - before;
                    maxWarmDelta = Math.Max(maxWarmDelta, delta);
                    warmSamples.Add(new { style = style.ToString(), count, privateDelta = delta });
                    var surf = Surface()!;
                    long side = (int)Field(surf, "size");
                    var mask = Field(surf, "mask");
                    backingBytes = 4 * (side * side + (int)Field(mask, "Width") * (int)Field(mask, "Height"));
                    if (count == 8)
                    {
                        Snapshot("native-" + style + "-light");
                        Mouse(0x200, cx, cy - r);
                        Thread.Sleep(130);
                        while (PeekMessageW(out var tm, owner, 0x0113, 0x0113, 1)) DispatchMessageW(ref tm);
                        Snapshot("native-hover-" + style + "-light");
                        wheel.Configure(settings, false, true, InterfaceLanguage.TraditionalChinese);
                        Snapshot("native-" + style + "-dark");
                        Mouse(0x200, cx, cy - r);
                        Thread.Sleep(130);
                        while (PeekMessageW(out var tm2, owner, 0x0113, 0x0113, 1)) DispatchMessageW(ref tm2);
                        Snapshot("native-hover-" + style + "-dark");
                    }

                    Mouse(0x200, cx, cy - r);
                    Mouse(0x20C, cx, cy - r, 1);
                    Verify(!wheel.IsOpen && log.LastOrDefault() == "fk-search", "Top sector release did not execute the bound entry.");
                }
            }

            Mouse(0x20B, cx, cy, 1);
            Mouse(0x020A, cx, cy, -120);
            Verify(Page() == 1, "Scroll wheel did not advance the page.");
            Key(9, true);
            Key(9, false);
            Verify(Page() == 0, "Tab did not turn exactly one page.");
            Mouse(0x201, cx, cy);
            Mouse(0x202, cx, cy);
            Verify(Page() == 1, "Center click did not turn the page.");
            Mouse(0x020A, cx, cy, 120);
            int corner = (int)Math.Round(r * .7071);
            Mouse(0x200, cx - corner, cy - corner);
            Mouse(0x20C, cx - corner, cy - corner, 1);
            Verify(wheel.IsOpen && Page() == 1, "Dedicated next-page sector did not stay open.");
            Mouse(0x201, cx, cy - r);
            Mouse(0x202, cx, cy - r);
            Verify(!wheel.IsOpen && log.Last() == "fk-stage", "Following a page-turn sector did not execute from the new page.");
            wheel.Configure(settings with { Pages = [.. settings.Pages, new()] }, false, false, InterfaceLanguage.English);
            Mouse(0x20B, cx, cy, 1);
            Mouse(0x020A, cx, cy, 120);
            Verify(Page() == 2, "Scrolling upward did not move to the preceding page.");
            Mouse(0x020A, cx, cy, -120);
            Verify(Page() == 0, "Scrolling downward did not move to the following page.");
            Center(out cx, out cy, out r);
            var (inner, _, _) = RadialWheelSettings.GetStyleDimensions(settings.Style);
            double arcRadius = (inner - 5) * 0.78 * r / 110;
            int arcX = cx - (int)Math.Round(Math.Sqrt(3) / 2 * arcRadius);
            int arcY = cy - (int)Math.Round(arcRadius / 2);
            Mouse(0x201, arcX, arcY);
            Mouse(0x202, arcX, arcY);
            Verify(Page() == 2, "Clicking page three's ring segment did not jump directly from page one.");
            Mouse(0x20C, cx, cy, 1);
            wheel.Configure(settings, false, false, InterfaceLanguage.English);
            Mouse(0x20B, cx, cy, 1);
            wheel.Configure(settings, true, false, InterfaceLanguage.English);
            Verify(!wheel.IsOpen && (nint)Field(wheel, "mouseHook") == 0 && (nint)Field(wheel, "keyHook") == 0, "Scene suspension retained a hook or visible window.");
            wheel.Configure(settings with { Trigger = WheelTrigger.Middle }, false, false, InterfaceLanguage.English);
            Mouse(0x207, cx, cy);
            Mouse(0x208, cx, cy);
            Verify(!wheel.IsOpen, "Center release did not cancel the middle-button wheel.");
            int executions = log.Count;
            Mouse(0x207, cx, cy, pump: false);
            Mouse(0x200, cx + r, cy, pump: false);
            Mouse(0x208, cx + r, cy, pump: false);
            Mouse(0x200, cx, cy - r, pump: false);
            Pump();
            Verify(!wheel.IsOpen && log.Count == executions + 1 && log.Last() == "fk-convert",
                "A move queued after a rapid release overwrote the committed direction.");
            Mouse(0x207, cx, cy, pump: false);
            Mouse(0x208, cx, cy - r, pump: false);
            Mouse(0x207, cx, cy, pump: false);
            Mouse(0x208, cx + r, cy, pump: false);
            Pump();
            Verify(!wheel.IsOpen && log.Count == executions + 3 && log[^2] == "fk-search" && log[^1] == "fk-convert",
                "Two queued gestures lost a press or overwrote each other's direction.");
            var afterCycles = GetGuiResources(proc.Handle, 0);
            Verify(afterCycles <= idleGdi + 1, "GDI handles grew across repeated wheel lifetimes.");

            var png = Path.Join(directory, "wheel-probe-icon.png");
            File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAACAAAAAgCAYAAABzenr0AAAAMElEQVR4nO3OIQEAAAgDMPI8FAEpCTEwE/OrTO+nEhAQEBAQEBAQEBAQEBAQyHPgAA40xHl+QS2GAAAAAElFTkSuQmCC"));
            var pngAction = new WheelAction("key-probe", "PNG", "Ctrl+C", "key", png);
            var fileAction = WheelCatalog.FromPath(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
            var imagePage = new WheelPage();
            imagePage.Slots[0] = pngAction;
            imagePage.Slots[1] = fileAction;
            var imageSettings = settings with
            {
                Pages = [imagePage],
                ActivePage = 0,
                Trigger = WheelTrigger.Middle
            };
            RadialWheelIconCache.PrepareAsync(imageSettings, iconDirectory).GetAwaiter().GetResult();
            wheel.Configure(imageSettings, false, false, InterfaceLanguage.English);
            long beforeImages = PrivateBytes();
            Mouse(0x207, cx, cy);
            var images = (Dictionary<WheelAction, ShellFileIcon.Pixels?>)Field(Surface()!, "icons");
            var loadedIcon = images[pngAction];
            Verify(loadedIcon != null && loadedIcon.Bgra[0] == 0x5e && loadedIcon.Bgra[1] == 0xaa && loadedIcon.Bgra[2] == 0x2a &&
                images[fileAction] != null, "The PNG or shell icon was not decoded correctly.");
            long imageDelta = PrivateBytes() - beforeImages;
            Snapshot("native-real-icons");
            Mouse(0x208, cx, cy);
            settings = settings with
            {
                Trigger = WheelTrigger.AltQ, Pages = [new()]
            };
            wheel.Configure(settings, false, false, InterfaceLanguage.English);
            Verify(wheel.LastRegistrationError == 0 && !RegisterHotKey(owner, 0x5F09, 0x4001, 0x51), "Alt+Q was not registered.");
            var begin = Controller.GetMethod("Begin", Fields)!;
            object At(int x, int y) => Activator.CreateInstance(begin.GetParameters()[0].ParameterType, x, y)!;
            foreach (int releaseKey in new[] { 0x51, 0xA4, 0xA5 })
            {
                begin.Invoke(wheel, [At(cx, cy)]);
                Pump();
                Verify(wheel.IsOpen, "Alt+Q could not open the popup.");
                Key(releaseKey, false);
                Verify(!wheel.IsOpen && (nint)Field(wheel, "mouseHook") == 0 && (nint)Field(wheel, "keyHook") == 0,
                    "Releasing part of the chord retained the wheel or its transient hooks.");
            }
            wheel.Configure(settings, true, false, InterfaceLanguage.English);
            Verify(RegisterHotKey(owner, 0x5F09, 0x4001, 0x51), "Suspension did not release Alt+Q for another caller.");
            UnregisterHotKey(owner, 0x5F09);

            // Verify X2 mouse button trigger
            var x2Settings = settings with { Trigger = WheelTrigger.X2 };
            wheel.Configure(x2Settings, false, false, InterfaceLanguage.English);
            Verify(wheel.LastRegistrationError == 0, "Mouse X2 trigger failed to register.");
            Mouse(0x20B, cx, cy, 2);
            Verify(wheel.IsOpen, "The X2 callback did not create the wheel.");
            Mouse(0x20C, cx, cy, 2);
            Verify(!wheel.IsOpen, "The X2 release did not close the wheel.");

            // Verify custom keyboard chord (Alt+Shift+F9 -> mods=5, vk=0x78)
            var customKeySettings = settings with { Trigger = WheelTrigger.Custom, CustomTrigger = "Alt+Shift+F9" };
            wheel.Configure(customKeySettings, false, false, InterfaceLanguage.English);
            Verify(wheel.LastRegistrationError == 0 && !RegisterHotKey(owner, 0x5F0A, 0x4005, 0x78), $"Custom Alt+Shift+F9 trigger was not registered (err={wheel.LastRegistrationError}).");
            foreach (int releaseKey in new[] { 0x78, 0xA0, 0xA4 })
            {
                begin.Invoke(wheel, [At(cx, cy)]);
                Pump();
                Verify(wheel.IsOpen, "Custom Alt+Shift+F9 could not open the popup.");
                Key(releaseKey, false);
                Verify(!wheel.IsOpen && (nint)Field(wheel, "mouseHook") == 0 && (nint)Field(wheel, "keyHook") == 0,
                    "Releasing part of custom chord retained the wheel or its transient hooks.");
            }
            wheel.Configure(customKeySettings, true, false, InterfaceLanguage.English);
            Verify(RegisterHotKey(owner, 0x5F0A, 0x4005, 0x78), "Suspension did not release custom Alt+Shift+F9.");
            UnregisterHotKey(owner, 0x5F0A);
            var highDpi = new List<object>();
            var type = Controller.Assembly.GetType("FileAssistant.Infrastructure.Windows.RadialWheelSurface")!;
            var constructor = type.GetConstructors(Fields).Single();
            var parameters = constructor.GetParameters();
            var work = Activator.CreateInstance(parameters[1].ParameterType)!;
            work.GetType().GetField("Right")!.SetValue(work, 1024);
            work.GetType().GetField("Bottom")!.SetValue(work, 720);
            foreach (var dpi in new uint[] { 120, 144, 192 })
            {
                long before = PrivateBytes();
                nint handle;
                using (var surface = (IDisposable)constructor.Invoke([At(1023, 719), work, dpi, iconDirectory]))
                {
                    type.GetMethod("Paint")!.Invoke(surface, [imageSettings, 0, -1, false, InterfaceLanguage.English, (Func<WheelAction, string>)(a => WheelCatalog.Label(a, false)), -1]);
                    handle = (nint)Field(surface, "window");
                    Verify(GetWindowRect(handle, out var rect) && rect.Right == 1024 && rect.Bottom == 720, "High-DPI right/bottom clipping.");
                    int edge = rect.Right - rect.Left, x = rect.Right - edge / 2, y = rect.Bottom - edge / 2;
                    Verify(edge == Math.Min(448, 360 * dpi / 96) &&
                        (bool)type.GetMethod("InCenter")!.Invoke(surface, [At(x, y), imageSettings.Style])! &&
                        (int)type.GetMethod("Hit")!.Invoke(surface, [At(x, y - edge * 110 / 360), imageSettings.Style, 8])! == 0,
                        "High-DPI raster and pointer geometry disagree.");
                    var mask = Field(surface, "mask");
                    long bytes = 4 * (edge * edge + (int)Field(mask, "Width") * (int)Field(mask, "Height"));
                    long delta = PrivateBytes() - before;
                    highDpi.Add(new { dpi, edge, backingBytes = bytes, privateDelta = delta });
                    if (dpi == 192)
                        Snapshot("native-high-dpi", surface);
                }

                Verify(!IsWindow(handle), "High-DPI popup was not destroyed.");
            }

            return new
            {
                styles = 4,
                counts = new[] { 4, 6, 8 },
                callbacksObserved = true,
                actualLayeredWindows = true,
                directPageArcClick = true,
                systemInputInjected = false,
                coldPrivateDelta = coldShown - coldBefore,
                maxWarmPrivateDelta = maxWarmDelta,
                warmSamples,
                imagePrivateDelta = imageDelta,
                backingBytes,
                idleWindowCount = 0,
                highDpi,
                gdiBefore = idleGdi,
                gdiAfterCycles = afterCycles,
                gdiAfterShellIcon = GetGuiResources(proc.Handle, 0),
                recalls = log.Count
            };
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Id;
        public nuint Wparam;
        public nint Lparam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, PeakPagedPool, PagedPool,
            PeakNonPagedPool, NonPagedPool, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(nint process, ref MemoryCounters counters, uint size);

    [DllImport("user32")]
    private static extern bool PeekMessageW(out Msg msg, nint hwnd, uint first, uint last, uint flags);
    [DllImport("user32")]
    private static extern nint DispatchMessageW(ref Msg msg);
    [DllImport("user32")]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32")]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32")]
    private static extern bool IsWindow(nint hwnd);
    [DllImport("user32")]
    private static extern int GetGuiResources(nint process, int flags);
    [DllImport("user32")]
    private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")]
    private static extern bool UnregisterHotKey(nint hwnd, int id);
}
