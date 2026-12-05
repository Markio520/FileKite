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
        var group = new StackPanel { Spacing = 14 };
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
            BorderThickness = new(1), CornerRadius = new(10),
            Padding = new(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = Horizontal(5, statusDot, status)
        };
        var guardTitle = Label(T("智能游戏守护", "Game focus guard"), "SettingHeading");
        var guardLead = Flow(8, guardTitle, statusPill);
        var duration = Select(T("暂停时长", "Pause duration"), s => s.ShortcutFocus.Duration,
            v => Save(s => s with { ShortcutFocus = s.ShortcutFocus.SetManualPause(s.ShortcutFocus.IsManuallyPaused(DateTimeOffset.UtcNow), v, DateTimeOffset.UtcNow) }),
            new[] { (PauseDuration.UntilResumed, T("直到手动恢复", "Until resumed")), (PauseDuration.OneHour, T("1 小时", "1 hour")),
                (PauseDuration.ThisSession, T("本次退出前", "Until app exits")) }, 132);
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
                bool light = ActualTheme == ElementTheme.Light;
                var c = light ? Windows.UI.Color.FromArgb(255, 0xA6, 0x65, 0x1A) : Windows.UI.Color.FromArgb(255, 0xE8, 0xB8, 0x6D);
                statusDot.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(c);
                status.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(c);
                statusPill.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(28, c.R, c.G, c.B));
                statusPill.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(65, c.R, c.G, c.B));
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
        group.Children.Add(new Border
        {
            Style = LocalStyle("SettingInset"), BorderThickness = new(1), CornerRadius = new(8), Padding = new(12, 9, 12, 9),
            Child = Pair(Leading(Icon("\uEA18", 16), guardLead), Flow(6, duration, pause), 440)
        });

        string full = T("全屏 / 游戏模式自动暂停", "Pause automatically in full screen or games");
        var toggle = Switch(full, s => s.ShortcutFocus.PauseInFullscreen,
            (s, v) => s with { ShortcutFocus = s.ShortcutFocus with { PauseInFullscreen = v } });
        AutomationProperties.SetAutomationId(toggle, "Settings.Focus.Fullscreen");
        group.Children.Add(Pair(Texts(full, T("全屏游戏和演示期间释放全局热键与轮盘手势，离开后自动恢复。",
            "Release global hotkeys and wheel gestures during full-screen games and presentations. Resume when you leave.")), toggle, 285));
        group.Children.Add(new Border { Height = 1, Style = LocalStyle("SettingRule"), Opacity = 0.65 });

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
            Style = LocalStyle("SettingInset"), BorderThickness = new(1), CornerRadius = new(10),
            Padding = new(8, 1, 8, 1), VerticalAlignment = VerticalAlignment.Center, Child = count
        };
        var header = Horizontal(8, Label(exclusions), countBadge);
        var disclosure = Disclosure(exclusions, header, list, false);
        AutomationProperties.SetAutomationId(disclosure, "Settings.Focus.Exclusions");
        group.Children.Add(disclosure);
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
        var focusCard = Card(group);
        focusCard.Padding = new(16, 13, 16, 13);
        cards.Children.Add(focusCard);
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
