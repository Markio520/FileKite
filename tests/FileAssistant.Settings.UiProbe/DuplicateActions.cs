using System.Runtime.InteropServices;
using FileAssistant.App.Features.Duplicates;
using FileAssistant.App.Features.FloatingSearch;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool PtInRegion(nint region, int x, int y);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int ReadWindowStyle(nint window, int index);

    private static async Task CheckLauncherFrame(LauncherWindow launcher, FrameworkElement surface)
    {
        var window = launcher.AppWindow;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(launcher);
        var savedPosition = window.Position;
        var savedSize = window.Size;
        var type = typeof(LauncherWindow);
        var drag = type.GetMethod("MoveFromDrag", InstancePrivate)!;
        var edgeType = type.GetNestedType("ResizeEdge", System.Reflection.BindingFlags.NonPublic)!;
        void Drag(int edges, int dx, int dy)
        {
            var origin = window.Position;
            var start = window.Size;
            type.GetField("dragOrigin", InstancePrivate)!.SetValue(launcher, new RectInt32(origin.X, origin.Y, start.Width, start.Height));
            type.GetField("dragStart", InstancePrivate)!.SetValue(launcher, new PointInt32(origin.X + 30, origin.Y + 30));
            drag.Invoke(launcher, [Enum.ToObject(edgeType, edges), new PointInt32(origin.X + 30 + dx, origin.Y + 30 + dy)]);
        }

        void CheckCorners()
        {
            var region = CreateRectRgn(0, 0, 0, 0);
            try
            {
                int w = window.Size.Width, h = window.Size.Height;
                Require(GetWindowRgn(hwnd, region) > 1, "Launcher does not have a rounded window region.");
                Require(!PtInRegion(region, 0, 0) && !PtInRegion(region, w - 1, 0) &&
                    !PtInRegion(region, 0, h - 1) && !PtInRegion(region, w - 1, h - 1), "A window corner remains inside the region.");
                bool[] edges = [PtInRegion(region, w / 2, 0), PtInRegion(region, w / 2, h - 1),
                    PtInRegion(region, 0, h / 2), PtInRegion(region, w - 1, h / 2)];
                Require(edges.All(inside => inside), $"Launcher bounds {w}x{h}, edges T/B/L/R: {string.Join(", ", edges)}");
                Require(window.ClientSize.Equals(window.Size), $"Native nonclient padding remains: {window.ClientSize.Width}x{window.ClientSize.Height} / {w}x{h}, style={ReadWindowStyle(hwnd,-16):X8}, ex={ReadWindowStyle(hwnd,-20):X8}.");
            }
            finally { DeleteObject(region); }
        }

        Require(Elements(surface).Count(element => element.GetType().Name == "EdgeGrip") == 8, "Expected eight resize hit regions.");
        CheckCorners();
        Drag(0, 20, 16);
        await Until(() => !window.Position.Equals(savedPosition), "Header drag didn't move the native window.");
        Require(window.Size.Equals(savedSize), "Move changed the window size.");
        var moved = window.Position;
        Drag(12, 50, 72);
        await Until(() => window.Size is var s && s.Width > savedSize.Width && s.Height > savedSize.Height, "Could not enlarge the native window.");
        CheckCorners();
        var enlarged = window.Size;
        Require(window.Position.Equals(moved), "Bottom-right resize moved the opposite corner.");
        type.GetMethod("FitWindow", InstancePrivate)!.Invoke(launcher, [false]);
        Require(window.Size.Equals(enlarged) && window.Position.Equals(moved), "Refitting results reset a manual resize.");
        await Settle(surface);
        await SavePng(surface, "launcher-resized", nativeClientWindow: hwnd);
        Drag(3, 30, 26);
        await Until(() => window.Size.Width < enlarged.Width && window.Size.Height < enlarged.Height, "Could not shrink from the opposite corner.");
        CheckCorners();
        evidence.Add(new { launcherFrame = true, outlineCorners = 4, resizeZones = 8, moved = true, enlarged.Width, enlarged.Height, manualBoundsKept = true });

        // Return to automatic height for the existing launcher acceptance scenarios.
        type.GetField("manuallySized", InstancePrivate)!.SetValue(launcher, false);
        type.GetField("positioned", InstancePrivate)!.SetValue(launcher, false);
        type.GetMethod("FitWindow", InstancePrivate)!.Invoke(launcher, [false]);
    }

    private static async Task CheckDuplicateSelection(DuplicateView page, string root)
    {
        var list = (ListView)page.FindName("ResultList");
        var copies = (ListView)page.FindName("CopiesList");
        var gallery = (GridView)page.FindName("GalleryStage");
        var listMode = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)page.FindName("ListViewToggle");
        var galleryMode = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)page.FindName("GalleryViewToggle");
        var primary = (Button)page.FindName("PrimaryActionButton");
        var openScope = typeof(DuplicateView).GetMethod("OpenScopeAsync", InstancePrivate)!;

        var fixture = Directory.CreateDirectory(Path.Join(root, "selection-check")).FullName;
        for (int i = 0; i < 3; i++)
        {
            var data = new byte[(120 + i) * 1024];
            new Random(i + 2711).NextBytes(data);
            for (int copy = 0; copy < 3; copy++)
            {
                var folder = Directory.CreateDirectory(Path.Join(fixture, $"folder-{copy}")).FullName;
                File.WriteAllBytes(Path.Join(folder, $"duplicate-{i}.bin"), data);
            }
            if (i == 0)
            {
                var managed = Directory.CreateDirectory(Path.Join(fixture, "node_modules")).FullName;
                File.WriteAllBytes(Path.Join(managed, "protected.bin"), data);
            }
        }
        await (Task)openScope.Invoke(page, [fixture, null, true])!;
        await Until(() => primary.Content as string == "移入回收站" && list.Items.Count == 3, "Action fixture did not finish.");
        await Settle(page);
        var categories = ((StackPanel)page.FindName("CategoryNavList")).Children.OfType<Button>()
            .Select(b => ((Grid)b.Content).Children.OfType<TextBlock>().First().Text.Split(" (")[0]).ToArray();
        Require(categories.SequenceEqual(new[] { "全部重复", "视频", "图片", "压缩与安装包", "大文件", "文档", "其他" }),
            "The duplicate finder did not present all six categories in order.");
        var rows = list.Items.OfType<DuplicateGroupRow>().ToArray();
        Require(rows.All(row => row.CopyCount == 3), "A protected copy made it into the review.");
        var first = (ListViewItem)list.ContainerFromIndex(0);
        list.SelectedItems.Add(rows[0]);
        first.Focus(FocusState.Keyboard);
        Require(await TargetedKeyAsync(0x41, 0x11, () => list.SelectedItems.Count == 3), "Ctrl+A did not select the result page.");
        list.SelectedItems.Remove(rows[2]);
        InvokeButton(galleryMode);
        Require(gallery.SelectedItems.Count == 2, "Changing layout lost the selected groups.");
        InvokeButton(listMode);
        Require(list.SelectedItems.Count == 2, "Round-trip to the list lost selected groups.");

        await Until(() => list.ContainerFromItem(list.SelectedItems[0]) is ListViewItem, "Selected group container is not realized.");
        var activeContainer = (ListViewItem)list.ContainerFromItem(list.SelectedItems[0]);
        activeContainer.Focus(FocusState.Keyboard);
        var groupMenu = await OpenSelectionMenu(page, "复制完整路径");
        Require(groupMenu.Any(item => item.Text == "清理所选 2 组副本…" && item.IsEnabled), "Multi-group action scope was lost.");
        CloseProbeMenu(page);
        await Task.Delay(150);

        // A group selection and a copy selection have different cleanup scopes.
        var copied = copies.Items.OfType<DuplicateCopyRow>().ToArray();
        var priorKeeper = copied.Single(row => row.IsKeeper);
        var wantedKeeper = copied.First(row => !row.IsKeeper);
        copies.ScrollIntoView(wantedKeeper);
        await Until(() => copies.ContainerFromItem(wantedKeeper) is ListViewItem cell &&
            Elements(cell).OfType<Button>().Any(b => ReferenceEquals(b.Tag, wantedKeeper) && b.Visibility == Visibility.Visible),
            "The copy badge was not actionable.");
        Button ActionBadge(DuplicateCopyRow row) => Elements((ListViewItem)copies.ContainerFromItem(row)).OfType<Button>()
            .Single(b => ReferenceEquals(b.Tag, row) && b.Visibility == Visibility.Visible);
        var keeperBadge = ActionBadge(wantedKeeper);
        InvokeButton(keeperBadge);
        Require(wantedKeeper.IsKeeper && !priorKeeper.IsKeeper, "Clicking the copy badge did not change the keeper.");
        await Until(() => ActionBadge(wantedKeeper).Content as string == "★ 保留原件", "The active keeper badge did not appear.");
        InvokeButton(ActionBadge(wantedKeeper));
        Require(copied.All(row => !row.IsKeeper) && wantedKeeper.Owner.Review.RemoveCount == copied.Length,
            "The keeper badge did not allow users to stop keeping the file.");
        await Until(() => ActionBadge(wantedKeeper).Content as string == "副本", "The released keeper did not become a copy.");
        InvokeButton(ActionBadge(wantedKeeper));
        var original = copied.Single(c => c.IsKeeper);
        var other = priorKeeper;
        copies.SelectedItems.Add(original);
        copies.SelectedItems.Add(other);
        Require(!primary.IsEnabled, "The original file can be recycled through a multi-selection.");
        copies.SelectedItems.Remove(original);
        var third = copied.Single(c => c != original && c != other);
        copies.SelectedItems.Add(third);
        copies.ScrollIntoView(third);
        await Until(() => copies.ContainerFromItem(third) is ListViewItem, "Copy item is outside the realized viewport.");
        var copyContainer = (ListViewItem)copies.ContainerFromItem(third);
        copyContainer.Focus(FocusState.Keyboard);
        var copyMenu = await OpenSelectionMenu(page, "将所选副本移入回收站…");
        Require(copyMenu.Any(item => item.Text == "将所选副本移入回收站…" && item.IsEnabled) &&
            copyMenu.Any(item => item.Text == "设为保留原件" && !item.IsEnabled), "Copy menu does not respect the selection.");
        CloseProbeMenu(page);
        await Task.Delay(150);

        InvokeButton(primary);
        var confirmation = await WaitDialog(page);
        Require(((TextBlock)confirmation.Content).Text.Contains("2 份", StringComparison.Ordinal), "Cleanup confirmation did not match the two selected copies.");
        await ConfirmNativeDialog(confirmation);
        await Until(() => File.Exists(original.Path) && !File.Exists(other.Path) && !File.Exists(third.Path) &&
            primary.Content as string != "取消", "Selected copies did not recycle as a batch.");
        Require(Directory.GetFiles(fixture, "duplicate-*.bin", SearchOption.AllDirectories).Length == 7 &&
            File.Exists(Path.Join(fixture, "node_modules", "protected.bin")), "Cleanup changed files outside the selection.");

        evidence.Add(new { copySelection = 2, groupSelection = 2, groupLayoutSwitch = true, safeOriginal = true, protectedFixture = true,
            cleanupConfirmation = true, selectedCopiesRecycled = 2, menuInvokedWithKeyboard = true });
        await Settle(page);
        await SaveWorkspacePhoto("selected-copy-cleanup");

        var wholeGroup = copies.Items.OfType<DuplicateCopyRow>().ToArray();
        Require(wholeGroup.Length == 3, "Expected a remaining group for the entire-group check.");
        copies.ScrollIntoView(wholeGroup[0]);
        await Until(() => copies.ContainerFromItem(wholeGroup[0]) is ListViewItem, "Copy list not realized after recycling.");
        ((ListViewItem)copies.ContainerFromItem(wholeGroup[0])).Focus(FocusState.Keyboard);
        Require(await TargetedKeyAsync(0x41, 0x11, () => copies.SelectedItems.Count == 3), "Ctrl+A did not select all copies.");
        Require(primary.IsEnabled && primary.Content as string == "回收整组…", "Selecting every copy did not expose the explicit group command.");
        InvokeButton(primary);
        var wholeConfirmation = await WaitDialog(page);
        Require(wholeConfirmation.Title as string == "回收整组" &&
            ((TextBlock)wholeConfirmation.Content).Text.Contains("剩余 0 份", StringComparison.Ordinal), "Entire-group confirmation was ambiguous.");
        await SaveWorkspacePhoto("whole-group-confirmation");
        InvokeButton(Elements(wholeConfirmation).OfType<Button>().Single(b => b.Content as string == wholeConfirmation.CloseButtonText));
        var confirming = typeof(DuplicateView).GetField("confirmingRecycle", InstancePrivate)!;
        await Until(() => confirming.GetValue(page) is false, "Could not cancel whole-group recycling.");
        Require(wholeGroup.All(copy => File.Exists(copy.Path)), "Cancel changed the fixture.");
        InvokeButton(primary);
        await ConfirmNativeDialog(await WaitDialog(page));
        await Until(() => list.Items.Count == 1 && wholeGroup.All(copy => !File.Exists(copy.Path)), "The confirmed whole group was not recycled.");
        Require(File.Exists(original.Path) && Directory.GetFiles(fixture, "duplicate-*.bin", SearchOption.AllDirectories).Length == 4 &&
            File.Exists(Path.Join(fixture, "node_modules", "protected.bin")), "Entire-group recycle affected unselected or protected files.");
        evidence.Add(new { sixCategories = true, clickableKeeperBadge = true, keeperCanBeCleared = true, formerKeeperRecycled = true,
            wholeGroupCancel = true, wholeGroupRecycled = wholeGroup.Length });
    }

    private static async Task<MenuFlyoutItem[]> OpenSelectionMenu(FrameworkElement owner, string itemText)
    {
        MenuFlyoutItem[] Items() => VisualTreeHelper.GetOpenPopupsForXamlRoot(owner.XamlRoot)
            .Select(popup => popup.Child).OfType<FrameworkElement>()
            .SelectMany(Elements).OfType<MenuFlyoutItem>().ToArray();
        Require(await TargetedKeyAsync(0x79, 0x10, () => Items().Any(i => i.Text == itemText)) ||
            await TargetedKeyAsync(0x5D, 0, () => Items().Any(i => i.Text == itemText)),
            "Could not open the actual context menu for " + itemText);
        return Items();
    }

    private static void CloseProbeMenu(FrameworkElement owner)
    {
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(owner.XamlRoot))
            if (popup.IsOpen) popup.IsOpen = false;
    }

    private static async Task ConfirmNativeDialog(ContentDialog dialog)
    {
        var root = dialog.XamlRoot;
        var button = Elements(dialog).OfType<Button>().Single(b => b.Content as string == dialog.PrimaryButtonText);
        InvokeButton(button);
        await Until(() => !dialog.IsLoaded || dialog.Visibility != Visibility.Visible ||
            !VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.Child == dialog), "Confirmation didn't close.");
    }
}
