using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.ApplicationModel.DataTransfer;

namespace FileAssistant.App.Features.Locksmith;

public sealed record LocksmithRow(CleanupLock Item)
{
    public string Pid => $"PID {Item.ProcessId}";
    public string ProtectedLabel => InterfaceText.Get("系统保护", "Protected");
    public string CloseLabel => InterfaceText.Get("关闭窗口", "Close window");
    public string EndLabel => InterfaceText.Get("结束", "End");
    public string PathSummary => string.IsNullOrEmpty(Item.ExecutablePath) ? InterfaceText.Get("当前权限无法读取程序路径", "Insufficient permissions to read the executable path") : Item.ExecutablePath;
    public Visibility ProtectedVisibility => Item.CanClose ? Visibility.Collapsed : Visibility.Visible;
}

public sealed partial class LocksmithWindow : Window
{
    private enum ScanState { Reading, Unlocking, Occupied, Clear, Uncertain }
    private readonly ICleanupService service;
    private readonly bool forMigration;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken stop;
    private string[] targets;
    private CleanupLock[] owners = [];
    private CleanupLock[] stillOpen = [];
    private ScanState state = ScanState.Reading;
    private ScanState lastAnimatedState = ScanState.Uncertain;
    private string activeDetail = "";
    private bool busy, closed, elevatedScan, partialScan, mayNeedElevation;

    internal LocksmithWindow(string[] paths, ICleanupService service, bool forMigration = false)
    {
        this.service = service;
        this.forMigration = forMigration;
        targets = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        stop = lifetime.Token;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragTitle);
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.IsMinimizable = presenter.IsMaximizable = false;
        presenter.IsResizable = true;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var work = area.WorkArea;
        var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(area.DisplayId);
        double scale = NativeWindowChrome.GetScaleForMonitor(monitor, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var size = new SizeInt32(Math.Min(work.Width, (int)Math.Round(560 * scale)), Math.Min(work.Height, (int)Math.Round(460 * scale)));
        presenter.PreferredMinimumWidth = size.Width;
        presenter.PreferredMinimumHeight = Math.Min(work.Height, (int)Math.Round(420 * scale));
        AppWindow.MoveAndResize(new(work.X + (work.Width - size.Width) / 2,
            work.Y + (work.Height - size.Height) / 2, size.Width, size.Height));
        App.Preferences.Changed += SettingsChanged;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged += MainThemeChanged;
        ApplyAppearance();
        var escape = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, e) => { e.Handled = true; if (!busy) Close(); };
        Surface.KeyboardAccelerators.Add(escape);
        Closed += (_, _) =>
        {
            closed = true;
            StopAllAnimations();
            App.Preferences.Changed -= SettingsChanged;
            ((FrameworkElement)App.Window.Content).ActualThemeChanged -= MainThemeChanged;
            lifetime.Cancel();
            lifetime.Dispose();
        };
        Surface.Loaded += FirstLoad;
    }

    private async void FirstLoad(object sender, RoutedEventArgs args)
    {
        Surface.Loaded -= FirstLoad;
        await WorkAsync(() => ScanAsync(false));
    }

    private void ShowTargets()
    {
        TargetName.Text = targets.Length == 1 ? Path.GetFileName(targets[0]) : T($"已选择 {targets.Length} 个项目", $"{targets.Length} items selected");
        TargetPath.Text = string.Join("  ·  ", targets);
        ToolTipService.SetToolTip(TargetPath, string.Join(Environment.NewLine, targets));
    }

    private void SettingsChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() => { if (!closed) ApplyAppearance(); });
    private void MainThemeChanged(FrameworkElement sender, object args) => ApplyAppearance();
    private static string T(string zh, string en) => InterfaceText.Get(zh, en);

    private void ApplyAppearance()
    {
        var settings = App.Preferences.Current;
        Surface.RequestedTheme = WorkspaceMaterials.IsActiveLightTheme(settings) ? ElementTheme.Light : ElementTheme.Dark;
        AppIconAssets.SetImage(Brand, settings.AppIcon);
        AppWindow.SetIcon(AppIconAssets.Ico(settings.AppIcon));
        if (settings.Mica != (SystemBackdrop is MicaBackdrop)) SystemBackdrop = settings.Mica ? new MicaBackdrop() : null;
        AppWindow.TitleBar.PreferredTheme = Surface.RequestedTheme == ElementTheme.Light ? TitleBarTheme.Light : TitleBarTheme.Dark;
        Title = T("文件占用解锁 · 纸鸢 FileKite", "File Locksmith · FileKite");
        ShowTargets();
        ProcessList.ItemsSource = owners.Select(p => new LocksmithRow(p)).ToArray();
        RecycleButton.Content = T("移入回收站", "Recycle");
        WindowHeading.Text = T("文件占用解锁", "File Locksmith");
        ElevateLink.Content = T("仍提示被占用？以管理员身份重检", "Still locked? Recheck as administrator");
        RevealButton.Content = T("打开所在目录", "Show in Explorer");
        Render();
    }

    private async Task<CleanupResponse> RunAsync(CleanupRequest request, bool elevated = false)
    {
        var result = await service.RunAsync(request, elevated, null, stop);
        stop.ThrowIfCancellationRequested();
        if (result.Error.Length > 0) throw new IOException(result.Error);
        if (result.Cancelled) throw new OperationCanceledException(T("操作已取消。", "Operation cancelled."));
        return result;
    }

    private async Task ScanAsync(bool elevated, string feedback = "", bool quick = true)
    {
        state = ScanState.Reading;
        owners = [];
        stillOpen = [];
        mayNeedElevation = false;
        Render();
        var started = Stopwatch.GetTimestamp();
        var report = await RunAsync(new(CleanupOperation.FindLocks) { Paths = targets, QuickLockQuery = quick }, elevated);
        if (Controls.WorkspaceMotion.Enabled)
        {
            var remain = 420 - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (remain > 25) await Task.Delay(remain, stop);
        }
        elevatedScan = elevated;
        partialScan = report.LockQueryPartial;
        mayNeedElevation = report.LockQueryMayNeedElevation;
        owners = report.Locks;
        state = owners.Length > 0 ? ScanState.Occupied : report.Warnings.Length > 0 ? ScanState.Uncertain : ScanState.Clear;
        ProcessList.ItemsSource = owners.Select(p => new LocksmithRow(p)).ToArray();
        var range = report.LockQueryPartial ? T("已优先列出确认的占用，完整检测可检查其余文件。", "Confirmed locks are listed first. Run a full check for remaining files.") : "";
        Message(string.Join(Environment.NewLine, new[] { range, feedback }.Concat(report.Warnings.Take(2)).Where(s => s.Length > 0)));
        Render();
    }

    private void SetBoard(string key, bool run)
    {
        if (Surface.Resources[key] is not Storyboard board) return;
        if (run) board.Begin(); else board.Stop();
    }

    private void StopAllAnimations()
    {
        SetBoard("ScanPulseStoryboard", false);
        SetBoard("OrbitSpinStoryboard", false);
        SetBoard("LensDriftStoryboard", false);
        SetBoard("ShackleStoryboard", false);
        SetBoard("ShimmerBarStoryboard", false);
        SetBoard("DotPulseStoryboard", false);
        SetBoard("ClearedPopStoryboard", false);
        StatusDot.Opacity = PillDot.Opacity = 1;
        StateBadgeTransform.ScaleX = StateBadgeTransform.ScaleY = 1;
        lastAnimatedState = ScanState.Uncertain;
    }

    private void UpdateAnimations(ScanState next)
    {
        if (lastAnimatedState == next) return;
        lastAnimatedState = next;
        bool reading = next == ScanState.Reading, unlocking = next == ScanState.Unlocking, active = reading || unlocking;
        SetBoard("ScanPulseStoryboard", active);
        SetBoard("OrbitSpinStoryboard", active);
        SetBoard("ShimmerBarStoryboard", active);
        SetBoard("DotPulseStoryboard", active);
        SetBoard("LensDriftStoryboard", reading);
        SetBoard("ShackleStoryboard", unlocking);
        if (!active)
        {
            StatusDot.Opacity = PillDot.Opacity = 1;
        }
        if (next == ScanState.Clear)
        {
            SetBoard("ClearedPopStoryboard", true);
        }
        else
        {
            SetBoard("ClearedPopStoryboard", false);
            StateBadgeTransform.ScaleX = StateBadgeTransform.ScaleY = 1;
        }
    }

    private void Render()
    {
        bool occupied = state == ScanState.Occupied, clear = state == ScanState.Clear, uncertain = state == ScanState.Uncertain;
        bool reading = state == ScanState.Reading, unlocking = state == ScanState.Unlocking, active = reading || unlocking;
        bool light = Surface.RequestedTheme == ElementTheme.Light;
        Status.Text = occupied ? string.Format(T("发现 {0} 个占用", "{0} locking process(es)"), owners.Length)
            : clear ? T("当前未检出占用", "No locks found")
            : uncertain ? T("检测范围受限", "Limited inspection")
            : unlocking ? T("正在解锁…", "Unlocking…")
            : T("正在检测…", "Checking…");
        int warnRgb = light ? 0xA6651A : 0xE8B86D;
        int okRgb = light ? 0x287046 : 0x8CE0AE;
        int rgb = clear ? okRgb : warnRgb;
        static Windows.UI.Color Hex(int c, byte alpha) => Windows.UI.Color.FromArgb(alpha, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
        var solidBrush = new SolidColorBrush(Hex(rgb, 255));
        var warnBrush = new SolidColorBrush(Hex(warnRgb, 255));
        var okBrush = new SolidColorBrush(Hex(okRgb, 255));
        var softBrush = new SolidColorBrush(Hex(rgb, 30));
        var ringBrush = new SolidColorBrush(Hex(rgb, 78));

        Status.Foreground = StateIcon.Foreground = solidBrush;
        StatusDot.Background = PillDot.Background = solidBrush;
        Chip.Background = StateBadge.Background = softBrush;
        StateBadge.Width = StateBadge.Height = clear ? 64 : 48;
        StateBadge.CornerRadius = clear ? new CornerRadius(32) : new CornerRadius(16);
        StateBadge.BorderBrush = clear ? ringBrush : new SolidColorBrush(Hex(rgb, 0));

        PulseRing1.Stroke = PulseRing2.Stroke = ringBrush;
        PulseRing1.Visibility = PulseRing2.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        OrbitalCanvas.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        OrbitArcAmber.Stroke = warnBrush;
        OrbitArcGreen.Stroke = okBrush;
        OrbitArcGreen.Visibility = unlocking ? Visibility.Visible : Visibility.Collapsed;

        LensCircle.Stroke = LensHandle.Stroke = warnBrush;
        UnlockBody.Stroke = ShacklePath.Stroke = warnBrush;
        UnlockDot.Fill = warnBrush;
        ClearedBody.Stroke = ClearedShackle.Stroke = ClearedCheckPath.Stroke = okBrush;

        MagnifierVector.Visibility = reading ? Visibility.Visible : Visibility.Collapsed;
        UnlockVector.Visibility = unlocking ? Visibility.Visible : Visibility.Collapsed;
        ClearedVector.Visibility = clear ? Visibility.Visible : Visibility.Collapsed;
        StateIcon.Visibility = uncertain ? Visibility.Visible : Visibility.Collapsed;
        StateIcon.Glyph = "\uEA18";

        ActivityBarTrack.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        var grad = new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5) };
        grad.GradientStops.Add(new GradientStop { Color = Hex(warnRgb, 0), Offset = 0 });
        if (unlocking)
        {
            grad.GradientStops.Add(new GradientStop { Color = Hex(warnRgb, 255), Offset = 0.35 });
            grad.GradientStops.Add(new GradientStop { Color = Hex(okRgb, 255), Offset = 0.72 });
            grad.GradientStops.Add(new GradientStop { Color = Hex(okRgb, 0), Offset = 1 });
        }
        else
        {
            grad.GradientStops.Add(new GradientStop { Color = Hex(warnRgb, 255), Offset = 0.5 });
            grad.GradientStops.Add(new GradientStop { Color = Hex(warnRgb, 0), Offset = 1 });
        }
        ActivityBarThumb.Background = grad;

        ActivityPill.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        ActivityPillText.Text = unlocking
            ? (activeDetail.Length > 0 ? string.Format(T("{0} · 释放中", "{0} · releasing"), activeDetail) : T("正在释放文件句柄", "Releasing file handles"))
            : T("查询系统句柄表中", "Querying system handles");
        UpdateAnimations(state);

        EmptyState.Visibility = occupied ? Visibility.Collapsed : Visibility.Visible;
        ProcessList.Visibility = occupied ? Visibility.Visible : Visibility.Collapsed;
        StateTitle.Text = clear ? T("当前未检出占用", "No locking processes found")
            : uncertain ? (mayNeedElevation ? T("当前权限下未发现占用程序", "No locks found with current permissions") : T("未能完整检测所选项目", "Could not inspect all selected items"))
            : unlocking ? T("正在解除文件占用…", "Unlocking files…")
            : T("正在检查占用程序…", "Checking locking processes…");
        StateHint.Text = clear ? T("未发现持有这些文件的程序，可以继续移动或重命名。", "No processes hold these files. You can move or rename them now.")
            : uncertain ? (mayNeedElevation ? T("如仍无法移动文件，可用管理员权限重新查询；部分系统句柄可能无法识别。", "If files are still locked, recheck as administrator. Some system handles may not be visible.") : T("请核对下方原因，确认目标仍存在后重新检测。", "Check the reason below and verify the target still exists before rechecking."))
            : unlocking ? T("正在安全关闭占用进程并复核文件句柄释放状态。", "Closing locking processes gracefully and rechecking file handles.")
            : T("正在通过 Windows Restart Manager 查询所选项目。", "Querying selected items via Windows Restart Manager.");
        ElevateLink.Visibility = clear && !elevatedScan ? Visibility.Visible : Visibility.Collapsed;
        FooterHint.Text = occupied && stillOpen.Length > 0 ? T("仍有占用，可先保存并从托盘退出", "Still locked. Save your work or exit from the tray.")
            : occupied ? T("先关闭窗口，保留保存工作的机会", "Close windows first to preserve unsaved work.")
            : clear ? ""
            : unlocking ? T("正在等待进程优雅退出，避免数据丢失", "Waiting for processes to exit safely.")
            : T("仅查询，不自动结束系统服务", "Query only; system services are never ended automatically.");
        RevealButton.Visibility = clear ? Visibility.Visible : Visibility.Collapsed;
        RecycleButton.Visibility = clear && !forMigration ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.Content = partialScan ? T("完整检测", "Full check") : T("重新检测", "Recheck");
        Primary.Content = occupied && stillOpen.Length > 0 ? string.Format(T("结束剩余 {0} 个进程…", "End {0} remaining…"), stillOpen.Length) :
            occupied ? (partialScan ? T("温和关闭已列出项", "Close listed") : T("全部温和关闭", "Close all"))
            : clear ? T("完成（关闭）", "Done (close)")
            : T("以管理员身份重检", "Recheck as admin");
        Primary.Visibility = active || (uncertain && (elevatedScan || !mayNeedElevation)) ? Visibility.Collapsed : Visibility.Visible;
        Primary.IsEnabled = !busy && (!occupied || owners.Any(p => p.CanClose));
        RecycleButton.IsEnabled = RefreshButton.IsEnabled = RevealButton.IsEnabled = ElevateLink.IsEnabled = ProcessList.IsEnabled = !busy;
    }

    private async Task WorkAsync(Func<Task> action)
    {
        if (busy || closed) return;
        busy = true;
        Message("");
        Render();
        try { await action(); }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception e)
        {
            if (!closed) { if (state is ScanState.Reading or ScanState.Unlocking) state = owners.Length > 0 ? ScanState.Occupied : ScanState.Uncertain; activeDetail = ""; Message(e.Message); }
        }
        finally { busy = false; if (!closed) Render(); }
    }

    private void Message(string text)
    {
        Feedback.Text = text;
        Feedback.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(Feedback, text);
    }

    private async Task<bool> ConfirmAsync(string title, string subtitle, IReadOnlyList<string> items, string accept, bool danger)
    {
        return await Controls.BentoDialog.ConfirmAsync(Surface, new Controls.BentoConfirmOptions
        {
            Title = title,
            Subtitle = subtitle,
            Glyph = danger ? "\uE7BA" : "\uE74D",
            Danger = danger,
            Badges = items.Count > 0 ? [new Controls.BentoDialogBadge(T($"{items.Count:N0} 项", $"{items.Count:N0} item(s)"))] : null,
            Items = items,
            PrimaryText = accept
        }) && !closed;
    }

    private async Task CloseOwnersAsync(CleanupLock[] selected, bool terminate)
    {
        if (selected.Length == 0) return;
        if (terminate)
        {
            var title = selected.Length == 1
                ? string.Format(T("结束「{0}」？", "End \"{0}\"?"), selected[0].Name)
                : string.Format(T("结束这 {0} 个仍在占用的进程？", "End {0} locking processes?"), selected.Length);
            var list = selected.Select(p => $"{p.Name} · PID {p.ProcessId}").ToArray();
            if (!await ConfirmAsync(title, T("强制结束进程可能导致未保存的工作丢失。", "Force-ending processes may cause unsaved work to be lost."), list, T("确认结束", "End process"), danger: true)) return;
        }
        state = ScanState.Unlocking;
        activeDetail = selected.Length == 1 ? $"{selected[0].Name} (PID {selected[0].ProcessId})" : T($"共 {selected.Length} 个占用进程", $"{selected.Length} locking processes");
        Render();
        var started = Stopwatch.GetTimestamp();
        await LocksmithActions.CloseAndRecheckAsync(targets, selected, terminate, elevatedScan, RunAsync, async (elevated, feedback, quick) =>
        {
            if (Controls.WorkspaceMotion.Enabled)
            {
                var remain = 550 - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (remain > 25) await Task.Delay(remain, stop);
            }
            activeDetail = "";
            await ScanAsync(elevated, feedback, quick);
        });
        if (!terminate)
        {
            var requested = selected.Select(p => (p.ProcessId, p.StartTime)).ToHashSet();
            stillOpen = owners.Where(p => p.CanClose && requested.Contains((p.ProcessId, p.StartTime))).ToArray();
        }
    }

    private async Task RecycleAsync()
    {
        var plan = (await RunAsync(new(CleanupOperation.PlanFiles) { Paths = targets })).Plan ?? throw new IOException(T("未生成回收清单。", "Could not prepare the recycle list."));
        if (plan.Issues.Count > 0 || plan.Roots.Count == 0)
            throw new IOException(string.Join(Environment.NewLine, plan.Issues.Select(i => i.Path + " · " + i.Message).DefaultIfEmpty(T("没有可回收的项目。", "No items can be recycled."))));
        if (!await ConfirmAsync(T("确认移入回收站？", "Move to Recycle Bin?"), T("所选项目将移入 Windows 回收站，可随时还原。", "Selected items will move to the Windows Recycle Bin."),
            plan.Roots.Select(r => r.Path).ToArray(), T("移入回收站", "Move to Recycle Bin"), danger: false)) return;
        var result = await RunAsync(new(CleanupOperation.RunFiles) { Plan = plan, Method = CleanupMethod.Recycle });
        var done = result.Results.Where(r => r.Status == CleanupStatus.Succeeded).SelectMany(r => r.RemovedPaths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        targets = targets.Where(p => !done.Contains(p)).ToArray();
        if (targets.Length == 0) { Close(); return; }
        ShowTargets();
        await ScanAsync(elevatedScan, string.Join(Environment.NewLine, result.Results.Where(r => r.Status != CleanupStatus.Succeeded).Select(r => r.Message)), quick: false);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs args) => await WorkAsync(() => ScanAsync(elevatedScan, quick: false));
    private async void Elevate_Click(object sender, RoutedEventArgs args) => await WorkAsync(() => ScanAsync(true, quick: false));
    private async void CloseOne_Click(object sender, RoutedEventArgs args) => await WorkAsync(() => CloseOwnersAsync([(CleanupLock)((Button)sender).Tag], false));
    private async void EndOne_Click(object sender, RoutedEventArgs args) => await WorkAsync(() => CloseOwnersAsync([(CleanupLock)((Button)sender).Tag], true));
    private async void Recycle_Click(object sender, RoutedEventArgs args)
    {
        if (state == ScanState.Clear && !forMigration) await WorkAsync(RecycleAsync);
    }

    private Task Done()
    {
        Close();
        return Task.CompletedTask;
    }

    private async void Primary_Click(object sender, RoutedEventArgs args) => await WorkAsync(() => state switch
    {
        ScanState.Occupied when stillOpen.Length > 0 => CloseOwnersAsync(stillOpen, true),
        ScanState.Occupied => CloseOwnersAsync(owners.Where(p => p.CanClose).ToArray(), false),
        ScanState.Clear => Done(),
        _ => ScanAsync(true, quick: false)
    });
    private void Process_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (busy || sender is not FrameworkElement { DataContext: LocksmithRow row } target) return;
        e.Handled = true;
        var path = row.Item.ExecutablePath;
        var menu = new MenuFlyout();
        Add(T("定位程序", "Show program in Explorer"), () =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }), path.Length > 0);
        Add(T("复制路径", "Copy path"), () => Copy(path), path.Length > 0);
        Add(T("复制 PID", "Copy PID"), () => Copy(row.Item.ProcessId.ToString()), true);
        menu.ShowAt(target, e.GetPosition(target));

        static void Copy(string value)
        {
            var data = new DataPackage();
            data.SetText(value);
            Clipboard.SetContent(data);
        }

        void Add(string label, Action action, bool enabled)
        {
            var item = new MenuFlyoutItem { RequestedTheme = Surface.ActualTheme, Text = label, IsEnabled = enabled };
            item.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception error) { Message(error.Message); }
            };
            menu.Items.Add(item);
        }
    }

    private void Reveal_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            foreach (var group in targets.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{group.First()}\"") { UseShellExecute = true });
        }
        catch (Exception e) { Message(e.Message); }
    }

    private async void Icon_Loaded(object sender, RoutedEventArgs args)
    {
        if (sender is not Image { Tag: string path } image || path.Length == 0) return;
        await Controls.ShellIconLoader.LoadIntoAsync(image, path, () => !closed && Equals(image.Tag, path), stop);
    }
}
