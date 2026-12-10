using System.Runtime.InteropServices;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckDoubleCtrlAsync()
    {
        var appType = typeof(MainApp);
        var defaults = new AppSettings();
        Require(!defaults.DoubleCtrlLauncher, "Double Ctrl should be off by default.");
        await Preferences.UpdateAsync(s => s with { DoubleCtrlLauncher = false });
        appType.GetMethod("ApplyDoubleCtrlPreferences", InstancePrivate)!.Invoke(this, null);
        Require(appType.GetField("doubleCtrlHook", InstancePrivate)!.GetValue(this) is null, "Optional double Ctrl was registered while off.");

        await Preferences.UpdateAsync(s => s with { DoubleCtrlLauncher = true });
        appType.GetMethod("ApplyDoubleCtrlPreferences", InstancePrivate)!.Invoke(this, null);
        var doubleCtrlHook = (DoubleCtrlHook)appType.GetField("doubleCtrlHook", InstancePrivate)!.GetValue(this)!;
        Require(doubleCtrlHook.IsActive, "The opt-in double Ctrl hook did not register.");
        var callback = typeof(DoubleCtrlHook).GetMethod("HookProc", InstancePrivate)!;
        var keyboard = Marshal.AllocHGlobal(32);
        try
        {
            Marshal.WriteInt32(keyboard, 0, 0xA2);
            Marshal.WriteInt32(keyboard, 8, 0);
            foreach (int message in new[] { 0x0100, 0x0101, 0x0100, 0x0101 })
                callback.Invoke(doubleCtrlHook, [0, (nint)message, keyboard]);
            var launcherField = appType.GetField("launcher", InstancePrivate)!;
            await Until(() => launcherField.GetValue(this) is Window { AppWindow.IsVisible: true }, "The double Ctrl callback did not open floating search.");
            var launcher = (Window)launcherField.GetValue(this)!;
            SendWaveMessage(WinRT.Interop.WindowNative.GetWindowHandle(launcher), 0x0010, 0, 0);
            await Until(() => launcherField.GetValue(this) is null, "The floating search window did not finish closing.");
        }
        finally { Marshal.FreeHGlobal(keyboard); }

        evidence.Add(new { optionalDoubleCtrlDefaultOff = true, doubleCtrlCallbackOpenedLauncher = true });
    }
}
