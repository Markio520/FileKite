using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Tray;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckFocusPause(WorkspacePage workspace)
    {
        var type = typeof(MainApp);
        var defaults = new ShortcutFocusSettings();
        await Preferences.UpdateAsync(s => s with { ShortcutFocus = defaults, Mode = AppearanceMode.Light, Language = InterfaceLanguage.SimplifiedChinese,
            CheckUpdatesAtStartup = false, Wheel = new() { Trigger = WheelTrigger.AltQ },
            Shortcuts = s.Shortcuts with { ToggleWindow = "Ctrl+Shift+F23", GlobalSearch = "Ctrl+Shift+F24" } });
        type.GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        var shell = (DesktopShell)type.GetField("shell", InstancePrivate)!.GetValue(this)!;
        Task Focus(ShortcutFocusSettings settings) => Preferences.UpdateAsync(s => s with { ShortcutFocus = settings });
        bool Free(uint modifiers = 0x4006, uint key = 0x86)
        {
            bool available = FocusRegister(WindowHandle, 0x6f03, modifiers, key);
            if (available) FocusUnregister(WindowHandle, 0x6f03);
            return available;
        }
        bool WheelFree() => Free(0x4001, 0x51);
        Require(!shell.HotkeysSuspended && !Free() && !WheelFree(), "The normal F23 or Alt+Q binding was not registered.");
        var manual = defaults.SetManualPause(true, PauseDuration.UntilResumed, DateTimeOffset.UtcNow);
        await Focus(manual);
        Require(shell.FocusPause == FocusPauseReason.Manual && Free() && WheelFree(), "Pausing did not release both hotkeys to Windows.");
        shell.SuspendHotkeys();
        await Focus(defaults);
        Require(shell.HotkeysSuspended && Free(), "Ending focus pause swallowed the recorder's shortcut.");
        shell.ResumeHotkeys();
        Require(!Free() && !WheelFree(), "Closing the recorder did not register both shortcuts.");
        await Focus(defaults with { Duration = PauseDuration.OneHour, ManualPause = true, ResumeAt = DateTimeOffset.UtcNow.AddMilliseconds(380) });
        Require(Free(), "The timed pause failed to release the hotkey.");
        await Until(() => !shell.HotkeysSuspended, "The one-shot timer did not resume the hotkeys.");
        Require(!Free(), "Resumed shortcut remained unregistered.");
        await Focus(defaults);
        Log("Windows hotkey ownership, recorder overlap and timed resume passed.");

        using var fixture = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--focus-window") { UseShellExecute = false })!;
        nint target = 0;
        try
        {
            string ready = Path.Join(profile, "focus-window-" + fixture.Id);
            await Until(() =>
            {
                try
                {
                    using var stream = File.Open(ready, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    if (!long.TryParse(reader.ReadToEnd(), out var handle)) return false;
                    target = (nint)handle;
                    return true;
                }
                catch (IOException) { return false; }
            }, "No private focus fixture HWND.");
            Require(GetWindowThreadProcessId(target, out var fixturePid) != 0 && fixturePid == fixture.Id, "Unexpected fixture window owner.");
            Log("Native fixture opened on private desktop.");
            await Focus(defaults with { PauseInFullscreen = false, ExcludedProcesses = [fixture.ProcessName] });
            Signal(1);
            await Until(() => shell.FocusPause == FocusPauseReason.ExcludedProcess, "Foreground WinEvent did not pause for the excluded app.");
            Require(Free() && WheelFree(), "Excluded-app hotkeys were still registered.");
            Log("Excluded foreground process released both registrations.");
            await Focus(defaults);
            Signal(2);
            await Until(() => shell.FocusPause == FocusPauseReason.Fullscreen, "Borderless fullscreen did not pause the shell.");
            Require(Free() && WheelFree(), "Full-screen hotkeys were still registered.");
            Log("Full-screen geometry released both registrations.");
            Signal(3);
            await Until(() => shell.FocusPause == FocusPauseReason.None, "Leaving fullscreen did not restore the shell.");
            Require(!Free() && !WheelFree(), "Exiting fullscreen did not restore the registrations.");
            Log("Leaving fullscreen restored both registrations.");
        }
        finally
        {
            if (target != 0) FocusPost(target, 0x0010, 0, 0);
            if (!fixture.HasExited)
            {
                try { await fixture.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (TimeoutException) { fixture.Kill(); await fixture.WaitForExitAsync(); }
            }
        }
        void Signal(int mode) => FocusPost(target, FocusTestMessage, mode, 0);

        await Focus(manual);
        Log("Opening the tray after the private foreground fixture exited.");
        SendWaveMessage(WindowHandle, 0x8000 + 61, 0, (1 << 16) | 0x007B);
        var trayField = type.GetField("trayMenu", InstancePrivate)!;
        await Until(() => trayField.GetValue(this) is TrayMenuWindow w && w.AppWindow.IsVisible, "Tray menu did not open.");
        var tray = (TrayMenuWindow)trayField.GetValue(this)!;
        var trayRoot = (FrameworkElement)tray.Content;
        await Until(() => trayRoot.IsLoaded, "Tray contents did not load.");
        await Settle(trayRoot);
        Log("Tray menu opened during manual pause.");
        Require(((TextBlock)trayRoot.FindName("IndexStatus")).Text == "免打扰", "Tray menu lost the active focus status.");
        Log("Invoking the actual tray settings action.");
        InvokeButton((Button)trayRoot.FindName("SettingsAction"));
        Log("Tray settings action returned.");
        await Until(() => SettingsDialog.IsOpen, "The paused tray did not open settings.");
        Require(trayField.GetValue(this) is null, "Settings opened before the hidden tray was retired.");
        Log("Settings dialog opened from the tray.");
        var dialog = (SettingsDialog)typeof(WorkspacePage).GetField("settingsDialog", InstancePrivate)!.GetValue(workspace)!;
        await Navigate(dialog, "shortcuts");
        Log("Shortcut settings page opened.");
        var disclosure = WithId<Expander>(dialog, "Settings.Focus.Exclusions");
        Require(!disclosure.IsExpanded, "The process exclusion list should open collapsed.");
        disclosure.IsExpanded = true;
        var pause = WithId<Button>(dialog, "Settings.Focus.Manual");
        InvokeButton(pause);
        await Until(() => !shell.HotkeysSuspended, "Settings resume action did not clear the manual pause.");
        Log("Settings resume restored hotkeys.");
        foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark })
        {
            await Preferences.UpdateAsync(s => s with { Mode = mode, Palette = mode == AppearanceMode.Light ? "sand" : "charcoal" });
            await Settle(dialog); await SavePng(Part<Grid>(dialog, "DialogLayout"), "focus-" + mode);
        }
        foreach (var (language, caption) in new[] { (InterfaceLanguage.TraditionalChinese, "暫停快速鍵"), (InterfaceLanguage.English, "Pause hotkeys") })
        {
            Log($"Switching the settings language to {language} with the tray hidden.");
            await Preferences.UpdateAsync(s => s with { Language = language });
            await Settle(dialog);
            Require(Equals(WithId<Button>(dialog, "Settings.Focus.Manual").Content, caption), $"Missing {language} focus control.");
        }
        dialog.Hide();
        await Until(() => !SettingsDialog.IsOpen, "The focus settings dialog did not close.");
        Log("Settings finished switching languages and closed.");
        var launcher = Path.Join(profile, "wheel action.cmd");
        var receipt = Path.Join(profile, "wheel-action-run.txt");
        File.WriteAllText(launcher, "@echo ran>>\"%~dp0wheel-action-run.txt\"\r\n");
        var action = WheelCatalog.FromPath(launcher);
        var run = type.GetMethod("RunWheelActionAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        await Focus(manual);
        SendWaveMessage(WindowHandle, 0x8000 + 61, 0, (1 << 16) | 0x007B);
        await Until(() => trayField.GetValue(this) is TrayMenuWindow current && current.AppWindow.IsVisible, "The localized tray did not reopen.");
        var localizedTray = (TrayMenuWindow)trayField.GetValue(this)!;
        Require(((TextBlock)((FrameworkElement)localizedTray.Content).FindName("IndexStatus")).Text == "Paused", "The reopened tray lost the localized pause status.");
        typeof(TrayMenuWindow).GetMethod("HideMenu", InstancePrivate)!.Invoke(localizedTray, null);
        await (Task)run.Invoke(null, [action])!;
        Require(!File.Exists(receipt), "A paused wheel action ran.");
        await Focus(defaults);
        await (Task)run.Invoke(null, [action])!;
        await Until(() => File.Exists(receipt) && File.ReadAllLines(receipt).Length == 1, "The resumed wheel action did not launch its bound file.");
        evidence.Add(new { registeredWithWindows = true, releasedWheelTrigger = true, guardedAction = true, excludedForeground = true,
            borderlessFullscreen = true, deadlineResumed = true, recordingOverlap = true, tray = true, languages = new[] { "zh-CN", "zh-TW", "en" } });
    }

    private const uint FocusTestMessage = 0x8000 + 337;
    private static int RunFocusWindow()
    {
        var desk = new StringBuilder(256);
        if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desk, 512, out _) ||
            !desk.ToString().StartsWith("FileAssistant-Test-", StringComparison.Ordinal)) return 2;
        var hwnd = FocusCreate(0x40000, "STATIC", "FileKite private foreground fixture", 0x90000000, 25, 25, 230, 140, 0, 0, 0, 0);
        if (hwnd == 0) return 3;
        string ready = Path.Join(Environment.GetEnvironmentVariable("FILEASSISTANT_PROFILE_DIRECTORY")!, "focus-window-" + Environment.ProcessId);
        File.WriteAllText(ready + ".tmp", hwnd.ToInt64().ToString());
        File.Move(ready + ".tmp", ready);
        using var timeout = new System.Threading.Timer(_ => FocusPost(hwnd, 0x0010, 0, 0), null, 45000, Timeout.Infinite);
        while (FocusGetMessage(out var message, 0, 0, 0) > 0)
        {
            if (message.Msg == FocusTestMessage)
            {
                int mode = (int)message.WParam;
                bool full = mode == 2;
                FocusPosition(hwnd, 0, full ? 0 : 25, full ? 0 : 25, full ? FocusMetric(0) : 230, full ? FocusMetric(1) : 140, 0x54);
                // The background test desktop is deliberately never switched to the physical
                // input desktop. Publish the same Windows accessibility event on that desktop.
                FocusNotify(mode == 1 ? 3u : 0x800Bu, hwnd, 0, 0);
            }
            else if (message.Msg == 0x10) break;
            else FocusDispatch(ref message);
        }
        FocusDestroy(hwnd);
        return 0;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FocusMessage { public nint Hwnd; public uint Msg; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("user32", EntryPoint="CreateWindowExW", CharSet=CharSet.Unicode)] private static extern nint FocusCreate(uint ex, string cls, string title, uint style, int x,int y,int w,int h,nint parent,nint menu,nint instance,nint param);
    [DllImport("user32", EntryPoint="DestroyWindow")] private static extern bool FocusDestroy(nint hwnd);
    [DllImport("user32", EntryPoint="SetWindowPos")] private static extern bool FocusPosition(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32", EntryPoint="GetSystemMetrics")] private static extern int FocusMetric(int metric);
    [DllImport("user32", EntryPoint="RegisterHotKey")] private static extern bool FocusRegister(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32", EntryPoint="UnregisterHotKey")] private static extern bool FocusUnregister(nint hwnd,int id);
    [DllImport("user32", EntryPoint="GetMessageW")] private static extern int FocusGetMessage(out FocusMessage msg,nint hwnd,uint min,uint max);
    [DllImport("user32", EntryPoint="DispatchMessageW")] private static extern nint FocusDispatch(ref FocusMessage msg);
    [DllImport("user32", EntryPoint="NotifyWinEvent")] private static extern void FocusNotify(uint evt,nint hwnd,int obj,int child);
    [DllImport("user32", EntryPoint="PostMessageW")] private static extern bool FocusPost(nint hwnd,uint msg,nint wp,nint lp);
}
