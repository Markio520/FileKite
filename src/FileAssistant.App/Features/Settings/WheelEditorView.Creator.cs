using FileAssistant.Core.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.Settings;

public sealed partial class WheelEditorView
{
    private bool creatorOpen;
    private string customChord = "", customIcon = "key";
    private string? customIconPath;
    private TextBox? customNameBox;
    private Button? recordButton, addCustom;
    private bool recordingAction;
    internal bool IsRecording => recordingAction;

    private FrameworkElement Creator()
    {
        StopRecording();
        var form = new StackPanel
        {
            Spacing = 6, Padding = new(9), CornerRadius = new(9), Background = Ink("WheelTint")
        };
        var name = new TextBox { PlaceholderText = T("快捷键名称", "Shortcut name"), Text = customNameBox?.Text ?? "", MinHeight = 28, FontSize = 12 };
        SetAccessibleName(name, name.PlaceholderText, "Settings.Wheel.CustomName");
        customNameBox = name;
        form.Children.Add(name);
        recordButton = Button(RecordCaption(), (s, _) =>
        {
            if (recordingAction) { StopRecording(); return; }
            StopRecording();
            var button = (Button)s;
            button.Focus(FocusState.Programmatic);
            App.SetShortcutRecording(true);
            recordingAction = true;
            button.Content = T("按下组合键 · Esc 取消", "Press a shortcut · Esc to cancel");
        });
        recordButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        SetAccessibleName(recordButton, T("录制按键", "Record shortcut"), "Settings.Wheel.Record");
        recordButton.LostFocus += (_, _) => StopRecording();
        form.Children.Add(recordButton);

        var icons = new SettingsFlowPanel { Gap = 3 };
        foreach (string key in WheelCatalog.IconKeys)
        {
            var icon = Button("", (_, _) => { customIcon = key; customIconPath = null; BuildLibrary(); }, customIconPath == null && customIcon == key);
            icon.Width = icon.Height = 27; icon.Padding = new(4);
            icon.Content = ActionIcon(new WheelAction("", Icon: key), 15);
            SetAccessibleName(icon, IconName(key), "Settings.Wheel.Icon." + key);
            ToolTipService.SetToolTip(icon, IconName(key)); icons.Children.Add(icon);
        }
        form.Children.Add(icons);
        var upload = Button(T("上传 PNG / ICO", "Upload PNG / ICO"), ImportIcon_Click);
        if (customIconPath != null)
        {
            var preview = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            preview.Children.Add(ActionIcon(new("", IconPath: customIconPath), 18));
            preview.Children.Add(Text(T("更换本地图标", "Change local icon"), 12));
            upload.Content = preview;
        }
        SetAccessibleName(upload, T("上传本地图标", "Upload local icon"), "Settings.Wheel.UploadIcon");
        form.Children.Add(upload);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(Button(T("取消","Cancel"), (_, _) => { ResetCreator(); BuildLibrary(); }));
        addCustom = Button(T("添加动作", "Add action"), async (_, _) =>
        {
            if (!ShortcutChord.TryParse(customChord, out _)) return;
            string label = string.IsNullOrWhiteSpace(customNameBox?.Text) ? customChord : customNameBox.Text.Trim();
            var action = new WheelAction("key-" + Guid.NewGuid().ToString("N"), label, customChord, customIcon, customIconPath);
            ResetCreator();
            await save(w => w with { CustomActions = [action, .. w.CustomActions] });
        }, true);
        SetAccessibleName(addCustom, T("添加动作","Add action"), "Settings.Wheel.AddCustom");
        addCustom.IsEnabled = customChord.Length > 0; buttons.Children.Add(addCustom);
        form.Children.Add(buttons);
        return form;
    }

    private static string IconName(string key) => key switch
    {
        "key" => T("按键","Key"), "bolt" => T("闪电","Lightning"), "star" => T("星标","Star"),
        "shot" => T("截图","Screenshot"), "clip" => T("剪贴板","Clipboard"), "desk" => T("桌面","Desktop"),
        "term" => T("终端","Terminal"), "mute" => T("静音","Mute"), "lock" => T("锁","Lock"),
        "play" => T("播放","Play"), "pin" => T("固定","Pin"), "globe" => T("地球","Globe"),
        "folder" => T("文件夹","Folder"), "file" => T("文件","File"), "app" => T("软件","App"), _ => T("搜索","Search")
    };

    private string RecordCaption() => customChord.Length == 0 ? T("点击录制按键", "Click to record") : customChord;

    internal void StopRecording()
    {
        if (!recordingAction) return;
        recordingAction = false;
        App.SetShortcutRecording(false);
        if (recordButton != null) recordButton.Content = RecordCaption();
    }

    internal void RecordKey(KeyRoutedEventArgs args)
    {
        args.Handled = true;
        if (args.Key == VirtualKey.Escape) { StopRecording(); return; }
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
        var parts = new List<string>(5);
        if (Down(VirtualKey.Control)) parts.Add("Ctrl");
        if (Down(VirtualKey.Menu)) parts.Add("Alt");
        if (Down(VirtualKey.Shift)) parts.Add("Shift");
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) parts.Add("Win");
        if (ShortcutChord.KeyName((uint)args.OriginalKey) is not {} key)
        {
            if (recordingAction && recordButton != null && parts.Count > 0)
                recordButton.Content = string.Join(" + ", parts) + " + …";
            return;
        }
        parts.Add(key);
        string chord = string.Join('+', parts);
        if (ShortcutChord.TryParse(chord, out _)) customChord = chord;
        StopRecording();
        if (addCustom != null) addCustom.IsEnabled = customChord.Length > 0;
    }

    private void ResetCreator()
    {
        StopRecording();
        creatorOpen = false;
        customNameBox = null; customChord = "";
        customIcon = "key"; customIconPath = null;
        recordButton = addCustom = null;
    }

    private async void ImportIcon_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add(".png"); picker.FileTypeFilter.Add(".ico");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            var chosen = await picker.PickSingleFileAsync();
            if (chosen == null || !attached || !creatorOpen) return;
            customIconPath = await App.ImportWheelIconAsync(chosen.Path);
            if (attached && creatorOpen) BuildLibrary();
        }
        catch (Exception error) { Status(T("无法导入图标", "Could not import icon") + " · " + error.Message); }
    }
}

