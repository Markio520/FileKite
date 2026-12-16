using System.Reflection;
using System.Runtime.InteropServices;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Tray;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Settings;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Streams;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckTrayMenu(SharedIndexEngine index, WorkspacePage workspace, string seed)
    {
        await Preferences.UpdateAsync(s => s with { Language = InterfaceLanguage.SimplifiedChinese, Mode = AppearanceMode.Light,
            FloatingShelf = s.FloatingShelf with { Enabled = true, FixedEdge = true, AutoCollapse = false },
            PrewarmIndex = false, ConfirmBusyExit = false, CheckUpdatesAtStartup = false, AppIcon = "cobalt" });
        await Workspace.LoadCollectionAsync();
        var type = typeof(MainApp);
        type.GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        var shell = (DesktopShell)type.GetField("shell", InstancePrivate)!.GetValue(this)!;
        PointInt32? requested = null;
        shell.ContextMenuRequested += p => requested = p;
        Window.AppWindow.Hide();
        var shelf = type.GetField("floatingShelf", InstancePrivate)!.GetValue(this)!;
        var toggle = shelf.GetType().GetMethod("Toggle")!;
        var mode = shelf.GetType().GetField("dockMode", InstancePrivate)!;
        for (int i = 0; i < 3; i++)
        {
            toggle.Invoke(shelf, null);
            await Until(() => mode.GetValue(shelf)?.ToString() == "Expanded", "Fixed shelf did not expand.");
            await Task.Delay(i == 1 ? 65 : 320);
            if (i == 2) break;
            toggle.Invoke(shelf, null);
            await Until(() => mode.GetValue(shelf)?.ToString() == "Indicator", "Fixed shelf did not collapse.");
            await Task.Delay(65);
        }
        var dock = shelf.GetType().GetField("dock", InstancePrivate)!.GetValue(shelf)!;
        var frame = (Border)dock.GetType().GetField("frame", InstancePrivate)!.GetValue(dock)!;
        await Settle(frame);
        Require(frame.ActualWidth > 250 && frame.IsHitTestVisible, "Shelf did not settle after a rapid reversal.");
        await SavePng(frame, "shelf-expanded", minimumSampledColors: 10);
        void RightClick() => SendWaveMessage(WindowHandle, 0x8000 + 61, 0, (1 << 16) | 0x007B);
        RightClick();
        var field = type.GetField("trayMenu", InstancePrivate)!;
        await Until(() => field.GetValue(this) is TrayMenuWindow w && w.AppWindow.IsVisible, "Tray callback did not open its WinUI menu.");
        var menu = (TrayMenuWindow)field.GetValue(this)!;
        var root = (FrameworkElement)menu.Content;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(menu);
        Require(root.KeyboardAcceleratorPlacementMode == Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden, "Esc has an automatic hover tooltip.");
        T Element<T>(string name) where T : FrameworkElement => (T)root.FindName(name);
        async Task Reopen()
        {
            RightClick();
            await Until(() => field.GetValue(this) is TrayMenuWindow current && current.AppWindow.IsVisible, "The tray menu did not reopen.");
            menu = (TrayMenuWindow)field.GetValue(this)!;
            root = (FrameworkElement)menu.Content;
            hwnd = WinRT.Interop.WindowNative.GetWindowHandle(menu);
            await Settle(root);
        }
        await Until(() => root.IsLoaded && root.ActualTheme == ElementTheme.Light, "Light tray root was not loaded.");
        SendWaveMessage(hwnd, 0x0010, 0, 0); // WM_CLOSE, as delivered by Alt+F4
        await Until(() => !menu.AppWindow.IsVisible, "System close did not dismiss the tray menu.");
        await Reopen();
        Log("Tray reopened after native close.");
        Require(requested.HasValue && !Window.AppWindow.IsVisible, "Tray activation exposed the main window.");
        var style = GetTrayWindowStyle(hwnd, -20);
        Require((style & 0x80) != 0 && (style & 0x40000) == 0 && menu.AppWindow.Size.Equals(menu.AppWindow.ClientSize), "Unexpected non-client frame or extended style.");
        Require(Element<Border>("CountBadge").Visibility == Visibility.Collapsed, "An empty staging badge was visible.");
        await Until(() => Element<TextBlock>("IndexStatus").Text == "未就绪", "An unused index was presented as ready.");
        string[] paths = ["one.txt", "two.txt", "three.txt"];
        paths = paths.Select(p => Path.Join(seed, p)).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "private tray sample");
        await Workspace.ImportPathsAsync(paths);
        // Keep the tiny fixture's real scan in progress for one status poll.
        using (var finishScan = new ManualResetEventSlim())
        {
            void HoldPublication(string _) => finishScan.Wait(TimeSpan.FromSeconds(10));
            index.Changed += HoldPublication;
            var scan = index.SynchronizeAsync();
            try { await Until(() => Element<TextBlock>("IndexStatus").Text == "索引中…", "The running scan did not reach the tray."); }
            finally { finishScan.Set(); index.Changed -= HoldPublication; await scan; }
        }
        await Until(() => Element<TextBlock>("IndexStatus").Text == "索引就绪" && Element<TextBlock>("StagedCount").Text == "3",
            "The live status/count did not update while the menu was open.", 30);

        var show = typeof(TrayMenuWindow).GetMethod("ShowAt", InstancePrivate)!;
        var bounds = typeof(TrayMenuWindow).GetMethod("BoundsAt", BindingFlags.Static | BindingFlags.NonPublic)!;
        RectInt32 Expected(PointInt32 p, RectInt32 work, double scale) => (RectInt32)bounds.Invoke(null, [p, work, scale])!;
        var displays = DisplayArea.FindAll();
        for (int displayIndex = 0; displayIndex < displays.Count; displayIndex++)
        {
            var display = displays[displayIndex];
            var work = display.WorkArea;
            work.X += display.OuterBounds.X;
            work.Y += display.OuterBounds.Y;
            foreach (var point in new[] { new PointInt32(work.X + 1, work.Y + 1), new(work.X + work.Width - 2, work.Y + work.Height), new(work.X + work.Width / 2, work.Y + work.Height) })
            {
                show.Invoke(menu, [point]);
                await Settle(root);
                var target = Expected(point, work, root.XamlRoot.RasterizationScale);
                var w = menu.AppWindow;
                Require(w.Position.X == target.X && w.Position.Y == target.Y && w.Size.Width == target.Width && w.Size.Height == target.Height,
                    $"Native menu placement differs at {point}: expected {target}, actual {w.Position} {w.Size}.");
            }
        }
        foreach (double scale in new[] { 1d, 1.25, 1.5, 1.75, 2 })
        {
            var work = new RectInt32(-1904, -192, 1800, 904);
            var point = new PointInt32(work.X + work.Width, work.Y + work.Height + 20);
            var r = Expected(point, work, scale);
            Require(r.Width == (int)Math.Round(242 * scale) && r.Height == (int)Math.Round(349 * scale) &&
                r.X + r.Width == work.X + work.Width && r.Y + r.Height == work.Y + work.Height - (int)Math.Round(4 * scale), "Mixed-DPI geometry escaped the virtual work area.");
        }

        Require(Microsoft.UI.Xaml.Automation.AutomationProperties.GetAcceleratorKey(Element<Button>("OpenAction")) == Preferences.Current.Shortcuts.ToggleWindow &&
            Element<TextBlock>("OpenKeys").Text == Preferences.Current.Shortcuts.ToggleWindow.Replace("Shift+", "⇧+") &&
            Element<TextBlock>("SearchKeys").Text == Preferences.Current.Shortcuts.GlobalSearch, "Shortcut labels are stale.");
        foreach (string name in new[] { "IndexAction", "ShelfAction", "SettingsAction", "ExitAction" })
        {
            var row = Element<Button>(name);
            Require(Elements(row).OfType<TextBlock>().Count(t => t.Text == (string)row.Content) == 1,
                "A command without a badge rendered its caption twice: " + name);
        }
        async Task Switch(string control, AppearanceMode mode, ElementTheme theme)
        {
            InvokeButton(Element<Button>(control));
            await Until(() => Preferences.Current.Mode == mode && root.ActualTheme == theme &&
                ((FrameworkElement)Window.Content).ActualTheme == theme, "The theme switch did not reach both windows.");
            Require(menu.AppWindow.IsVisible, "Appearance closed the tray menu.");
            await Settle(root);
        }
        async Task CheckTrayIcons()
        {
            var icon = Element<Image>("BrandIcon");
            var hashes = new HashSet<string>();
            foreach (var choice in AppIconCatalog.Choices)
            {
                await Preferences.UpdateAsync(s => s with { AppIcon = choice.Id });
                await Until(() => icon.Source is BitmapImage bitmap && bitmap.PixelWidth > 0 &&
                    bitmap.UriSource.AbsolutePath == $"/Assets/AppIcons/{choice.Id}.png", "Tray menu did not load " + choice.Id);
                Require(icon.Stretch == Stretch.Uniform, "Tray logo can crop the selected artwork.");
                var image = new RenderTargetBitmap();
                await image.RenderAsync(icon);
                var pixels = ReadPixels(await image.GetPixelsAsync());
                Require(pixels.Any(v => v != 0) && hashes.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))),
                    $"Tray menu did not draw a distinct {choice.Id} logo in {root.ActualTheme}.");
            }
            evidence.Add(new { trayLogoTheme = root.ActualTheme.ToString(), distinctRenderedIcons = hashes.Count });
            await Preferences.UpdateAsync(s => s with { AppIcon = AppIconCatalog.Default });
            await Settle(root);
        }
        await CheckTrayIcons();
        await SavePng(root, "tray-light", minimumWidth: 210, minimumHeight: 290, nativeClientWindow: hwnd);
        await Switch("DarkMode", AppearanceMode.Dark, ElementTheme.Dark);
        await CheckTrayIcons();
        await SavePng(root, "tray-dark", minimumWidth: 210, minimumHeight: 290, nativeClientWindow: hwnd);
        var bg = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
        await Switch("SystemMode", AppearanceMode.System, bg.R + bg.G + bg.B > 382 ? ElementTheme.Light : ElementTheme.Dark);
        await Switch("LightMode", AppearanceMode.Light, ElementTheme.Light);
        var hoverTarget = GetFocus();
        var hoverPoint = new MousePoint { X = 55, Y = 132 };
        Require(hoverTarget != 0 && ClientToScreen(hwnd, ref hoverPoint) && ScreenToClient(hoverTarget, ref hoverPoint), "No private menu input target.");
        var hoverPosition = (nint)((hoverPoint.X & 0xffff) | (hoverPoint.Y << 16));
        PostMessageW(hoverTarget, 0x0200, 0, hoverPosition);
        PostMessageW(hoverTarget, 0x02A1, 0, hoverPosition);
        for (int i = 0; i < 18; i++)
        {
            await Task.Delay(100);
            Require(!VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Any(p => p.Child is FrameworkElement tip &&
                (tip is ToolTip { Content: "Esc" } || Elements(tip).OfType<TextBlock>().Any(t => t.Text == "Esc"))), "The hover timer opened an Esc tooltip.");
        }
        var quit = Element<Button>("ExitAction");
        VisualStateManager.GoToState(quit, "PointerOver", false);
        await Settle(root);
        var hot = Elements(quit).OfType<TextBlock>().Single(v => v.Name == "Caption");
        var wash = Elements(quit).OfType<Border>().Single(v => v.Name == "Wash");
        var glyph = Elements(quit).OfType<Microsoft.UI.Xaml.Shapes.Path>().Single(v => v.Name == "GlyphPath");
        Require(hot.Foreground is SolidColorBrush text && text.Color.ToString() == "#FFC63B32" &&
            glyph.Stroke is SolidColorBrush stroke && stroke.Color == text.Color &&
            wash.Background is SolidColorBrush fill && fill.Color.ToString() == "#17C63B32" && wash.Opacity == 1,
            $"Incorrect exit hover: {hot.Foreground} / {glyph.Stroke} / {wash.Background} / {wash.Opacity}");
        VisualStateManager.GoToState(quit, "Normal", false);
        await Preferences.UpdateAsync(s => s with { Shortcuts = s.Shortcuts.With(ShortcutAction.ToggleWindow, "Ctrl+Alt+F9") });
        await Until(() => Element<TextBlock>("OpenKeys").Text == "Ctrl+Alt+F9", "A changed shortcut did not reach the open menu.");

        Require(await TargetedKeyAsync(0x1B, 0, () => !menu.AppWindow.IsVisible), "Esc did not hide the tray menu.");
        Window.AppWindow.Show();
        Window.Activate();
        var openingFromMain = workspace.OpenSettingsAsync();
        var fromMain = await Opened(workspace, openingFromMain);
        Require(field.GetValue(this) is null, "Settings opened over a recently dismissed tray.");
        fromMain.Hide();
        await openingFromMain;
        await Reopen();
        Window.AppWindow.Show(false);
        // Deliver the mouse-activation sequence on this private desktop, without global input.
        var mouseActivation = SendWaveMessage(WindowHandle, 0x0021, WindowHandle, (0x0201 << 16) | 1);
        Require(mouseActivation is 1 or 2, "The outside window declined mouse activation.");
        SetActiveWindow(WindowHandle);
        SendWaveMessage(WindowHandle, 0x0201, 1, (22 << 16) | 20);
        SendWaveMessage(WindowHandle, 0x0202, 0, (22 << 16) | 20);
        await Until(() => !menu.AppWindow.IsVisible, "Activating another native window did not dismiss the tray menu.");
        typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["search"]);
        await Reopen();
        InvokeButton(Element<Button>("StagingAction"));
        await Until(() => !menu.AppWindow.IsVisible && Window.AppWindow.IsVisible &&
            (string?)typeof(WorkspacePage).GetField("currentPage", InstancePrivate)!.GetValue(workspace) == "workspace", "Staging action failed.");
        foreach (var name in new[] { "IndexAction", "SettingsAction" })
        {
            await Reopen();
            InvokeButton(Element<Button>(name));
            await Until(() => SettingsDialog.IsOpen, "Settings action failed: " + name);
            Require(field.GetValue(this) is null, "Settings opened before the hidden tray was retired.");
            var dialog = (SettingsDialog)typeof(WorkspacePage).GetField("settingsDialog", InstancePrivate)!.GetValue(workspace)!;
            var page = typeof(SettingsDialog).GetField("activePage", InstancePrivate)!.GetValue(dialog)!;
            if (name == "IndexAction") Require((string?)page.GetType().GetProperty("Id")!.GetValue(page) == "search", "Index action opened the wrong settings page.");
            dialog.Hide();
            await Until(() => !SettingsDialog.IsOpen, "Settings did not close.");
        }
        await Reopen();
        InvokeButton(Element<Button>("LauncherAction"));
        var launcher = (Window)type.GetField("launcher", InstancePrivate)!.GetValue(this)!;
        Require(!menu.AppWindow.IsVisible && launcher.AppWindow.IsVisible, "Floating search action failed.");
        await Reopen();
        Window.AppWindow.Hide();
        InvokeButton(Element<Button>("OpenAction"));
        await Until(() => !menu.AppWindow.IsVisible && Window.AppWindow.IsVisible, "Open main window action failed.");
        await CheckHorizontalDivider(workspace);
        evidence.Add(new { shellCallback = true, requestedX = requested!.Value.X, requestedY = requested.Value.Y, displays = displays.Count,
            nativeScale = root.XamlRoot.RasterizationScale, geometryScales = "100/125/150/175/200%", stagingCount = 3,
            index = "not ready → indexing → ready", liveThemes = "light/dark/system", esc = true, outsideClickActivation = true, hover = true, hoverWithoutEscTipMs = 1800 });
        await Reopen();
        await CheckTrayScale(menu, root);
        await Reopen(); // The probe exits through the actual menu action after saving its report.
        var pending = Path.Join(seed, "saved-at-quit.txt");
        File.WriteAllText(pending, "private tray shutdown sample");
        Workspace.AddSearchFiles([FileAt(pending)]);
        Require(Workspace.HasUnsavedCollection, "The final entry must be waiting for the shutdown flush.");
    }

    private static byte[] ReadPixels(Windows.Storage.Streams.IBuffer buffer)
    {
        using var reader = DataReader.FromBuffer(buffer);
        var pixels = new byte[checked((int)reader.UnconsumedBufferLength)];
        reader.ReadBytes(pixels);
        return pixels;
    }

    private static async Task CheckHorizontalDivider(WorkspacePage workspace)
    {
        // The staging workspace no longer includes a horizontal divider. Exercise
        // the shared control on the same themed root without starting a disk scan.
        var host = (Grid)workspace.Content;
        var handle = new ResizeHandle { ResizeDirection = Orientation.Vertical, Width = 320, Height = 10 };
        Grid.SetColumnSpan(handle, 3);
        Grid.SetRow(handle, 1);
        host.Children.Add(handle);
        await Settle(handle);
        var thumb = (Thumb)handle.Content;
        foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark })
        {
            await Preferences.UpdateAsync(s => s with { Mode = mode });
            await Until(() => handle.ActualTheme == (mode == AppearanceMode.Light ? ElementTheme.Light : ElementTheme.Dark), "Workspace divider theme is stale.");
            foreach (string state in new[] { "Normal", "PointerOver", "Pressed", "Focused" })
            {
                Require(VisualStateManager.GoToState(thumb, "Unfocused", false) && VisualStateManager.GoToState(thumb, "Normal", false) &&
                    VisualStateManager.GoToState(thumb, state, false), "Divider state unavailable: " + state);
                await Settle(handle);
                var image = new RenderTargetBitmap();
                await image.RenderAsync(handle);
                var pixels = ReadPixels(await image.GetPixelsAsync());
                int width = image.PixelWidth, height = image.PixelHeight;
                Require(width > 100 && height > 0, "The horizontal divider has no hit area.");
                bool drawn = false;
                for (int y = 0; y < height; y++)
                {
                    uint left = BitConverter.ToUInt32(pixels, 4 * (y * width + width / 4));
                    for (int x = width / 4; x < 3 * width / 4; x++)
                        Require(BitConverter.ToUInt32(pixels, 4 * (y * width + x)) == left, $"Uneven divider at {mode}/{state}, {x},{y}.");
                    drawn |= left != 0;
                }
                Require(state == "Normal" || drawn, $"The active divider disappeared at {mode}/{state}.");
                evidence.Add(new { dividerTheme = mode.ToString(), state, width, height, uniform = true });
            }
        }
        VisualStateManager.GoToState(thumb, "Unfocused", false);
        VisualStateManager.GoToState(thumb, "Normal", false);
        host.Children.Remove(handle);
        await Preferences.UpdateAsync(s => s with { Mode = AppearanceMode.Light });
    }

    private static async Task CheckTrayScale(TrayMenuWindow menu, FrameworkElement root)
    {
        using var source = new Microsoft.UI.Xaml.Hosting.DesktopWindowXamlSource();
        source.Initialize(Window.AppWindow.Id);
        var bridge = source.SiteBridge;
        menu.Content = new Grid();
        try
        {
            source.Content = root;
            foreach (float scale in new[] { 1.25f, 1.5f, 1.75f, 2f })
            {
                bridge.OverrideScale = scale;
                var rect = new RectInt32(0, 0, (int)Math.Round(242 * scale), (int)Math.Round(349 * scale));
                bridge.MoveAndResize(rect);
                bridge.Show();
                await Until(() => root.IsLoaded && root.XamlRoot?.RasterizationScale == scale, "The tray island did not switch DPI.");
                await Settle(root);
                var last = (FrameworkElement)root.FindName("ExitAction");
                var bottom = last.TransformToVisual(root).TransformPoint(new(0, last.ActualHeight)).Y;
                Require(Math.Abs(root.ActualWidth - 242) < 1 && Math.Abs(root.ActualHeight - 349) < 1 &&
                    bottom > 305 && bottom <= root.ActualHeight, "Scaled tray menu clipped its last row.");
                evidence.Add(new { xamlRasterizationScale = scale, root.ActualWidth, root.ActualHeight, exitRowBottom = bottom });
            }
        }
        finally { source.Content = null; menu.Content = root; }
    }

    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetTrayWindowStyle(nint hwnd, int index);
}
