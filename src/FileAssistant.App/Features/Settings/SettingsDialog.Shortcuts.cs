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
            "快捷键 Alt+B 悬浮文件筐 shelf 键帽 录制 唤醒 呼出 快捷轮盘 轮盘 触发 触发键 侧键 X1 X2 中键 Alt+Q 空格 预览 QuickLook Space Alt+C Ctrl+F F5 Ctrl+, keyboard shortcut hotkey register wheel radial trigger mouse spacebar Alt+Space Ctrl+Shift+F",
            cards =>
        {
            cards.Children.Add(BentoGroup(g =>
            {
                var globalHeader = g.AddSubheader(T("全局唤起（任意界面可用）", "Global shortcuts (available anywhere)"));
                var globalTitle = (TextBlock)globalHeader.Child;
                Bind(s => globalTitle.Text = T("全局唤起（任意界面可用）", "Global shortcuts (available anywhere)") +
                    (s.Wheel.Enabled ? T(" · 5 项", " · 5 items") : T(" · 4 项", " · 4 items")));
                ShortcutRow(g, ShortcutAction.ToggleWindow, T("呼出 / 隐藏主窗口", "Show or hide the main window"),
                    T("驻留系统托盘时，在任意界面快速唤起或收起工作区", "Bring the workspace forward or hide it from anywhere while it is in the tray."),
                    "\uE737", badgeBrushKey: "WorkspaceCategoryDocumentBrush");
                ShortcutRow(g, ShortcutAction.GlobalSearch, T("全局悬浮搜索", "Open floating search"),
                    T("在任意界面毫秒级检索并打开文件、目录或应用", "Search and open files, folders, or apps from anywhere."),
                    "\uE721", badgeBrushKey: "WorkspaceCategoryImageBrush");
                ShortcutRow(g, ShortcutAction.FloatingShelf, T("悬浮文件筐", "Floating File Shelf"),
                    T("收进桌面、资源管理器或主工作台选中项。无选择时展开或收起文件筐。", "Collect the Desktop, File Explorer or workspace selection. With no selection, toggle the shelf."),
                    "\uE8B7", badgeBrushKey: "WorkspaceCategoryFolderBrush");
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
            if (await ConfirmAsync(T("恢复默认快捷键？", "Restore default shortcuts?"),
                T("将重置全局与工作区快捷键，并将轮盘触发键恢复为鼠标侧键 X1。轮盘动作保留。",
                    "Reset global and workspace shortcuts and restore Mouse X1 for the wheel. Wheel actions are kept."),
                T("恢复默认", "Restore defaults")))
                SetShortcutResult(await App.ResetShortcutsAsync());
        }));

        AddSection("智能游戏守护与免打扰", "Game focus guard & do not disturb",
            "全屏 游戏 演示 排除名单 进程 免打扰 暂停 fullscreen game presentation exclusions pause",
            BuildShortcutFocus);

        AddSection("桌面触点", "Desktop touchpoints",
            "文件篮 收纳筐 浮窗 托盘 多屏 DPI 位置 误触 置顶 basket monitor pin tray strip 悬浮文件筐 固定停靠 显示方式 高度 数量 徽章 保留 引用 自动展开 延迟 fixed edge count remember hover 手边岛 按键瞬现 Alt Shift 右键 拖拽 停靠条 拖起即现 摇晃 屏幕边缘 自动关闭 自动销毁 闲置自动收起 拖出 暂存区 同步 floating file shelf drag shake edge dock auto close collapse staging sync",
            BuildFloatingShelfSettings);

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

    private void BuildFloatingShelfSettings(StackPanel cards)
    {
        cards.Children.Add(BentoGroup(g =>
        {
            g.SwitchRow(T("悬浮文件筐", "Floating File Shelf"), s => s.FloatingShelf.Enabled,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { Enabled = v } },
                T("只保留引用，不改动原件。可从托盘临时隐藏或恢复文件筐。", "Stores references only. Hide or restore the shelf from the tray."), "\uE8B7");
            void Show((Border Row, Border? Divider) row, Func<FloatingShelfSettings, bool>? when = null) =>
                ShowRowWhen(row, s => s.FloatingShelf.Enabled && (when?.Invoke(s.FloatingShelf) ?? true));
            void Group(string title)
            {
                var heading = g.AddSubheader(title);
                Bind(s => heading.Visibility = Visible(s.FloatingShelf.Enabled));
            }
            Group(T("显示与停靠", "Display and docking"));
            Show(g.ChoiceRow(T("显示方式", "Display mode"), s => s.FloatingShelf.FixedEdge,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { FixedEdge = v } },
                [(false, T("按需唤起", "On demand")), (true, T("固定在屏幕边缘", "Dock at screen edge"))],
                T("固定停靠后，纸鸢启动时恢复细条。拖动细条或面板标题可换边、调高度或移到另一屏。", "Docking restores the strip when FileKite starts. Drag the strip or panel title to change side, height or monitor.")));
            Show(g.ChoiceRow(T("停靠侧", "Dock side"), s => s.FloatingShelf.DockSide,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { DockSide = v } },
                [(FloatingShelfDockSide.Left, T("左", "Left")), (FloatingShelfDockSide.Right, T("右", "Right")),
                 (FloatingShelfDockSide.LastUsed, T("上次使用", "Last used"))]));
            Group(T("展开、收起与关闭", "Expand, collapse and close"));
            Show(g.SwitchRow(T("鼠标悬停自动展开", "Expand on hover"), s => s.FloatingShelf.AutoExpand,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { AutoExpand = v } },
                T("关闭时仍可点击拉手展开。拖入展开由「屏幕边缘唤起」控制。", "Click to open even when off. The screen edge setting controls expansion while dragging files.")), v => v.FixedEdge);
            Show(g.SwitchRow(T("鼠标离开自动收起", "Collapse on pointer exit"), s => s.FloatingShelf.AutoCollapse,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { AutoCollapse = v } }), v => v.FixedEdge);
            Show(g.ChoiceRow(T("收起延迟", "Collapse delay"), s => s.FloatingShelf.CollapseDelayMs,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { CollapseDelayMs = v } },
                [(300, T("0.3 秒", "0.3 s")), (800, T("0.8 秒", "0.8 s")), (1500, T("1.5 秒", "1.5 s")), (3000, T("3 秒", "3 s"))]),
                v => v.FixedEdge && v.AutoCollapse);
            Show(g.SwitchRow(T("拉手显示文件数量", "Show item count on strip"), s => s.FloatingShelf.ShowCount,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { ShowCount = v } }));
            Show(g.SwitchRow(T("自动关闭", "Close automatically"), s => s.FloatingShelf.AutoClose,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { AutoClose = v } }), v => !v.FixedEdge);
            Show(g.ChoiceRow(T("空筐自动销毁", "Close an empty shelf"), s => s.FloatingShelf.EmptyCloseSeconds,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { EmptyCloseSeconds = v } },
                [(3, T("3 秒", "3 seconds")), (8, T("8 秒", "8 seconds")), (20, T("20 秒", "20 seconds"))]), v => !v.FixedEdge && v.AutoClose);
            Show(g.ChoiceRow(T("闲置自动收起", "Collapse an idle shelf"), s => s.FloatingShelf.IdleCollapseSeconds,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { IdleCollapseSeconds = v } },
                [(30, T("30 秒", "30 seconds")), (60, T("60 秒", "60 seconds")), (180, T("180 秒", "180 seconds"))]), v => !v.FixedEdge && v.AutoClose);
            Group(T("拖动与唤起手势", "Drag and activation gestures"));
            Show(g.ChoiceRow(T("拖拽时按键瞬现", "Show drop island while dragging"), s => s.FloatingShelf.DragTrigger,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { DragTrigger = v } },
                [(ShelfDragTrigger.Alt, "Alt"), (ShelfDragTrigger.Shift, "Shift"),
                 (ShelfDragTrigger.RightButton, T("鼠标右键", "Right mouse button")), (ShelfDragTrigger.Off, T("关闭", "Off"))],
                T("拖动文件时轻按一次（推荐 Alt），在手边岛松手即可加入引用。", "Tap once while dragging files (Alt recommended). Release over the island to add references.")));
            Show(g.SwitchRow(T("拖起即现手边岛", "Show the drop island when dragging"), s => s.FloatingShelf.ShowOnDrag,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { ShowOnDrag = v } }));
            Show(g.SwitchRow(T("摇晃唤起", "Show on pointer shake"), s => s.FloatingShelf.ShowOnShake,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { ShowOnShake = v } },
                T("拖动文件时左右快速摇动鼠标，出现手边岛后松手放入。", "Shake the pointer sideways while dragging, then drop onto the island.")));
            Show(g.SwitchRow(T("屏幕边缘唤起", "Show at the screen edge"), s => s.FloatingShelf.ShowAtEdge,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { ShowAtEdge = v } },
                T("把文件拖到屏幕边缘，待文件筐展开后松手。", "Drag to the screen edge and release when the shelf opens.")));
            Group(T("引用、同步与免打扰", "References, sync and focus"));
            Show(g.SwitchRow(T("退出后保留引用", "Remember references on exit"), s => s.FloatingShelf.RememberReferences,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { RememberReferences = v } },
                T("仅在本机保存路径，不复制文件。已同步的条目由主暂存区保管。", "Only paths are saved locally. Main staging keeps synced references.")));
            Show(g.SwitchRow(T("拖出后保留条目", "Keep items after dragging out"), s => s.FloatingShelf.KeepAfterDrag,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { KeepAfterDrag = v } },
                T("关闭此项后，拖出成功即移除引用。开启同步时也会移出主暂存区。", "When off, a successful drop removes references, including those synced to main staging.")));
            Show(g.SwitchRow(T("全屏与游戏时自动暂停", "Pause during full-screen use and games"), s => s.FloatingShelf.PauseWhenGlobalInputPaused,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { PauseWhenGlobalInputPaused = v } },
                T("遵循智能游戏守护与免打扰设置。", "Uses the Game Focus Guard and Do Not Disturb settings.")));
            Show(g.ChoiceRow(T("与主暂存区关系", "Main staging area"), s => s.FloatingShelf.SyncWithStaging,
                (s, v) => s with { FloatingShelf = s.FloatingShelf with { SyncWithStaging = v } },
                [(false, T("独立文件筐", "Independent shelf")), (true, T("与主暂存区实时同步", "Sync with main staging"))],
                T("实时同步会双向添加和移除引用。清筐也会移除主暂存区的对应引用，原件不变。", "Sync adds and removes references both ways. Clearing also removes matching staging references. Originals stay in place.")));
        }));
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
        var description = T("按住鼠标侧键、中键或组合键呼出，指向动作后松手执行。", "Hold the mouse button or shortcut to open the wheel. Point to an action and release to run it.");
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
        ShowRowWhen(group.AddCustom(Pair(Leading(TintedIconBadge("\uE7C1", "WorkspaceCategoryMediaBrush"), textStack), controlHost, 383), minHeight: 58), s => s.Wheel.Enabled);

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
            if (trigger == WheelTrigger.AltQ && ShortcutChord.TryParse(RadialWheelSettings.DefaultKeyboardTrigger, out var key) &&
                App.Preferences.Current.Shortcuts.UsesGlobalChord(key))
            {
                Refresh(App.Preferences.Current);
                Notify(T("快捷键冲突", "Shortcut conflict"), T("此组合键已被全局热键使用。", "Already assigned to a global shortcut."), InfoBarSeverity.Warning);
                return;
            }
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
            bool occupied = App.ShortcutWarnings.ContainsKey(action);
            warning.Visibility = Visible(occupied);
            warning.Text = occupied ? T("此热键未注册，Windows 或其他应用已占用", "Shortcut unavailable. Windows or another app is using it.") + " · " + chord : "";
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

    private static List<string> HeldModifiers()
    {
        var parts = new List<string>(5);
        if (Down(VirtualKey.Control)) parts.Add("Ctrl");
        if (Down(VirtualKey.Menu)) parts.Add("Alt");
        if (Down(VirtualKey.Shift)) parts.Add("Shift");
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) parts.Add("Win");
        return parts;
    }

    private void Dialog_PreviewKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (!IsRecordingShortcut) return;
        PreviewModifiers(HeldModifiers());
    }

    private void PreviewModifiers(List<string> parts)
    {
        if ((recordingWheelTrigger ? wheelTriggerRecordButton : recorder) is not { } target) return;
        string prompt = parts.Count > 0 ? string.Join(" + ", parts) + " + …"
            : recordingWheelTrigger ? T("按下按键或鼠标键… (Esc)", "Press keys or mouse… (Esc)")
            : T("请按下新组合键…（Esc 取消）", "Press the new keys… (Esc cancels)");
        target.Content = Label(prompt, "SettingCaption");
        NameControl(target, prompt);
    }

    private async void HandleShortcutKey(KeyRoutedEventArgs args)
    {
        if (!recordingWheelTrigger && recording is null) return;
        args.Handled = true;
        if (args.Key == VirtualKey.Escape) { EndRecording(); return; }
        var parts = HeldModifiers();
        if (args.Key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.Shift or VirtualKey.LeftShift
            or VirtualKey.RightShift or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            PreviewModifiers(parts);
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
                shortcuts.UsesGlobalChord(parsed))
            {
                Notify(T("快捷键冲突", "Shortcut conflict"),
                    T("此组合键已被全局热键使用，请换一个按键。", "This shortcut is already assigned to a global hotkey."), InfoBarSeverity.Warning);
                return;
            }
            EndRecording();
            await Save(s => s with { Wheel = s.Wheel with { Trigger = WheelTrigger.Custom, CustomTrigger = chord } });
            if (opened) Rebind();
            return;
        }
        if (recording is not { } action) return;
        EndRecording();
        try { SetShortcutResult(await App.TrySetShortcutAsync(action, chord), action); }
        catch (Exception error) { Notify(T("未能保存快捷键", "Could not save the shortcut"), error.Message, InfoBarSeverity.Error); }
    }
    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    private void WarnRegistration()
    {
        badgeTimer.Stop();
        SaveBadgeHost.Visibility = Visibility.Collapsed;
        MessageBar.Title = T("快捷键未注册", "Shortcut unavailable");
        MessageBar.Message = T("设置已写入，但触发键注册失败。请更换按键或解除占用。",
            "The setting was written, but registration failed. Choose another key or free the shortcut.");
        MessageBar.Severity = InfoBarSeverity.Warning;
        MessageBar.IsOpen = true;
    }

    private void SetShortcutResult(string? error, ShortcutAction? action = null)
    {
        if (opened)
        {
            Rebind();
            if (error is not null)
            {
                SaveBadgeHost.Visibility = Visibility.Collapsed;
                Notify(T("快捷键未更改", "Shortcuts were not changed"), error, InfoBarSeverity.Warning);
            }
            else if (action.HasValue ? App.ShortcutWarnings.ContainsKey(action.Value)
                : App.ShortcutWarnings.Count > 0 || App.Preferences.Current.Wheel.Enabled && App.WheelRegistrationError != 0)
                WarnRegistration();
            else { MessageBar.IsOpen = false; ShowSaved(); }
        }
    }
}
