using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using FileAssistant.App.Features.FloatingSearch;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Settings;
using FileAssistant.Indexing.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckIndexedMemory(SharedIndexEngine index)
    {
        await index.SynchronizeAsync();
        await Preferences.UpdateAsync(s => s with { LauncherDefault = LauncherFilter.Documents });
        var type = typeof(MainApp);
        var field = type.GetField("launcher", InstancePrivate)!;
        type.GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        try
        {
            Window.AppWindow.Hide();
            await (Task)type.GetMethod("ReleaseStartupBuffersAsync", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [Task.CompletedTask, Task.CompletedTask, CancellationToken.None])!;
            Require(field.GetValue(this) is null, "Premature floating window.");
            await SamplePrivate("unawakened", 0);
            await SearchAndHide();
            await Until(() => field.GetValue(this) is null, "The floating window was retained.", 28);
            await Task.Delay(1800);
            await SamplePrivate("reclaimed", 0);
        }
        finally
        {
            (type.GetField("trayDrop", InstancePrivate)?.GetValue(this) as IDisposable)?.Dispose();
            (type.GetField("shell", InstancePrivate)?.GetValue(this) as IDisposable)?.Dispose();
        }
        async Task SearchAndHide()
        {
            SendWaveMessage(WindowHandle, 0x0312, (int)ShortcutAction.GlobalSearch + 101, 0);
            await Until(() => field.GetValue(this) is LauncherWindow w && w.AppWindow.IsVisible, "Floating search unavailable.");
            var popup = (LauncherWindow)field.GetValue(this)!;
            var view = (FrameworkElement)popup.Content;
            var query = (TextBox)view.FindName("Query"); var list = (ListView)view.FindName("Results");
            await Until(()=>query.IsLoaded && query.XamlRoot is not null,"Launcher input was not loaded.");
            query.Text = "single-";
            try
            {
                await Until(() => list.Items.Count == 80 && list.Items.OfType<LauncherRow>().All(r => r.Name.StartsWith("single-")), "Indexed page incomplete.", 30);
            }
            catch (TimeoutException)
            {
                var status = ((TextBlock)view.FindName("Status")).Text;
                Log($"Indexed page home={typeof(LauncherWindow).GetField("home",InstancePrivate)!.GetValue(popup)}, searchTask={typeof(LauncherWindow).GetField("shortcuts",InstancePrivate)!.GetValue(popup)}, source={list.ItemsSource?.GetType().Name}: visible={popup.AppWindow.IsVisible}, scope={((TextBlock)view.FindName("FilterName")).Text}, query={query.Text}, rows={list.Items.Count}, status={status}");
                throw;
            }
            await Task.Delay(1000);
            await SamplePrivate("searching", list.Items.Count);
            SendWaveMessage(WindowHandle, 0x0312, (int)ShortcutAction.GlobalSearch + 101, 0);
            await Until(() => !popup.AppWindow.IsVisible, "Hotkey did not dismiss the popup.");
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct MemoryCounters
    {
        public uint Size, Faults;
        public nuint PeakWorking, Working, PagedPeak, Paged, NonPagedPeak, NonPaged, Pagefile, PeakPagefile, Committed, PrivateWorking, Shared;
    }
    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(nint process, ref MemoryCounters result, uint size);

    private static async Task SamplePrivate(string state, int rows)
    {
        using var process = Process.GetCurrentProcess();
        for (int sample = 0; sample < 3; sample++)
        {
            var info = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            Require(GetProcessMemoryInfo(process.Handle, ref info, info.Size) && info.PrivateWorking > 0, "Private working set unavailable.");
            evidence.Add(new { state, sample, rows, privateWorkingBytes = (ulong)info.PrivateWorking, privateCommitBytes = (ulong)info.Committed });
            await Task.Delay(250);
        }
    }
}
