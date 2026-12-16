using System.Diagnostics;
using System.Reflection;
using FileAssistant.App.Features.Locksmith;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using MainApp = FileAssistant.App.App;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private async Task CheckLocksmith(WorkspacePage workspace)
    {
        var holderExe = Environment.GetEnvironmentVariable("FILEKITE_LOCK_HOLDER")!;
        Require(File.Exists(holderExe), "Missing isolated lock fixture executable.");
        var type = typeof(MainApp);
        await Preferences.UpdateAsync(s => s with { Language = InterfaceLanguage.SimplifiedChinese, Mode = AppearanceMode.Light, PrewarmIndex = false, CheckUpdatesAtStartup = false });
        type.GetMethod("InstallDesktopShell", InstancePrivate)!.Invoke(this, null);
        string hive = ExplorerMenuRegistration.IsolatedKey(profile);
        var sample = Path.Join(profile, "locksmith-sample.txt");
        var trayFolder = Path.Join(profile, "tray-folder");
        var trayFile = Path.Join(trayFolder, "locksmith-sample.txt");
        var protectedFile = Path.Join(profile, "protected-owner.txt");
        File.WriteAllText(sample, "private fixture");
        File.WriteAllText(protectedFile, "private fixture");
        Process? child = null;
        var windows = (HashSet<LocksmithWindow>)type.GetField("locksmithWindows", InstancePrivate)!.GetValue(this)!;
        var dispatch = type.GetMethod("DispatchExplorerAsync", InstancePrivate)!;
        async Task<LocksmithWindow> Open(params string[] paths)
        {
            await (Task)dispatch.Invoke(this, [new ExplorerActivation(ExplorerAction.Unlock, paths)])!;
            Require(!Window.AppWindow.IsVisible, "Unlock restored the main window.");
            return windows.Single();
        }
        var trayHolders = new List<Process>();
        async Task<Process> Hold(bool ignoreClose = false)
        {
            var psi = new ProcessStartInfo(holderExe) { UseShellExecute = false };
            psi.ArgumentList.Add(ignoreClose ? "--locksmith-tray-holder" : "--locksmith-holder"); psi.ArgumentList.Add(ignoreClose ? trayFile : sample);
            var p = Process.Start(psi)!;
            await Until(() => { p.Refresh(); return !p.HasExited && p.MainWindowHandle != 0; }, "Holder did not open its window.");
            return p;
        }
        async Task Confirm(FrameworkElement root, bool accept)
        {
            var dialog = await WaitDialog(root);
            var button = Elements(dialog).OfType<Button>().Single(b => b.Name == (accept ? "PrimaryButton" : "CloseButton"));
            InvokeButton(button);
        }
        try
        {
            var opening = workspace.OpenSettingsAsync(initialPage: "general");
            var settings = await Opened(workspace, opening);
            var toggle = WithName<ToggleSwitch>(settings, "资源管理器右键菜单");
            toggle.IsOn = true;
            await Until(() => Preferences.Current.ExplorerMenu, "Context menu failed to enable.");
            Expander CurrentExpander() => Elements(settings).OfType<Expander>().Single(e => AutomationProperties.GetAutomationId(e) == "ExplorerCommands");
            var expander = CurrentExpander();
            expander.IsExpanded = true;
            await Settle(settings);
            CheckBox UnlockCheck() => Elements(expander).OfType<CheckBox>().Single(e => AutomationProperties.GetAutomationId(e) == "ExplorerUnlock");
            Require(Elements(expander).OfType<CheckBox>().Count(i => i.IsChecked == true) == ExplorerMenuCatalog.Commands.Length,
                "The default Explorer settings did not enable all available commands.");
            InvokeButton(UnlockCheck());
            await Until(() => !Preferences.Current.ExplorerItems.HasFlag(ExplorerMenuItems.Unlock), "Unticking Unlock did not save.");
            using (var verbs = Registry.CurrentUser.OpenSubKey(hive + @"\FileKite.Menu.File\shell")!)
                Require(!verbs.GetSubKeyNames().Any(k => k.EndsWith("unlock")), "Unchecked verb remained in registry.");
            foreach (var mode in new[] { AppearanceMode.Light, AppearanceMode.Dark })
            {
                await Preferences.UpdateAsync(s => s with { Mode = mode });
                await Until(() => CurrentExpander().IsExpanded, "Changing theme collapsed Explorer command choices.");
                expander = CurrentExpander();
                await Settle(expander);
                expander.StartBringIntoView();
                await Settle(expander);
                await SavePng(Probe.Part<Grid>(settings, "DialogLayout"), "explorer-settings-" + mode);
            }
            InvokeButton(UnlockCheck());
            await Until(() => Preferences.Current.ExplorerItems == ExplorerMenuItems.All, "Re-enabling the verb failed.");
            WithName<ToggleSwitch>(settings, "资源管理器右键菜单").IsOn = false;
            await Until(() => !Preferences.Current.ExplorerMenu, "Menu failed to uninstall.");
            using (var left = Registry.CurrentUser.OpenSubKey(hive)) Require(left is null, "Registry leftovers.");
            settings.Hide(); await opening;
            async Task Dispatch(ExplorerAction action, params string[] paths) =>
                await (Task)dispatch.Invoke(this, [new ExplorerActivation(action, paths)])!;
            string CurrentModule() => (string)typeof(WorkspacePage).GetField("currentPage", InstancePrivate)!.GetValue(workspace)!;
            var location = Directory.CreateDirectory(Path.Join(profile, "menu-location")).FullName;
            await Dispatch(ExplorerAction.Search, location);
            Require(CurrentModule() == "search" && Search.Folder == location, "Search scope was not set.");
            await Dispatch(ExplorerAction.Create, location);
            Require(CurrentModule() == "naming" && Naming.IsCreate && Naming.Destination == location, "Creation destination was not set.");
            await Dispatch(ExplorerAction.Organize, sample, protectedFile);
            Require(CurrentModule() == "organize" && CopyInput.TotalReferenceCount == 2, "Organize did not import the full selection.");
            await Dispatch(ExplorerAction.Duplicates, location);
            var duplicates = typeof(WorkspacePage).GetField("duplicatePanel", InstancePrivate)!.GetValue(workspace)!;
            Require(CurrentModule() == "duplicates" && (string?)duplicates.GetType().GetField("scopePath", InstancePrivate)!.GetValue(duplicates) == location,
                "Duplicate search did not receive the directory.");
            Window.AppWindow.Hide();

            child = await Hold();
            using var own = new FileStream(protectedFile, FileMode.Open, FileAccess.Read, FileShare.Read);
            var menu = await Open(sample, protectedFile);
            var root = (FrameworkElement)menu.Content;
            T Part<T>(string name) where T : FrameworkElement => (T)root.FindName(name);
            Button Action(string caption, int pid) => Elements(Part<ItemsControl>("ProcessList")).OfType<Button>()
                .Single(b => Equals(b.Content, caption) && b.Tag is CleanupLock l && l.ProcessId == pid);
            string Status() => Part<TextBlock>("Status").Text;
            bool Ready() => Part<ItemsControl>("ProcessList").IsEnabled;
            await Until(() => Status().Contains("2 个占用") && Ready(), "Expected two actual process owners.", 35);
            await Settle(root);
            Require(!Action("结束", Environment.ProcessId).IsEnabled && !Action("关闭窗口", Environment.ProcessId).IsEnabled, "Protected owner was actionable.");
            var fixtureLock = (CleanupLock)Action("结束", child.Id).Tag;
            var realService = (ICleanupService)type.GetProperty("FileLockService", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
            var stale = await realService.RunAsync(new(CleanupOperation.CloseLocks) { Paths = [sample],
                Locks = [fixtureLock with { StartTime = fixtureLock.StartTime - 1 }], Terminate = true }, false, null, default);
            Require(!child.HasExited && stale.Results.Single().Status == CleanupStatus.Failed, "A stale PID/start-time pair was accepted.");
            foreach (var mode in new[] { AppearanceMode.Dark, AppearanceMode.Light })
            {
                await Preferences.UpdateAsync(s => s with { Mode = mode });
                await Settle(root);
                await SavePng(root, "locksmith-busy-" + mode, nativeClientWindow: WinRT.Interop.WindowNative.GetWindowHandle(menu));
            }
            var pid = child.Id;
            InvokeButton(Action("关闭窗口", pid));
            await Until(() => child.HasExited && Status().Contains("1 个占用") && Ready(), "WM_CLOSE or recheck failed.", 35);
            child.Dispose(); child = null;
            child = await Hold();
            InvokeButton(Part<Button>("RefreshButton"));
            await Until(() => Status().Contains("2 个占用") && Ready(), "Bulk-close fixture missing.", 35);
            InvokeButton(Part<Button>("Primary"));
            await Until(() => child.HasExited && Status().Contains("1 个占用") && Ready(), "Bulk close did not preserve the protected owner.", 35);
            child.Dispose(); child = null;
            own.Dispose();
            child = await Hold(); pid = child.Id;
            InvokeButton(Part<Button>("RefreshButton"));
            await Until(() => Ready() && Elements(root).OfType<Button>().Any(b => b.Tag is CleanupLock l && l.ProcessId == pid), "Replacement PID missing.", 35);
            InvokeButton(Action("结束", pid));
            await Confirm(root, false);
            await Until(Ready, "Confirmation did not close.");
            Require(!child.HasExited, "Cancelling terminate killed the fixture.");
            InvokeButton(Action("结束", pid));
            await Confirm(root, true);
            await Until(() => child.HasExited && Status() == "当前未检出占用" && Ready(), "Force-close or zero-owner recheck failed.", 35);
            Require(Part<Button>("ElevateLink").Visibility == Visibility.Visible, "Read-only recheck not offered.");
            menu.Close();
            Directory.CreateDirectory(trayFolder);
            File.WriteAllText(trayFile, "held by six processes");
            for (int i = 0; i < 160; i++) File.WriteAllText(Path.Join(trayFolder, $"data-{i}.txt"), "");
            for (int i = 0; i < 6; i++) trayHolders.Add(await Hold(ignoreClose: true));
            var timer = Stopwatch.StartNew();
            menu = await Open(trayFolder);
            root = (FrameworkElement)menu.Content;
            await Until(() => Status().Contains("6 个占用") && Ready(), "Six tray owners missing.", 35);
            long detectMs = timer.ElapsedMilliseconds;
            Require(Equals(Part<Button>("RefreshButton").Content, "完整检测"), "Quick positive result did not offer full coverage.");
            timer.Restart();
            InvokeButton(Part<Button>("Primary"));
            await Until(() => Ready() && Equals(Part<Button>("Primary").Content, "结束剩余 6 个进程…"), "Gentle close did not expose the six survivors.", 35);
            var gentleMs = timer.ElapsedMilliseconds;
            InvokeButton(Part<Button>("Primary"));
            await Confirm(root, false);
            await Until(Ready, "Batch confirmation did not close.");
            Require(trayHolders.All(p => !p.HasExited), "Cancelling batch terminate changed a process.");
            InvokeButton(Part<Button>("Primary"));
            await Confirm(root, true);
            timer.Restart();
            await Until(() => trayHolders.All(p => p.HasExited) && Status() == "当前未检出占用" && Ready(), "Confirmed batch release failed.", 35);
            var releaseMs = timer.ElapsedMilliseconds;
            File.Move(trayFile, trayFile + ".moved");
            Directory.Move(trayFolder, trayFolder + ".moved");
            evidence.Add(new { trayOwners = 6, folderFiles = 161, detectMs, gentleMs, releaseMs, renamedFileAndFolder = true });
            menu.Close();
            menu = await Open(sample, protectedFile);
            root = (FrameworkElement)menu.Content;
            await Until(() => Status() == "当前未检出占用" && Ready(), "Cleared originals were not ready.", 35);
            await Settle(root);
            await SavePng(root, "locksmith-clear", nativeClientWindow: WinRT.Interop.WindowNative.GetWindowHandle(menu));
            Require(Equals(Part<Button>("Primary").Content, "完成（关闭）") && Part<Button>("RefreshButton").Visibility == Visibility.Visible, "Missing safe clear actions.");
            InvokeButton(Part<Button>("RecycleButton"));
            await Confirm(root, false);
            await Until(Ready, "Recycle cancellation did not settle.");
            Require(File.Exists(sample) && File.Exists(protectedFile), "Recycle cancellation changed target files.");
            InvokeButton(Part<Button>("RecycleButton"));
            await Confirm(root, true);
            await Until(() => !File.Exists(sample) && !File.Exists(protectedFile) && windows.Count == 0, "Recycle did not remove the two isolated targets.", 35);
            var restricted = Directory.CreateDirectory(Path.Join(profile, "待检测文件夹")).FullName;
            using var directoryLock = HoldDirectory(restricted, 1, 3, 0, 3, 0x02000000, 0);
            Require(!directoryLock.IsInvalid, "Could not open the private directory fixture.");
            var dirReport = await realService.RunAsync(new(CleanupOperation.FindLocks) { Paths = [restricted] }, false, null, default);
            Require(dirReport.Locks.Any(p => p.ProcessId == Environment.ProcessId && !p.CanClose), "Directory-only holder was not identified and protected.");
            directoryLock.Dispose();
            var info = new DirectoryInfo(restricted);
            var originalAcl = info.GetAccessControl();
            var acl = info.GetAccessControl();
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(identity.User!,
                System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny));
            info.SetAccessControl(acl);
            var serviceSlot = type.GetProperty("FileLockService", BindingFlags.Static | BindingFlags.NonPublic)!;
            var originalService = (ICleanupService)serviceSlot.GetValue(null)!;
            var audit = new ElevationAudit(originalService);
            serviceSlot.SetValue(null, audit);
            LocksmithWindow uncertain;
            try
            {
                uncertain = await Open(restricted);
                root = (FrameworkElement)uncertain.Content;
                await Until(() => Status() == "检测范围受限" && Ready(), "Partial query was reported as unlocked.", 35);
            }
            finally
            {
                serviceSlot.SetValue(null, originalService);
                info.SetAccessControl(originalAcl);
            }
            Require(Equals(Part<Button>("Primary").Content, "以管理员身份重检") && Part<Button>("Primary").Visibility == Visibility.Visible &&
                Part<Button>("RevealButton").Visibility == Visibility.Collapsed, "Wrong limited-access actions.");
            await SavePng(root, "locksmith-limited", nativeClientWindow: WinRT.Interop.WindowNative.GetWindowHandle(uncertain));
            InvokeButton(Part<Button>("Primary"));
            await Until(() => audit.Elevated.Count > 0 && Ready(), "The admin recheck did not request elevation.");
            Require(audit.Elevated.SequenceEqual([CleanupOperation.FindLocks]), "The elevated action requested mutations.");
            Require(await TargetedKeyAsync(0x1B, 0, () => windows.Count == 0), "Esc did not close the independent window.");
            evidence.Add(new { isolatedRegistration = true, defaultVerbs = 9, protectedOwner = true, realGentleClose = true, forceCancel = true,
                realForceClose = true, bulkGentleOnly = true, recheckOwners = 0, recycledFiles = 2, hiddenMain = true, esc = true,
                adminRequest = "FindLocks only, intercepted before UAC", explorerRouting = "search/create/organize/duplicates/unlock" });
        }
        finally
        {
            foreach (var win in windows.ToArray()) win.Close();
            if (child != null) { if (!child.HasExited) child.Kill(); child.Dispose(); }
            foreach (var holder in trayHolders) { if (!holder.HasExited) holder.Kill(); holder.Dispose(); }
            ExplorerMenuRegistration.Apply(false, Environment.ProcessPath!, profile);
        }
    }

    private sealed class ElevationAudit(ICleanupService real) : ICleanupService
    {
        public List<CleanupOperation> Elevated { get; } = [];
        public Task<CleanupResponse> RunAsync(CleanupRequest request, bool elevated, IProgress<CleanupProgress>? progress, CancellationToken token)
        {
            if (!elevated) return real.RunAsync(request, false, progress, token);
            Elevated.Add(request.Operation);
            return Task.FromResult(new CleanupResponse { Warnings = ["Private desktop UAC boundary"] });
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle HoldDirectory(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
}
