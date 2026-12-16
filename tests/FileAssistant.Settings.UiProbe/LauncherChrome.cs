using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.App.Resources;
using FileAssistant.Core.Settings;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckLauncherChrome()
    {
        await Preferences.UpdateAsync(state => state with { Mode = AppearanceMode.Light, Palette = "sand" });
        Window.AppWindow.Hide();
        typeof(MainApp).GetMethod("ToggleLauncher", InstancePrivate)!.Invoke(this, null);
        var launcher = (LauncherWindow)typeof(MainApp).GetField("launcher", InstancePrivate)!.GetValue(this)!;
        var surface = (FrameworkElement)launcher.Content;
        await Until(() => surface.IsLoaded && launcher.AppWindow.IsVisible, "Launcher did not open on the private desktop.");
        await Settle(surface);
        await CheckFavoriteInsertion(launcher, surface);
        await CheckLauncherFrame(launcher, surface);
        await CheckFrameRim(launcher, surface, "light-default");
        await CheckScopePlacement(launcher, surface, "light-default");

        var window = launcher.AppWindow;
        var work = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Nearest).WorkArea;
        var scale = surface.XamlRoot.RasterizationScale;
        await Preferences.UpdateAsync(state => state with { Mode = AppearanceMode.Dark, Palette = "charcoal" });
        await Until(() => surface.ActualTheme == ElementTheme.Dark, "The launcher did not apply dark theme.");
        typeof(LauncherWindow).GetField("manuallySized", InstancePrivate)!.SetValue(launcher, true);
        var shortSize = new SizeInt32((int)Math.Round(480 * scale), (int)Math.Round(178 * scale));
        window.MoveAndResize(new RectInt32(work.X + work.Width - shortSize.Width, work.Y + work.Height - shortSize.Height,
            shortSize.Width, shortSize.Height));
        await Settle(surface);
        await CheckFrameRim(launcher, surface, "dark-short-at-bottom");
        await CheckScopePlacement(launcher, surface, "dark-short-at-bottom");
        Require(window.Size.Equals(shortSize), "Opening a menu changed the stored manual window size.");
    }

    private static async Task CheckFavoriteInsertion(LauncherWindow launcher, FrameworkElement surface)
    {
        var type = typeof(LauncherWindow);
        var add = type.GetMethod("AddPrograms", InstancePrivate)!;
        var move = type.GetMethod("MoveFavoriteAsync", InstancePrivate)!;
        var hover = type.GetMethod("UpdateFavoriteInsertion", InstancePrivate)!;
        var grid = (GridView)surface.FindName("FavoritesGrid");
        var host = (Grid)surface.FindName("FavoriteDropHost");
        var line = (Border)surface.FindName("FavoriteInsertionLine");
        var paths = Enumerable.Range(1, 12).Select(i => Path.Join(profile, $"Pinned-{i:D2}.cmd")).ToArray();
        foreach (string path in paths) File.WriteAllText(path, "@exit /b");
        await (Task)add.Invoke(launcher, [paths])!;
        await Until(() => grid.Items.Count == paths.Length && grid.ContainerFromIndex(10) is GridViewItem { ActualWidth: > 0 },
            "The wrapped pinned grid did not finish layout.");
        await Settle(surface);

        int Hover(int index, double fraction)
        {
            var tile = (GridViewItem)grid.ContainerFromIndex(index);
            var pos = tile.TransformToVisual(host).TransformPoint(new Point(tile.ActualWidth * fraction, tile.ActualHeight / 2));
            return (int)hover.Invoke(launcher, [pos])!;
        }
        string[] Order() => grid.Items.Cast<LauncherRow>().Select(r => r.Item.Path).ToArray();
        var original = Order();
        int left = Hover(1, 0.25);
        double leftX = Canvas.GetLeft(line);
        int right = Hover(1, 0.75);
        Require(left == 1 && right == 2 && Canvas.GetLeft(line) > leftX && line.Visibility == Visibility.Visible &&
            Order().SequenceEqual(original), "Hovering a tile did not show distinct left/right slots with a stable order.");
        await SavePng(surface, "pinned-insert-right", minimumHeight: 150);
        await (Task)move.Invoke(launcher, [grid.Items[0], right])!;
        Require(Order()[1] == original[0], "Dropping to the right of an adjacent item placed it on the wrong side.");
        await Settle(surface);
        int wrapped = Hover(10, 0.25);
        Require(wrapped == 10, "The second grid row used the wrong insertion slot.");
        await (Task)move.Invoke(launcher, [grid.Items[11], wrapped])!;
        var saved = Order();
        Require(saved[10] == original[11] && grid.Items.Cast<LauncherRow>().Take(9)
            .Select(r => r.SlotDigit).SequenceEqual(Enumerable.Range(1, 9).Select(i => i.ToString())), "Wrapped order or shortcut labels are stale.");
        Require((int)hover.Invoke(launcher, [new Point(-1, 0)])! == -1 && line.Visibility == Visibility.Collapsed,
            "An outside drop retained its insertion cue.");
        var persisted = System.Text.Json.JsonSerializer.Deserialize<FileAssistant.Core.Features.Launcher.LauncherUse[]>(
            File.ReadAllText(Path.Join(profile, "launcher-history.json")))!;
        Require(persisted.Where(r => r.Pinned).Select(r => r.Path).SequenceEqual(saved), "Pinned order was not saved.");

        foreach (var icon in AppIconCatalog.Choices)
        {
            await Preferences.UpdateAsync(s => s with { AppIcon = icon.Id });
            await Until(() => ((Image)surface.FindName("Brand")).Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage bitmap &&
                bitmap.UriSource.AbsolutePath == $"/Assets/AppIcons/{icon.Id}.png" && bitmap.PixelWidth > 0, "Launcher logo did not load: " + icon.Id);
        }
        evidence.Add(new { pinnedApps = paths.Length, left, right, wrapped, persisted = true, icons = AppIconCatalog.Choices.Count });
    }

    private static async Task CheckFrameRim(LauncherWindow launcher, FrameworkElement surface, string scenario)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(launcher);
        var window = launcher.AppWindow;
        var screenshot = "launcher-frame-" + scenario;
        await SavePng(surface, screenshot, minimumHeight: 150, nativeClientWindow: hwnd);
        var file = await StorageFile.GetFileFromPathAsync(Path.Join(output, screenshot + ".png"));
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var image = (await decoder.GetPixelDataAsync()).DetachPixelData();
        int w = (int)decoder.PixelWidth, h = (int)decoder.PixelHeight;
        uint Pixel(int x, int y) => BitConverter.ToUInt32(image, 4 * (y * w + x));
        uint[] Edges(int d) => [Pixel(d, h / 2), Pixel(w - 1 - d, h / 2), Pixel(w / 2, d), Pixel(w / 2, h - 1 - d)];

        var body = surface.FindName("WindowBody") as Grid ?? throw new InvalidDataException("The launcher body does not share the outer rim geometry.");
        var clip = ElementCompositionPreview.GetElementVisual(body).Clip as CompositionGeometricClip;
        var corners = clip?.Geometry as CompositionRoundedRectangleGeometry;
        var scale = surface.XamlRoot.RasterizationScale;
        Require(corners is not null && corners.CornerRadius.X == corners.CornerRadius.Y && body.Margin == new Thickness(1),
            $"The launcher body does not preserve the same radius and a one-DIP inset ({scenario}).");
        var outline = Edges(0);
        Require(outline.Distinct().Count() == 1 && Edges((int)Math.Ceiling(scale)).All(color => color != outline[0]),
            $"The window edge color or thickness differs across sides ({scenario}): {string.Join(", ", outline.Select(color => $"#{color:X8}"))}.");

        var native = CreateRectRgn(0, 0, 0, 0);
        var curves = new List<int[]>();
        try
        {
            Require(GetWindowRgn(hwnd, native) > 1 && window.Size.Equals(window.ClientSize), "The launcher HWND must own the outer rounded edge.");
            int Cut(int y, bool right) => Enumerable.Range(0, (int)Math.Ceiling(24 * scale))
                .First(offset => PtInRegion(native, right ? w - 1 - offset : offset, y));
            for (int inset = 0; inset < Math.Ceiling(6 * scale); inset++)
            {
                int[] offsets = [Cut(inset, false), Cut(inset, true), Cut(h - 1 - inset, false), Cut(h - 1 - inset, true)];
                Require(offsets.Max() - offsets.Min() <= 1, $"The four native corner profiles differ ({scenario}): {string.Join(", ", offsets)}.");
                curves.Add(offsets);
            }
            var outerRadius = (1 + corners!.CornerRadius.X) * scale;
            Require(Math.Abs(curves[0].Max() - outerRadius) <= 2, $"The native edge and inner clip radii do not match ({scenario}).");
            evidence.Add(new { launcherRim = scenario, outsideRadiusDip = outerRadius / scale, edgeColor = $"#{outline[0]:X8}", innerClip = true,
                w, h, scale, symmetricTopAndBottomCornerCuts = curves });
        }
        finally { DeleteObject(native); }
    }

    private static async Task CheckScopePlacement(LauncherWindow launcher, FrameworkElement surface, string scenario)
    {
        var filter = (ButtonBase)surface.FindName("FilterButton");
        var label = (TextBlock)surface.FindName("FilterName");
        var query = (TextBox)surface.FindName("Query");
        var initial = label.Text;
        string target = initial == "文件夹" ? "图片" : "文件夹";
        ListView? Choices() => (filter as DropDownButton)?.Flyout is Flyout { IsOpen: true, Content: ListView list } ? list : null;
        MenuFlyoutItem[] MenuItems() => VisualTreeHelper.GetOpenPopupsForXamlRoot(surface.XamlRoot)
            .Select(popup => popup.Child).OfType<FrameworkElement>().SelectMany(Elements).OfType<MenuFlyoutItem>().ToArray();
        bool MenuIsOpen() => Choices() is not null || MenuItems().Length > 0;

        InvokeButton(filter);
        await Until(MenuIsOpen, $"The search scope menu did not open ({scenario}).");
        await Settle(surface);
        var anchor = ScreenBounds(filter);
        var list = Choices();
        var oldItems = list is null ? MenuItems() : [];
        var count = list?.Items.Count ?? oldItems.Length;
        var menu = list is null ? ScreenBounds(oldItems[0]) : ScreenBounds(list);
        var window = launcher.AppWindow;
        var origin = window.Position;
        var work = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Nearest).WorkArea;
        evidence.Add(new { launcherScope = scenario, anchor, menu, origin = new { origin.X, origin.Y },
            work = new { work.X, work.Y, work.Width, work.Height }, count });
        Require(count == 8, $"Expected seven file scopes plus content search ({scenario}), found {count}.");
        Require(menu.Width > 0 && menu.Height > 0 && menu.Top >= anchor.Bottom - 1 && menu.Top - anchor.Bottom <= 28 * surface.XamlRoot.RasterizationScale,
            $"The search scope menu opened away from the bottom of its control ({scenario}). Button {anchor}, menu {menu}.");
        Require(origin.X + menu.Left >= work.X - 1 && origin.X + menu.Right <= work.X + work.Width + 1 &&
            origin.Y + menu.Bottom <= work.Y + work.Height + 1,
            $"The visible search scope menu exceeds the work area ({scenario}). Button {anchor}, menu {menu}, work {work}.");

        if (list is not null)
        {
            var presenter = VisualTreeHelper.GetOpenPopupsForXamlRoot(surface.XamlRoot).Select(popup => popup.Child)
                .OfType<FrameworkElement>().First(element => Elements(element).Contains(list));
            var menuInset = list.TransformToVisual(presenter).TransformPoint(default);
            double scale = surface.XamlRoot.RasterizationScale;
            evidence.Add(new { scopePresenter = scenario, clientX = menu.Left - menuInset.X * scale, clientY = menu.Top - menuInset.Y * scale });
            await SavePng(presenter, "launcher-scope-" + scenario, minimumWidth: 100, minimumHeight: 75, minimumSampledColors: 10);
            var unselected = Elements(list).OfType<ListViewItem>().First(item => !item.IsSelected);
            var text = Elements(unselected).OfType<TextBlock>().Single();
            var palette = (WorkspacePalette)Application.Current.Resources["Palette_" + Preferences.Current.Palette];
            var background = ((Control)presenter).Background switch
            {
                SolidColorBrush brush => brush.Color,
                AcrylicBrush brush => brush.FallbackColor,
                _ => palette.Card
            };
            var foreground = ColorOf(text.Foreground);
            var contrast = Contrast(foreground, background, palette.Card);
            evidence.Add(new { scopeText = scenario, foreground = foreground.ToString(), background = background.ToString(), contrast });
            Require(contrast >= 4.5, $"Search scope text has insufficient contrast ({scenario}): {contrast:F2}:1.");
            var focus = FocusManager.GetFocusedElement(surface.XamlRoot);
            Require(focus is ListViewItem && await TargetedKeyAsync(list.SelectedIndex == list.Items.Count - 1 ? 0x26 : 0x28, 0,
                () => FocusManager.GetFocusedElement(surface.XamlRoot) is ListViewItem next && !ReferenceEquals(next, focus)),
                $"Arrow keys did not move through the search scopes ({scenario}).");
            var option = list.Items.OfType<FileAssistant.App.Controls.SelectionOption>().Single(item => item.Text == target);
            list.SelectedItem = option;
            list.ScrollIntoView(option);
            await Until(() => list.ContainerFromItem(option) is ListViewItem candidate && candidate.ActualHeight > 0,
                $"The search scope option '{target}' could not be reached ({scenario}).");
            Require(((ListViewItem)list.ContainerFromItem(option)).Focus(FocusState.Keyboard), $"Could not focus '{target}' ({scenario}).");
        }
        else Require(oldItems.Single(item => item.Text == target).Focus(FocusState.Keyboard), $"Could not focus '{target}' ({scenario}).");
        Require(await TargetedKeyAsync(0x0D, 0, () => label.Text == target), $"Enter did not select '{target}' ({scenario}).");
        await Until(() => !MenuIsOpen() && ReferenceEquals(FocusManager.GetFocusedElement(surface.XamlRoot), query),
            $"Selecting a search scope did not restore query focus ({scenario}).");
        InvokeButton(filter);
        await Until(MenuIsOpen, $"Could not reopen the search scope menu ({scenario}).");
        await Settle(surface);
        Require(await TargetedKeyAsync(0x1B, 0, () => !MenuIsOpen()), $"Escape did not dismiss the search scope menu ({scenario}).");
        await Until(() => ReferenceEquals(FocusManager.GetFocusedElement(surface.XamlRoot), query), $"Escape did not restore query focus ({scenario}).");
        Require(launcher.AppWindow.IsVisible && label.Text == target, $"Escape hid the launcher or changed the scope ({scenario}).");
        evidence.Add(new { launcherScopeKeyboard = scenario, selected = target, arrows = true, enter = true, escape = true, queryRefocused = true });
    }

    private static Rect ScreenBounds(FrameworkElement element) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetBoundingRectangle()
        ?? throw new InvalidOperationException("The native probe could not read bounds for " + element.GetType().Name);
}
