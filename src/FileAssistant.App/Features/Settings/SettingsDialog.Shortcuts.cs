using FileAssistant.App.Controls;
using FileAssistant.Core.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    private ShortcutAction? recording;
    private bool recordingWheelTrigger;
    private bool wheelTriggerRecordArmed;
    private Button? recorder;
    private SelectionDropDown? wheelTriggerDropDown;
    private Button? wheelTriggerRecordButton;
    private Action? showRecordedChord;

    private void BuildShortcuts()
    {
        AddSection("免打扰与场景暂停", "Do not disturb and scene pauses", "全屏 游戏 演示 排除名单 进程 免打扰 暂停 fullscreen game presentation exclusions pause",
            BuildShortcutFocus);
        AddSection("全局唤起热键", "Global shortcuts", "快捷键 键帽 录制 唤醒 呼出 托盘 快捷轮盘 轮盘 触发 触发键 侧键 X1 X2 中键 Alt+Q drop keyboard shortcut hotkey register wheel radial trigger mouse Alt+Space Ctrl+Shift+F",
            cards =>
        {
            ShortcutRow(cards, ShortcutAction.ToggleWindow, T("呼出 / 隐藏主窗口", "Show or hide the main window"),
                T("驻留系统托盘时，在任意界面唤起或收起工作区", "Bring the workspace forward or hide it from anywhere while it is in the tray."));
            ShortcutRow(cards, ShortcutAction.GlobalSearch, T("全局悬浮搜索", "Open floating search"),
                T("在任意界面搜索并打开文件或应用", "Search and open files or apps from anywhere."));
            WheelTriggerRow(cards);
            ChoiceRow(cards, T("悬浮搜索默认筛选", "Default floating search filter"), s => s.LauncherDefault, (s, v) => s with { LauncherDefault = v },
                Enum.GetValues<Core.Features.Launcher.LauncherFilter>().Select(v => (v, T(FloatingSearch.LauncherWindow.FilterLabel(v), v.ToString()))).ToArray());
            ChoiceRow(cards, T("将外部文件拖入托盘图标时默认送入", "When dropping files on the tray icon"), s => s.DropTarget,
                (s, v) => s with { DropTarget = v },
            [
                (DropDestination.Staging, T("文件暂存区（并唤起窗口）", "Staging area and show window")),
                (DropDestination.CurrentModule, T("当前停留的功能模块", "Current workspace module")),
                (DropDestination.SilentStaging, T("静默收入暂存区", "Add to staging silently"))
            ]);
        }, () => ActionButton(T("恢复默认", "Restore defaults"), async () =>
        {
            EndRecording();
            SetShortcutResult(await App.ResetShortcutsAsync());
        }));
        AddSection("工作区内部快捷键", "Workspace shortcuts", "录制 键盘 快捷键 QuickLook Space Alt+C Ctrl+F F5 Ctrl+,",
            cards =>
        {
            ShortcutRow(cards, ShortcutAction.QuickLook, T("快速预览选中文件 (QuickLook)", "Quick Look for the selected file"));
            ShortcutRow(cards, ShortcutAction.Compare, T("图片转换压缩前后画质对比", "Compare image quality before and after conversion"));
            ShortcutRow(cards, ShortcutAction.Filter, T("聚焦当前页面筛选搜索框", "Focus the current page’s filter box"));
            ShortcutRow(cards, ShortcutAction.Refresh, T("刷新当前目录或检索列表", "Refresh the current folder or search results"));
            ShortcutRow(cards, ShortcutAction.Settings, T("打开设置窗口", "Open settings"));
        });
    }

    private static string FormatWheelChord(string chord) =>
        string.Join(" + ", chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private void WheelTriggerRow(StackPanel cards)
    {
        var title = T("呼出快捷轮盘", "Open quick wheel");
        var description = T("在任意界面按住鼠标侧键、中键或组合键呼出快捷轮盘", "Hold a mouse button or shortcut anywhere to open the quick wheel.");
        var dropdown = new SelectionDropDown
        {
            Style = LocalStyle("SettingDropDownStyle"),
            MinWidth = 0,
            Width = 212,
            FontSize = 12.5
        };
        NameControl(dropdown, T("呼出快捷轮盘触发键", "Quick wheel trigger"), "Settings.Wheel.Trigger");

        var recordBtn = new Button
        {
            Style = LocalStyle("SettingButton"),
            Width = 212,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        NameControl(recordBtn, T("录制轮盘呼出按键", "Record wheel trigger"), "Settings.Wheel.TriggerRecord");

        var controlHost = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        controlHost.Children.Add(dropdown);
        controlHost.Children.Add(recordBtn);

        var warning = Label("", "SettingWarning");
        var left = new StackPanel { Spacing = 2 };
        left.Children.Add(Texts(title, description));
        left.Children.Add(warning);
        cards.Children.Add(Card(Pair(left, controlHost, 383), 56));

        void Refresh(AppSettings s)
        {
            var wheel = s.Wheel;
            if (!recordingWheelTrigger)
            {
                string customLabel = FormatWheelChord(wheel.EffectiveKeyboardTrigger);
                dropdown.ItemsSource = new SelectionOption[]
                {
                    new((int)WheelTrigger.X1, T("鼠标侧键 X1", "Mouse X1")),
                    new((int)WheelTrigger.X2, T("鼠标侧键 X2", "Mouse X2")),
                    new((int)WheelTrigger.Middle, T("鼠标中键", "Middle mouse")),
                    new((int)WheelTrigger.AltQ, "Alt + Q"),
                    new((int)WheelTrigger.Custom,
                        wheel.Trigger == WheelTrigger.Custom
                            ? T("自定义快捷键…", "Custom shortcut…") + " (" + customLabel + ")"
                            : T("自定义快捷键…", "Custom shortcut…"),
                        customLabel)
                };
                dropdown.SelectedValue = (int)wheel.Trigger;
                recordBtn.Visibility = Visibility.Collapsed;
                dropdown.Visibility = Visibility.Visible;
            }
            bool unavailable = wheel.Enabled && App.WheelRegistrationError != 0;
            warning.Visibility = Visible(unavailable);
            warning.Text = unavailable ? T("此触发键未注册 · 请更换为其他按键", "This trigger is unavailable · Choose another trigger") : "";
        }

        Bind(Refresh);

        dropdown.SelectionCommitted += async (_, _) =>
        {
            if (applying) return;
            var trigger = (WheelTrigger)dropdown.SelectedValue;
            if (trigger == WheelTrigger.Custom)
            {
                BeginWheelTriggerRecording(dropdown, recordBtn, () => Refresh(App.Preferences.Current));
                return;
            }
            EndRecording();
            if (trigger != App.Preferences.Current.Wheel.Trigger)
                await Save(s => s with { Wheel = s.Wheel with { Trigger = trigger } });
            if (opened) Rebind();
        };

        recordBtn.Click += (_, _) =>
        {
            if (recordingWheelTrigger && ReferenceEquals(wheelTriggerRecordButton, recordBtn)) EndRecording();
        };

        recordBtn.LostFocus += (_, _) =>
        {
            if (recordingWheelTrigger && wheelTriggerRecordArmed && ReferenceEquals(wheelTriggerRecordButton, recordBtn)) EndRecording();
        };

        recordBtn.PointerPressed += async (_, e) =>
        {
            if (!recordingWheelTrigger || !ReferenceEquals(wheelTriggerRecordButton, recordBtn)) return;
            var props = e.GetCurrentPoint(recordBtn).Properties;
            WheelTrigger? mouseTrigger = props.IsMiddleButtonPressed ? WheelTrigger.Middle
                : props.IsXButton1Pressed ? WheelTrigger.X1
                : props.IsXButton2Pressed ? WheelTrigger.X2
                : null;
            if (mouseTrigger is not { } pickedTrigger) return;
            e.Handled = true;
            EndRecording();
            await Save(s => s with { Wheel = s.Wheel with { Trigger = pickedTrigger } });
            if (opened) Rebind();
        };
    }

    private void BeginWheelTriggerRecording(SelectionDropDown dropdown, Button recordBtn, Action restore)
    {
        EndRecording();
        recordingWheelTrigger = true;
        wheelTriggerRecordArmed = false;
        wheelTriggerDropDown = dropdown;
        wheelTriggerRecordButton = recordBtn;
        showRecordedChord = restore;
        App.SetShortcutRecording(true);
        IsRecordingShortcut = true;
        var prompt = T("按下按键或鼠标键… (Esc)", "Press keys or mouse… (Esc)");
        dropdown.Visibility = Visibility.Collapsed;
        recordBtn.Visibility = Visibility.Visible;
        recordBtn.Content = prompt;
        NameControl(recordBtn, prompt, "Settings.Wheel.TriggerRecord");
        recordBtn.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!recordingWheelTrigger || !opened || !ReferenceEquals(wheelTriggerRecordButton, recordBtn)) return;
            recordBtn.Focus(FocusState.Programmatic);
            wheelTriggerRecordArmed = true;
        });
    }

    private void ShortcutRow(StackPanel cards, ShortcutAction action, string title, string? description = null)
    {
        var control = new Button { Style = LocalStyle("SettingBareButton"), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetAutomationId(control, "Settings.Shortcut." + action);
        var warning = Label("", "SettingWarning");
        var left = new StackPanel { Spacing = 2 };
        left.Children.Add(Texts(title, description)); left.Children.Add(warning);
        cards.Children.Add(Card(Pair(left, control, 345), description is null ? 48 : 56));
        string previous = "";
        void Refresh()
        {
            if (recording == action) return;
            string chord = App.Preferences.Current.Shortcuts.Get(action);
            if (control.Content is not SettingsFlowPanel || chord != previous)
            {
                control.Content = Keycaps(chord);
                previous = chord;
                NameControl(control, title + " · " + chord + " · " + T("录制快捷键", "Record shortcut"));
            }
            bool occupied = App.ShortcutWarnings.TryGetValue(action, out var reason);
            warning.Visibility = Visible(occupied);
            warning.Text = occupied ? T("此热键未注册", "This shortcut is unavailable") + " · " + reason : "";
        }
        Bind(_ => Refresh());
        control.Click += (_, _) =>
        {
            EndRecording();
            recording = action; recorder = control; showRecordedChord = Refresh;
            App.SetShortcutRecording(true);
            IsRecordingShortcut = true;
            var prompt = T("请按下新组合键…（Esc 取消）", "Press the new keys… (Esc cancels)");
            control.Content = Label(prompt, "SettingCaption");
            NameControl(control, prompt);
            control.Focus(FocusState.Programmatic);
        };
        control.LostFocus += (_, _) => { if (ReferenceEquals(recorder, control)) EndRecording(); };
    }

    private SettingsFlowPanel Keycaps(string chord)
    {
        var keys = Flow(4);
        foreach (var part in chord.Split('+'))
        {
            if (keys.Children.Count > 0) keys.Children.Add(Label("+", "SettingCaption"));
            var text = Label(part);
            text.FontSize = 11.5; text.FontWeight = FontWeights.SemiBold; text.TextAlignment = TextAlignment.Center;
            keys.Children.Add(new Border
            {
                Child = text, MinWidth = 24, MinHeight = 23, Padding = new(6, 1, 6, 2), CornerRadius = new(4),
                Style = LocalStyle("SettingKeycap"), BorderThickness = new(1, 1, 1, 2)
            });
        }
        return keys;
    }

    private void EndRecording()
    {
        if (recording is null && !recordingWheelTrigger) return;
        bool wasWheelTrigger = recordingWheelTrigger;
        var triggerDrop = wheelTriggerDropDown;
        var triggerBtn = wheelTriggerRecordButton;
        recording = null;
        recordingWheelTrigger = false;
        wheelTriggerRecordArmed = false;
        recorder = null;
        wheelTriggerDropDown = null;
        wheelTriggerRecordButton = null;
        IsRecordingShortcut = false;
        App.SetShortcutRecording(false);
        if (wasWheelTrigger)
        {
            if (triggerBtn is not null) triggerBtn.Visibility = Visibility.Collapsed;
            if (triggerDrop is not null) triggerDrop.Visibility = Visibility.Visible;
        }
        var restore = showRecordedChord;
        showRecordedChord = null;
        if (restore is not null)
        {
            var prev = applying;
            applying = true;
            try { restore(); }
            finally { applying = prev; }
        }
    }

    private async void HandleShortcutKey(KeyRoutedEventArgs args)
    {
        if (!recordingWheelTrigger && recording is null) return;
        args.Handled = true;
        if (args.Key == VirtualKey.Escape) { EndRecording(); return; }
        var parts = new List<string>(5);
        if (Down(VirtualKey.Control)) parts.Add("Ctrl");
        if (Down(VirtualKey.Menu)) parts.Add("Alt");
        if (Down(VirtualKey.Shift)) parts.Add("Shift");
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) parts.Add("Win");
        if (args.Key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.Shift or VirtualKey.LeftShift
            or VirtualKey.RightShift or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            if (recordingWheelTrigger && wheelTriggerRecordButton is not null)
                wheelTriggerRecordButton.Content = parts.Count > 0
                    ? string.Join(" + ", parts) + " + …"
                    : T("按下按键或鼠标键… (Esc)", "Press keys or mouse… (Esc)");
            return;
        }
        if (ShortcutChord.KeyName((uint)args.OriginalKey) is not { } key)
        {
            Notify(T("此按键无法录制", "This key cannot be assigned"),
                T("请按字母、数字、功能键或导航键。按 Esc 取消录制。", "Use a letter, number, function key, or navigation key. Press Esc to cancel."), InfoBarSeverity.Warning);
            return;
        }
        parts.Add(key);
        var chord = string.Join('+', parts);
        if (recordingWheelTrigger)
        {
            if (!RadialWheelSettings.IsValidCustomTrigger(chord))
            {
                Notify(T("触发键无效", "Invalid wheel trigger"),
                    T("请配合 Ctrl / Alt / Win 修饰键，或使用 F1–F24 功能键。", "Combine with Ctrl / Alt / Win, or use a function key (F1–F24)."), InfoBarSeverity.Warning);
                return;
            }
            var shortcuts = App.Preferences.Current.Shortcuts;
            if (ShortcutChord.TryParse(chord, out var parsed) &&
                ((ShortcutChord.TryParse(shortcuts.ToggleWindow, out var toggle) && toggle == parsed) ||
                 (ShortcutChord.TryParse(shortcuts.GlobalSearch, out var search) && search == parsed)))
            {
                Notify(T("快捷键冲突", "Shortcut conflict"),
                    T("此组合键已被全局热键使用，请换一个按键。", "This shortcut is already assigned to a global hotkey."), InfoBarSeverity.Warning);
                return;
            }
            EndRecording();
            await Save(s => s with { Wheel = s.Wheel with { Trigger = WheelTrigger.Custom, CustomTrigger = chord } });
            if (opened)
            {
                Rebind();
                if (App.Preferences.Current.Wheel.Enabled && App.WheelRegistrationError != 0)
                    Notify(T("触发键未注册", "Wheel trigger unavailable"),
                        T("此按键已被系统或其他程序占用，请选择其他按键。", "This trigger is unavailable. Choose another."), InfoBarSeverity.Warning);
            }
            return;
        }
        if (recording is not { } action) return;
        EndRecording();
        try { SetShortcutResult(await App.TrySetShortcutAsync(action, chord)); }
        catch (Exception error) { Notify(T("未能保存快捷键", "Could not save the shortcut"), error.Message, InfoBarSeverity.Error); }
    }
    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private void SetShortcutResult(string? error)
    {
        if (opened)
        {
            Rebind();
            if (error is not null)
            {
                SaveBadge.Visibility = Visibility.Collapsed;
                Notify(T("快捷键未更改", "Shortcuts were not changed"), error, InfoBarSeverity.Warning);
            }
            else { MessageBar.IsOpen = false; ShowSaved(); }
        }
    }
}
