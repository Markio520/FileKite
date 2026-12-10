using System.Diagnostics;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    private void BuildShortcutFocus(StackPanel cards)
    {
        var status = Label("", "SettingCaption");
        status.FontSize = 11.5;
        AutomationProperties.SetAutomationId(status, "Settings.Focus.Status");
        var statusDot = new Border
        {
            Width = 6, Height = 6, CornerRadius = new(3),
            Style = LocalStyle("SettingStatusDotOk"), VerticalAlignment = VerticalAlignment.Center
        };
        var statusPill = new Border
        {
            Style = LocalStyle("SettingStatusPillOk"),
            BorderThickness = new(1), CornerRadius = new(11),
            Padding = new(9, 2, 9, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = Horizontal(5, statusDot, status)
        };
        var guardTitle = Label(T("智能游戏守护", "Game focus guard"), "SettingHeading");
        var guardLead = Flow(8, guardTitle, statusPill);
        var duration = Select(T("暂停时长", "Pause duration"), s => s.ShortcutFocus.Duration,
            v => Save(s => s with { ShortcutFocus = s.ShortcutFocus.SetManualPause(s.ShortcutFocus.IsManuallyPaused(DateTimeOffset.UtcNow), v, DateTimeOffset.UtcNow) }),
            new[] { (PauseDuration.UntilResumed, T("直到手动恢复", "Until resumed")), (PauseDuration.OneHour, T("1 小时", "1 hour")),
                (PauseDuration.ThisSession, T("本次退出前", "Until app exits")) }, 136);
        AutomationProperties.SetAutomationId(duration, "Settings.Focus.Duration");
        var pause = ActionButton("", () => Save(s => s with { ShortcutFocus = s.ShortcutFocus.SetManualPause(
            !s.ShortcutFocus.IsManuallyPaused(DateTimeOffset.UtcNow), s.ShortcutFocus.Duration, DateTimeOffset.UtcNow) }));
        AutomationProperties.SetAutomationId(pause, "Settings.Focus.Manual");
        void RenderStatus()
        {
            var settings = App.Preferences.Current.ShortcutFocus;
            bool manual = settings.IsManuallyPaused(DateTimeOffset.UtcNow);
            pause.Content = manual ? T("恢复热键", "Resume hotkeys") : T("暂停热键", "Pause hotkeys");
            var reason = App.CurrentFocusPause;
            status.Text = reason switch
            {
                FocusPauseReason.Manual => T("已手动暂停", "Manually paused"),
                FocusPauseReason.Fullscreen => T("全屏场景已暂停热键", "Paused for full screen"),
                FocusPauseReason.ExcludedProcess => T("已为当前应用暂停", "Paused for the foreground app"),
                _ => settings.PauseInFullscreen || settings.ExcludedProcesses.Length > 0
                    ? T("正在监听前台场景", "Watching the foreground app") : T("热键可用", "Hotkeys available")
            };
            bool paused = reason != FocusPauseReason.None;
            bool watching = !paused && (settings.PauseInFullscreen || settings.ExcludedProcesses.Length > 0);
            if (paused)
            {
                statusPill.Style = LocalStyle("SettingStatusPillWarn");
                statusDot.Style = LocalStyle("SettingStatusDotWarn");
                statusPill.ClearValue(Border.BackgroundProperty);
                statusPill.ClearValue(Border.BorderBrushProperty);
                statusDot.ClearValue(Border.BackgroundProperty);
                status.Style = LocalStyle("SettingWarning");
                status.FontSize = 11.5;
                status.ClearValue(TextBlock.ForegroundProperty);
            }
            else if (watching)
            {
                statusPill.Style = LocalStyle("SettingStatusPillOk");
                statusDot.Style = LocalStyle("SettingStatusDotOk");
                statusPill.ClearValue(Border.BackgroundProperty);
                statusPill.ClearValue(Border.BorderBrushProperty);
                statusDot.ClearValue(Border.BackgroundProperty);
                status.Style = LocalStyle("SettingSuccess");
                status.FontSize = 11.5;
                status.ClearValue(TextBlock.ForegroundProperty);
            }
            else
            {
                statusPill.Style = LocalStyle("SettingInset");
                statusDot.Style = LocalStyle("SettingStatusDotMuted");
                statusPill.ClearValue(Border.BackgroundProperty);
                statusPill.ClearValue(Border.BorderBrushProperty);
                statusDot.ClearValue(Border.BackgroundProperty);
                status.Style = LocalStyle("SettingCaption");
                status.FontSize = 11.5;
                status.ClearValue(TextBlock.ForegroundProperty);
            }
        }
        status.Loaded += (_, _) => { App.GlobalInputPauseChanged += RenderStatus; RenderStatus(); };
        status.Unloaded += (_, _) => App.GlobalInputPauseChanged -= RenderStatus;
        Bind(_ => RenderStatus());

        string full = T("全屏 / 游戏模式自动暂停", "Pause automatically in full screen or games");
        var toggle = Switch(full, s => s.ShortcutFocus.PauseInFullscreen,
            (s, v) => s with { ShortcutFocus = s.ShortcutFocus with { PauseInFullscreen = v } });
        AutomationProperties.SetAutomationId(toggle, "Settings.Focus.Fullscreen");

        string exclusions = T("指定应用自动暂停", "Pause for selected apps");
        var list = new StackPanel { Spacing = 8 };
        var pick = new Button { Content = T("+ 从运行中程序添加", "+ Add a running app"), Style = LocalStyle("SettingButton") };
        AutomationProperties.SetAutomationId(pick, "Settings.Focus.AddProcess");
        var picker = new ListView { MinWidth = 200, MaxWidth = 360, MaxHeight = 250, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None };
        NameControl(picker, T("运行中程序", "Running apps"));
        var flyout = new Flyout { Content = picker };
        pick.Flyout = flyout;
        flyout.Opening += (_, _) => picker.ItemsSource = RunningApps().Except(App.Preferences.Current.ShortcutFocus.ExcludedProcesses,
            StringComparer.OrdinalIgnoreCase).Select(n => n + ".exe").ToArray();
        picker.ItemClick += async (_, args) =>
        {
            if (args.ClickedItem is not string name) return;
            flyout.Hide();
            name = ShortcutFocusSettings.CanonicalProcessName(name);
            await Save(s => s with { ShortcutFocus = s.ShortcutFocus with { ExcludedProcesses = s.ShortcutFocus.ExcludedProcesses
                .Append(name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() } });
        };
        list.Children.Add(pick);
        var chips = Flow(6);
        list.Children.Add(chips);
        var count = Label("", "SettingCaption");
        count.FontSize = 11;
        var countBadge = new Border
        {
            Style = LocalStyle("SettingAccentPill"),
            VerticalAlignment = VerticalAlignment.Center, Child = count
        };
        var exclusionStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        exclusionStack.Children.Add(Horizontal(8, Label(exclusions), countBadge));
        exclusionStack.Children.Add(Label(T("当名单中的程序位于前台时自动暂停热键", "Automatically pause hotkeys while any listed app is active."), "SettingCaption"));
        var header = Leading(IconBadge("\uE71D"), exclusionStack);
        var disclosure = Disclosure(exclusions, header, list, expanded: false, inline: true);
        AutomationProperties.SetAutomationId(disclosure, "Settings.Focus.Exclusions");

        var guardDesc = Label(T("手动暂停或命中下方场景时，自动释放全局热键与轮盘手势",
            "Releases global hotkeys and wheel gestures while paused or matching a scene below."), "SettingCaption");
        var guardStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        guardStack.Children.Add(guardLead);
        guardStack.Children.Add(guardDesc);

        cards.Children.Add(BentoGroup(g =>
        {
            var (guardRow, _) = g.AddCustom(
                Pair(Leading(TintedIconBadge("\uEA18", "WorkspaceSuccessBrush", 34, 15.5), guardStack), Flow(6, duration, pause), 440),
                minHeight: 62, padding: new(16, 12, 16, 12), dividerLeft: 0, rowStyle: LocalStyle("SettingSubheaderBar"));
            guardRow.BorderThickness = new(0);
            g.Row(full, toggle, T("全屏游戏和演示期间释放全局热键与轮盘手势，离开后自动恢复。",
                "Release global hotkeys and wheel gestures during full-screen games and presentations. Resume when you leave."), "\uE7FC", 285);
            g.AddInlineElement(disclosure, dividerLeft: 60);
        }));

        string[]? displayed = null;
        Bind(s =>
        {
            var names = s.ShortcutFocus.ExcludedProcesses;
            if (displayed != null && displayed.SequenceEqual(names, StringComparer.OrdinalIgnoreCase)) return;
            displayed = names;
            chips.Children.Clear();
            count.Text = string.Format(T("{0} 个应用", "{0} apps"), names.Length);
            foreach (var name in names)
            {
                var remove = ActionButton(name + ".exe  ×", () => Save(state => state with
                {
                    ShortcutFocus = state.ShortcutFocus with { ExcludedProcesses = state.ShortcutFocus.ExcludedProcesses
                        .Where(p => !p.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray() }
                }));
                NameControl(remove, T("移除", "Remove") + " " + name + ".exe");
                chips.Children.Add(remove);
            }
        });
    }

    private static List<string> RunningApps()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id > 4 && process.Id != Environment.ProcessId) names.Add(process.ProcessName);
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        }
        return [.. names];
    }
}
