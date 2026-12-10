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

    private const double ShortcutControlWidth = 196;

    private void BuildShortcuts()
    {
        AddSection("快捷键总表", "Shortcuts overview",
            "快捷键 键帽 录制 唤醒 呼出 快捷轮盘 轮盘 触发 触发键 侧键 X1 X2 中键 Alt+Q 空格 预览 QuickLook Space Alt+C Ctrl+F F5 Ctrl+, keyboard shortcut hotkey register wheel radial trigger mouse spacebar Alt+Space Ctrl+Shift+F",
            cards =>
        {
            cards.Children.Add(BentoGroup(g =>
            {
                g.AddSubheader(T("全局唤起（任意界面可用）", "Global shortcuts (available anywhere)"), T("4 项", "4 items"));
                ShortcutRow(g, ShortcutAction.ToggleWindow, T("呼出 / 隐藏主窗口", "Show or hide the main window"),
                    T("驻留系统托盘时，在任意界面快速唤起或收起工作区", "Bring the workspace forward or hide it from anywhere while it is in the tray."),
                    "\uE737", badgeBrushKey: "WorkspaceCategoryDocumentBrush");
                ShortcutRow(g, ShortcutAction.GlobalSearch, T("全局悬浮搜索", "Open floating search"),
                    T("在任意界面毫秒级检索并打开文件、目录或应用", "Search and open files, folders, or apps from anywhere."),
                    "\uE721", badgeBrushKey: "WorkspaceCategoryImageBrush");
                WheelTriggerRow(g);

                var qlSwitch = Switch(T("全局空格快速预览 (QuickLook)", "Global Spacebar Quick Look"),
                    s => s.GlobalQuickLook, (s, v) => s with { GlobalQuickLook = v });
                g.Row(T("全局空格快速预览 (QuickLook)", "Global Spacebar Quick Look"), KeycapSwitchHost("Space", qlSwitch),
                    T("在桌面或 Windows 资源管理器选中文件按空格秒开预览，自动避开输入框与免打扰",
                      "Press Space on selected files on Desktop or File Explorer to preview instantly. Skips text inputs and DND."),
                    "\uE890", minInline: 345, badgeBrushKey: "WorkspaceCategoryFolderBrush");

                g.AddSubheader(T("工作区内部（主窗口内生效）", "Workspace shortcuts (active in main window)"), T("5 项", "5 items"));
                ShortcutRow(g, ShortcutAction.QuickLook, T("快速预览选中文件 (QuickLook)", "Quick Look for the selected file"), glyph: "\uE890", compact: true);
                ShortcutRow(g, ShortcutAction.Compare, T("图片转换压缩前后画质对比", "Compare image quality before and after conversion"), glyph: "\uEB9F", compact: true);
                ShortcutRow(g, ShortcutAction.Filter, T("聚焦当前页面筛选搜索框", "Focus the current page’s filter box"), glyph: "\uE721", compact: true);
                ShortcutRow(g, ShortcutAction.Refresh, T("刷新当前目录或检索列表", "Refresh the current folder or search results"), glyph: "\uE72C", compact: true);
                ShortcutRow(g, ShortcutAction.Settings, T("打开设置窗口", "Open settings"), glyph: "\uE713", compact: true);
            }));
        }, () => ActionButton(T("恢复默认", "Restore defaults"), async () =>
        {
            EndRecording();
            SetShortcutResult(await App.ResetShortcutsAsync());
        }));

        AddSection("智能游戏守护与免打扰", "Game focus guard & do not disturb",
            "全屏 游戏 演示 排除名单 进程 免打扰 暂停 fullscreen game presentation exclusions pause",
            BuildShortcutFocus);

        AddSection("唤起与托盘偏好", "Launch & tray behavior",
            "双击 Ctrl 双击Ctrl 悬浮搜索 筛选 托盘 拖入 默认送入 double ctrl drop tray filter launcher",
            cards =>
        {
            cards.Children.Add(BentoGroup(g =>
            {
                g.SwitchRow(
                    T("双击 Ctrl 辅助呼出悬浮搜索", "Double-tap Ctrl to open floating search"),
                    s => s.DoubleCtrlLauncher,
                    (s, v) => s with { DoubleCtrlLauncher = v },
                    T("默认关闭；开启后与现有全局搜索热键共存，自动避开复制粘贴等组合键及游戏免打扰",
                      "Off by default. Works alongside your global search shortcut and skips Ctrl chords and DND."),
                    "\uE765");
                g.Row(T("悬浮搜索默认筛选", "Default floating search filter"),
                    Select(T("悬浮搜索默认筛选", "Default floating search filter"), s => s.LauncherDefault,
                        v => Save(s => s with { LauncherDefault = v }),
                        Enum.GetValues<Core.Features.Launcher.LauncherFilter>().Select(v => (v, T(FloatingSearch.LauncherWindow.FilterLabel(v), v.ToString()))).ToArray(),
                        ShortcutControlWidth),
                    T("通过全局热键唤起悬浮搜索时的初始匹配类别", "Initial filter category when opening floating search."),
                    "\uE71C");
                g.Row(T("将外部文件拖入托盘图标时默认送入", "When dropping files on the tray icon"),
                    Select(T("将外部文件拖入托盘图标时默认送入", "When dropping files on the tray icon"), s => s.DropTarget,
                        v => Save(s => s with { DropTarget = v }),
                    [
                        (DropDestination.Staging, T("文件暂存区（并唤起窗口）", "Staging area and show window")),
                        (DropDestination.CurrentModule, T("当前停留的功能模块", "Current workspace module")),
                        (DropDestination.SilentStaging, T("静默收入暂存区", "Add to staging silently"))
                    ], ShortcutControlWidth),
                    T("决定文件送往暂存区、当前停留模块或静默收入", "Choose where files dropped onto the tray icon are sent."),
                    "\uE896");
            }));
        });
    }

    private Grid KeycapSwitchHost(string keycapLabel, ToggleSwitch toggle)
    {
        var capText = Label(keycapLabel);
        capText.FontSize = 11.5;
        capText.FontWeight = FontWeights.SemiBold;
        var cap = new Border
        {
            Child = capText,
            MinWidth = 44,
            MinHeight = 23,
            Padding = new(8, 2, 8, 2),
            CornerRadius = new(6),
            Opacity = 0.85,
            Style = LocalStyle("SettingKeycap"),
            BorderThickness = new(1),
            VerticalAlignment = VerticalAlignment.Center
        };
        var inner = Horizontal(10, cap, toggle);
        inner.HorizontalAlignment = HorizontalAlignment.Right;
        var host = new Grid { MinWidth = ShortcutControlWidth, VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(inner);
        return host;
    }

    private static string FormatWheelChord(string chord) =>
        string.Join(" + ", chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private void WheelTriggerRow(BentoGroupBuilder group)
    {
        var title = T("呼出快捷轮盘", "Open quick wheel");
        var description = T("在任意界面按住鼠标侧键、中键或组合键呼出快捷轮盘", "Hold a mouse button or shortcut anywhere to open the quick wheel.");
        var dropdown = new SelectionDropDown
        {
            Style = LocalStyle("SettingDropDownStyle"),
            MinWidth = 0,
            Width = ShortcutControlWidth,
            FontSize = 12.5
        };
        NameControl(dropdown, T("呼出快捷轮盘触发键", "Quick wheel trigger"), "Settings.Wheel.Trigger");

        var recordBtn = new Button
        {
            Style = LocalStyle("SettingRecorderPill"),
            Width = ShortcutControlWidth,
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
        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(Label(title));
        textStack.Children.Add(Label(description, "SettingCaption"));
        textStack.Children.Add(warning);
        group.AddCustom(Pair(Leading(TintedIconBadge("\uE7C1", "WorkspaceCategoryMediaBrush"), textStack), controlHost, 383), minHeight: 58);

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

    private void ShortcutRow(
        BentoGroupBuilder group,
        ShortcutAction action,
        string title,
        string? description = null,
        string? glyph = null,
        string? badgeBrushKey = null,
        bool compact = false)
    {
        var control = new Button
        {
            Style = LocalStyle("SettingRecorderPill"),
            Width = compact ? 138 : ShortcutControlWidth,
            MinHeight = compact ? 29 : 32,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        AutomationProperties.SetAutomationId(control, "Settings.Shortcut." + action);
        var warning = Label("", "SettingWarning");
        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(Label(title));
        if (!string.IsNullOrEmpty(description)) textStack.Children.Add(Label(description, "SettingCaption"));
        textStack.Children.Add(warning);
        FrameworkElement left = glyph is null
            ? textStack
            : Leading(
                badgeBrushKey is not null
                    ? TintedIconBadge(glyph, badgeBrushKey, compact ? 28 : 32, compact ? 13.5 : 15)
                    : IconBadge(glyph, compact ? 28 : 32, compact ? 13.5 : 15),
                textStack);
        group.AddCustom(
            Pair(left, control, 345),
            minHeight: compact ? 44 : (description is null ? 50 : 58),
            padding: compact ? new(16, 8, 16, 8) : new(16, 11, 16, 11),
            dividerLeft: glyph is null ? 16 : (compact ? 56 : 60));
        string previous = "";
        void Refresh()
        {
            if (recording == action) return;
            string chord = App.Preferences.Current.Shortcuts.Get(action);
            if (control.Content is not SettingsFlowPanel || chord != previous)
            {
                control.Content = Keycaps(chord);
                previous = chord;
                NameControl(control, title + " · " + chord + " · " + T("点击录制快捷键", "Click to record shortcut"));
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
        var keys = Flow(5);
        foreach (var part in chord.Split('+'))
        {
            if (keys.Children.Count > 0) keys.Children.Add(Label("+", "SettingCaption"));
            var text = Label(part);
            text.FontSize = 11.5; text.FontWeight = FontWeights.SemiBold; text.TextAlignment = TextAlignment.Center;
            keys.Children.Add(new Border
            {
                Child = text, MinWidth = 26, MinHeight = 23, Padding = new(7, 2, 7, 2), CornerRadius = new(6),
                Style = LocalStyle("SettingKeycap"), BorderThickness = new(1)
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
