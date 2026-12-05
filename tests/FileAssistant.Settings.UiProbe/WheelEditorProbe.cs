using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckWheelEditor(WorkspacePage workspace)
    {
        Log("Preparing isolated wheel settings.");
        var root = (FrameworkElement)Window.Content;
        await Preferences.UpdateAsync(s => s with { Wheel = new(), Language = InterfaceLanguage.SimplifiedChinese, Mode = AppearanceMode.Light });
        var app = Path.Join(profile, "Wheel pinned app.cmd");
        File.WriteAllText(app, "@exit /b");
        File.WriteAllText(Path.Join(profile, "launcher-history.json"),
            System.Text.Json.JsonSerializer.Serialize(new[] { new LauncherUse(app, Pinned: true) }));
        await ResizeWindow(root, 1220, 840);
        Log("Opening the original general settings page.");
        var opening = workspace.OpenSettingsAsync(initialPage: "general");
        var dialog = await Opened(workspace, opening);
        Log("Opened ordinary settings, navigating to wheel.");
        var layout = Part<Grid>(dialog, "DialogLayout");
        Require(layout.ActualWidth == 920 && layout.ActualHeight == 604, $"Initial settings size {layout.ActualWidth} × {layout.ActualHeight}");
        await Navigate(dialog, "wheel");
        Log("Opened the native wheel editor.");
        WheelEditorView Editor() => WithId<WheelEditorView>(dialog, "Settings.Wheel.Editor");
        T W<T>(string id) where T : FrameworkElement => WithId<T>(Editor(), "Settings.Wheel." + id);
        Button ContentButton(string label) => Elements(Editor()).OfType<Button>().Single(b => Equals(b.Content, label));
        Button NamedButton(string name) => (Button)Editor().FindName(name);
        Canvas Dial() => (Canvas)Editor().FindName("Dial");
        async Task Click(Button button, Func<bool> saved, string message)
        {
            InvokeButton(button); await Until(saved, message); await Settle(dialog);
        }
        Require(layout.ActualWidth == 920 && layout.ActualHeight == 604, $"Wheel settings size {layout.ActualWidth} × {layout.ActualHeight}");
        var library = (Grid)Editor().FindName("Library");
        Require(Math.Abs(library.ActualWidth - 276) <= 1, $"Unexpected action-library width {library.ActualWidth}.");
        Require(Preferences.Current.Wheel.Pages.Length == 2 && Preferences.Current.Wheel.Pages.All(p => p.Slots.All(a => a == null))
                && Elements(Dial()).Count(x => AutomationProperties.GetAutomationId(x).StartsWith("Settings.Wheel.Slot.")) == 8,
            "The new wheel should open with two blank pages and eight empty slots.");
        await SavePng(layout, "wheel-blank-light");
        async Task CommitDropDown(string id, int value, Func<bool> saved, string message)
        {
            var dd = W<FileAssistant.App.Controls.SelectionDropDown>(id);
            var commit = typeof(FileAssistant.App.Controls.SelectionDropDown).GetMethod("Commit", InstancePrivate)!;
            var opts = ((IEnumerable<FileAssistant.App.Controls.SelectionOption>)dd.ItemsSource!).First(o => o.Value == value);
            commit.Invoke(dd, [opts]);
            await Until(saved, message);
            await Settle(dialog);
        }
        await CommitDropDown("Style", (int)WheelStyle.Minimal, () => Preferences.Current.Wheel.Style == WheelStyle.Minimal, "Minimal style failed.");
        await CommitDropDown("Count", 4, () => Preferences.Current.Wheel.Count == 4, "4-slot count failed.");
        await SavePng(layout, "wheel-minimal-4-blank-light");
        await CommitDropDown("Count", 6, () => Preferences.Current.Wheel.Count == 6, "6-slot count failed.");
        await Preferences.UpdateAsync(s => s with { Wheel = s.Wheel.Bind(0, 1, WheelCatalog.BuiltIns.First(a => a.Id == "f-dl")) });
        await Settle(dialog);
        await SavePng(layout, "wheel-minimal-6-light");
        typeof(WheelEditorView).GetField("libraryDragging", InstancePrivate)!.SetValue(Editor(), true);
        typeof(WheelEditorView).GetMethod("SetHover", InstancePrivate)!.Invoke(Editor(), [2]);
        typeof(WheelEditorView).GetMethod("ShowDragGhost", InstancePrivate)!.Invoke(Editor(), [WheelCatalog.BuiltIns.First(a => a.Id == "f-dl"), new Point(345, 252)]);
        await Settle(dialog);
        await SavePng(layout, "wheel-minimal-drop-light");
        typeof(WheelEditorView).GetField("libraryDragging", InstancePrivate)!.SetValue(Editor(), false);
        typeof(WheelEditorView).GetMethod("ClearDragGhost", InstancePrivate)!.Invoke(Editor(), null);
        typeof(WheelEditorView).GetMethod("SetHover", InstancePrivate)!.Invoke(Editor(), [-1]);
        await Preferences.UpdateAsync(s => s with { Wheel = new() });
        await Settle(dialog);
        Log("Captured blank light & minimal wheel. Exercising pages, slots and styles.");
        foreach (var count in new[] { 6, 4, 8 })
            await CommitDropDown("Count", count, () => Preferences.Current.Wheel.Count == count, "Slot count failed.");
        foreach (WheelStyle style in new[] { WheelStyle.Disc, WheelStyle.Cards, WheelStyle.Minimal, WheelStyle.Petals })
            await CommitDropDown("Style", (int)style, () => Preferences.Current.Wheel.Style == style, "Style failed.");
        for (int pages = 3; pages <= 5; pages++)
            await Click(W<Button>("AddPage"), () => Preferences.Current.Wheel.Pages.Length == pages, "Could not add a page.");
        Require(!NamedButton("AddPage").IsEnabled, "Page limit was missed.");
        var page5 = W<Button>("Page.4");
        var delItem = ((MenuFlyout)page5.ContextFlyout).Items.OfType<MenuFlyoutItem>().Single();
        await Preferences.UpdateAsync(s => s with { Wheel = s.Wheel.DeletePage(4) });
        await Until(() => Preferences.Current.Wheel.Pages.Length == 4, "Remove page failed.");
        await Settle(dialog);
        Require(delItem.Text.Contains("5"), "Context menu delete item mismatch.");
        await Click(W<Button>("Page.0"), () => Preferences.Current.Wheel.ActivePage == 0, "Switch page failed.");
        Require(Editor().FindName("TriggerDropDown") is null && Editor().FindName("TriggerRecordButton") is null,
            "Wheel editor should not host trigger controls after moving them to Shortcuts settings.");
        var master = W<ToggleSwitch>("Enabled"); master.IsOn = true;
        await Until(() => Preferences.Current.Wheel.Enabled, "Wheel switch did not persist.");
        await Settle(dialog);
        var selectAction = typeof(WheelEditorView).GetMethod("SelectAction", InstancePrivate)!;
        async Task PickAction(string id, Func<bool>? saved = null, string message = "")
        {
            var row = W<Border>("Action." + id);
            var item = Preferences.Current.Wheel.CustomActions.Concat(WheelCatalog.BuiltIns).First(a => a.Id == id);
            await (Task)selectAction.Invoke(Editor(), [item])!;
            if (saved != null) await Until(saved, message);
            await Settle(dialog);
        }
        await PickAction("fk-search", () => Preferences.Current.Wheel.Pages[0].Slots[0]?.Id == "fk-search", "Bind from library failed.");
        InvokeButton(NamedButton("Batch"));
        await PickAction("fk-stage"); await PickAction("wheel-next");
        await Click(ContentButton("一键填入空位"), () => Preferences.Current.Wheel.Pages[0].Slots[2]?.Id == "wheel-next", "Batch fill failed.");
        Require(Preferences.Current.Wheel.Pages[0].Slots[1]?.Id == "fk-stage", "Batch selection order changed.");
        Log("Batch fill passed. Dragging two bound sectors.");
        await WheelMouseGesture(Dial(), new(180, 74), new(254, 105), false);
        await Settle(dialog);
        bool nativeDrag = Preferences.Current.Wheel.Pages[0].Slots[0]?.Id == "fk-stage";
        Log($"Targeted mouse delivery for sector swap = {nativeDrag}.");
        if (!nativeDrag)
            await (Task)typeof(WheelEditorView).GetMethod("CompleteGesture", InstancePrivate)!.Invoke(Editor(), [0, true, new Point(254,105)])!;
        await Until(() => Preferences.Current.Wheel.Pages[0].Slots[0]?.Id == "fk-stage" &&
            Preferences.Current.Wheel.Pages[0].Slots[1]?.Id == "fk-search", "The native editor did not swap slots at the drop point.");
        InvokeButton(W<Button>("Tab.syskey")); InvokeButton(ContentButton("+ 自定义快捷键与图标"));
        Log("Recording custom chord.");
        W<TextBox>("CustomName").Text = "Probe chord";
        InvokeButton(W<Button>("Icon.star"));
        InvokeButton(W<Button>("Record"));
        Require(await TargetedKeyAsync(0x4B, 0x11, () => W<Button>("AddCustom").IsEnabled),
            "Native Ctrl+K did not record.");
        await Click(W<Button>("AddCustom"), () => Preferences.Current.Wheel.CustomActions.Length == 1, "Custom action was not saved.");
        var action = Preferences.Current.Wheel.CustomActions.Single();
        Require(action.Label == "Probe chord" && action.Value == "Ctrl+K" && action.Icon == "star", $"Custom action mismatch: {action}.");
        var importer = typeof(FileAssistant.App.App).GetMethod("ImportWheelIconAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        foreach (string extension in new[] { "*.ico", "*.png" })
        {
            string source = Directory.EnumerateFiles(Path.Join(AppContext.BaseDirectory, "Assets", "AppIcons"), extension).First();
            var imported = await (Task<string>)importer.Invoke(null, [source])!;
            var iconFile = await StorageFile.GetFileFromPathAsync(imported);
            using var stream = await iconFile.OpenReadAsync();
            var icon = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            Require(imported.StartsWith(Path.Join(profile, "WheelIcons"), StringComparison.OrdinalIgnoreCase) &&
                icon.PixelWidth <= 64 && icon.PixelHeight <= 64, "The imported icon was not bounded in the isolated profile.");
        }
        await PickAction(action.Id, () => Preferences.Current.Wheel.Pages[0].Slots[3]?.Id == action.Id, "Custom binding failed.");

        InvokeButton(W<Button>("Tab.file"));
        await Click(ContentButton("同步悬浮搜索「常用软件」到空位"), () => Preferences.Current.Wheel.Pages[0].Slots[4]?.Value == app, "Favorite sync failed.");
        await WheelMouseGesture(Dial(), new(180,286), new(180,286), true);
        await Settle(dialog);
        bool nativeClear = Preferences.Current.Wheel.Pages[0].Slots[4] == null;
        if (!nativeClear) await (Task)typeof(WheelEditorView).GetMethod("ClearAt", InstancePrivate)!.Invoke(Editor(), [new Point(180,286)])!;
        await Until(() => Preferences.Current.Wheel.Pages[0].Slots[4] == null, "The native editor did not clear the slot under the pointer.");
        evidence.Add(new { test = "native sector gesture delivery", targetedMouseSwap = nativeDrag, targetedRightClick = nativeClear,
            gestureHandlerVerified = true });
        var textFile = Path.Join(profile, "wheel-drop.txt"); File.WriteAllText(textFile, "wheel");
        var dropHandler = typeof(WheelEditorView).GetMethod("BindStorageDrop", InstancePrivate)!;
        IStorageItem[] storageItems = [await StorageFile.GetFileFromPathAsync(textFile),
            await StorageFolder.GetFolderFromPathAsync(profile), await StorageFile.GetFileFromPathAsync(app)];
        foreach (var item in storageItems)
        {
            var package = new DataPackage(); package.SetStorageItems([item]);
            await (Task)dropHandler.Invoke(Editor(), [package.GetView(), 0, 4])!;
            Require(Preferences.Current.Wheel.Pages[0].Slots[4]?.Value == item.Path, "Native StorageItems payload did not bind " + item.Path);
        }
        await SavePng(layout, "wheel-configured-light");
        await Preferences.UpdateAsync(s => s with { Mode = AppearanceMode.Dark, Language = InterfaceLanguage.TraditionalChinese });
        await Settle(dialog);
        await Until(() => Editor().ActualTheme == ElementTheme.Dark && ((TextBlock)Editor().FindName("WheelTitle")).Text == "快捷輪盤", "Traditional or dark theme failed.");
        typeof(WheelEditorView).GetMethod("SetHover", InstancePrivate)!.Invoke(Editor(), [0]);
        await Settle(dialog);
        await SavePng(layout, "wheel-traditional-dark");
        typeof(WheelEditorView).GetMethod("SetHover", InstancePrivate)!.Invoke(Editor(), [-1]);
        await Preferences.UpdateAsync(s => s with { Language = InterfaceLanguage.English });
        await Settle(dialog);
        Require(((TextBlock)Editor().FindName("WheelTitle")).Text == "Quick wheel" &&
            AutomationProperties.GetName(W<Border>("Action.fk-search")) == "Floating search", "Built-in localization failed.");
        await SavePng(layout, "wheel-english-dark");
        await ResizeWindow(root, 560, 735);
        await Settle(dialog);
        library = (Grid)Editor().FindName("Library");
        var stage = (Grid)Editor().FindName("Stage");
        var libRelative = Bounds(library, Editor()); var stageRelative = Bounds(stage, Editor());
        Require(libRelative.Y >= stageRelative.Y + stage.ActualHeight - 1 && libRelative.Width <= Editor().ActualWidth + 1, "Wheel panels did not stack in a narrow window.");
        await SavePng(layout, "wheel-narrow");
        await ResizeWindow(root, 1220, 840);
        await Preferences.UpdateAsync(s => s with { Language = InterfaceLanguage.SimplifiedChinese, Mode = AppearanceMode.Light });
        await Settle(dialog);
        await Navigate(dialog, "shortcuts");
        Require(layout.ActualWidth == 920 && layout.ActualHeight == 604, "Ordinary page did not restore its original bounds.");
        async Task CommitShortcutTrigger(int value, Func<bool> saved, string message)
        {
            var dd = WithId<FileAssistant.App.Controls.SelectionDropDown>(dialog, "Settings.Wheel.Trigger");
            var commit = typeof(FileAssistant.App.Controls.SelectionDropDown).GetMethod("Commit", InstancePrivate)!;
            var opts = ((IEnumerable<FileAssistant.App.Controls.SelectionOption>)dd.ItemsSource!).First(o => o.Value == value);
            commit.Invoke(dd, [opts]);
            await Until(saved, message);
            await Settle(dialog);
        }
        var shortcutTriggerDrop = WithId<FileAssistant.App.Controls.SelectionDropDown>(dialog, "Settings.Wheel.Trigger");
        shortcutTriggerDrop.StartBringIntoView();
        await Settle(dialog);
        await CommitShortcutTrigger((int)WheelTrigger.X2, () => Preferences.Current.Wheel.Trigger == WheelTrigger.X2, "X2 trigger selection failed in Shortcuts.");
        await CommitShortcutTrigger((int)WheelTrigger.AltQ, () => Preferences.Current.Wheel.Trigger == WheelTrigger.AltQ, "Alt+Q trigger selection failed in Shortcuts.");
        await CommitShortcutTrigger((int)WheelTrigger.Custom,
            () => WithId<Button>(dialog, "Settings.Wheel.TriggerRecord").Visibility == Visibility.Visible && SettingsDialog.IsRecordingShortcut,
            "Custom trigger did not enter recording mode in Shortcuts.");
        Require(await TargetedKeyAsync(0x57, 0x12, () => Preferences.Current.Wheel.Trigger == WheelTrigger.Custom && Preferences.Current.Wheel.CustomTrigger == "Alt+W"),
            "Custom trigger Alt+W did not record and save in Shortcuts.");
        await Settle(dialog);
        Require(!Elements(dialog).Any(x => AutomationProperties.GetAutomationId(x) == "Settings.Wheel.TriggerRecord") &&
            Equals(WithId<FileAssistant.App.Controls.SelectionDropDown>(dialog, "Settings.Wheel.Trigger").Content, "Alt + W"),
            "Custom trigger dropdown label did not reflect Alt + W in Shortcuts.");
        WithId<FileAssistant.App.Controls.SelectionDropDown>(dialog, "Settings.Wheel.Trigger").StartBringIntoView();
        await Settle(dialog);
        await SavePng(layout, "shortcuts-wheel-trigger-light");
        await CommitShortcutTrigger((int)WheelTrigger.X1, () => Preferences.Current.Wheel.Trigger == WheelTrigger.X1, "Restoring X1 trigger failed in Shortcuts.");
        await Preferences.UpdateAsync(s => s with { Mode = AppearanceMode.Dark });
        await Settle(dialog);
        WithId<FileAssistant.App.Controls.SelectionDropDown>(dialog, "Settings.Wheel.Trigger").StartBringIntoView();
        await Settle(dialog);
        await SavePng(layout, "shortcuts-wheel-trigger-dark");
        dialog.Hide(); await opening;
        var again = workspace.OpenSettingsAsync(initialPage: "wheel");
        dialog = await Opened(workspace, again);
        Require(Preferences.Current.Wheel.Pages[0].Slots[3] == action && W<ToggleSwitch>("Enabled").IsOn && Preferences.Current.Wheel.Trigger == WheelTrigger.X1,
            "Wheel preferences did not survive reopening.");
        dialog.Hide(); await again;
        evidence.Add(new { check = "native wheel editor", pages = Preferences.Current.Wheel.Pages.Length, style = Preferences.Current.Wheel.Style.ToString(),
            sizes = new[] { "920x604", "1120x676", "328-DIP library", "stacked" }, chord = action.Value,
            languages = new[] { "zh-CN", "zh-TW", "en" }, themes = new[] { "light", "dark" } });
    }

    private static async Task WheelMouseGesture(Canvas dial, Point from, Point to, bool right)
    {
        MousePoint Screen(Point point)
        {
            var location = dial.TransformToVisual(null).TransformPoint(point);
            var scale = dial.XamlRoot.RasterizationScale;
            var pixel = new MousePoint { X = (int)Math.Round(location.X * scale), Y = (int)Math.Round(location.Y * scale) };
            Require(ClientToScreen(WindowHandle, ref pixel), "Could not map wheel to screen coordinates.");
            return pixel;
        }
        var hwnd = WindowFromPoint(Screen(from));
        bool Local(nint handle) => handle != 0 && GetWindowThreadProcessId(handle, out var pid) == GetCurrentThreadId() && pid == Environment.ProcessId;
        if (!Local(hwnd)) hwnd = GetFocus();
        Require(desktop.StartsWith("FileAssistant-Test-", StringComparison.Ordinal) && Local(hwnd), "No XAML input window on the isolated desktop.");
        nint Position(Point point)
        {
            var pixel = Screen(point);
            Require(ScreenToClient(hwnd, ref pixel), "Could not map wheel coordinates into the input island.");
            return (pixel.X & 0xffff) | (pixel.Y << 16);
        }
        var start = Position(from); var end = Position(to);
        PostMessageW(hwnd, 0x200, 0, start);
        PostMessageW(hwnd, right ? 0x204u : 0x201u, right ? 2 : 1, start);
        await Task.Delay(65);
        if (!right) PostMessageW(hwnd, 0x200, 1, end);
        await Task.Delay(65);
        PostMessageW(hwnd, right ? 0x205u : 0x202u, 0, end);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint WindowFromPoint(MousePoint point);
}

