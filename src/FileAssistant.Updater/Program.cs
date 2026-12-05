using FileAssistant.Infrastructure.Updates;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Updater;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string title, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, ref byte disposition, uint size);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--cleanup")
        {
            try
            {
                string path = Path.GetFullPath(args[3]);
                string name = Path.GetFileNameWithoutExtension(path);
                if (!UpdatePackage.Names.Equals(Path.GetDirectoryName(path), Path.GetTempPath().TrimEnd('\\')) ||
                    !UpdatePackage.Names.Equals(Path.GetExtension(path), ".exe") || !name.StartsWith("FileKite-Updater-", StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name.Substring("FileKite-Updater-".Length), "N", out _)) return 1;
                Wait(args[1], args[2]);
                File.Delete(path);
                return 0;
            }
            catch { return 1; }
        }
        if (args.Length < 9 || !(args[0] == "--apply" || args[0] == "--elevated") ||
            !(args[8] == "--restart" || args[8] == "--no-restart")) return 2;
        bool elevated = args[0] == "--elevated";
        bool canRestart = false;
        string language = args[7];
        try
        {
            if (elevated)
            {
                string handshake = "Local\\FileKite-Update-" + Guid.ParseExact(args[1], "N").ToString("N");
                const EventWaitHandleRights rights = EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify;
                using var ready = EventWaitHandle.OpenExisting(handshake + "-ready", rights);
                using var commit = EventWaitHandle.OpenExisting(handshake + "-commit", rights);
                using var abort = EventWaitHandle.OpenExisting(handshake + "-abort", rights);
                PortableUpdate.Install(args[3], args[4], args[5], args[6], () =>
                {
                    ready.Set();
                    if (WaitHandle.WaitAny(new WaitHandle[] { commit, abort }, 60000) != 0)
                        throw new IOException("The update could not be activated.");
                });
                return 0;
            }
            Wait(args[1], args[2]);
            string identity = Path.GetFullPath(args[3]).TrimEnd('\\').ToUpperInvariant();
            using var sha = SHA256.Create();
            string key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "");
            using var mutex = new Mutex(false, "Global\\FileKite-Install-" + key);
            bool acquired;
            try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new IOException("Another update is in progress.");
            canRestart = true;
            try
            {
                void Activate()
                {
                    if (args[8] == "--restart") Start(PortableUpdate.Executable(args[3]), args.Skip(9).ToArray());
                    canRestart = false;
                }
                try { PortableUpdate.Install(args[3], args[4], args[5], args[6], Activate); }
                catch (UpdatePermissionException) { InstallElevated(args, Activate); }
            }
            finally { mutex.ReleaseMutex(); }
            DeleteCachedPackage(args[4], args[6], args[5]);
            return 0;
        }
        catch (Exception ex)
        {
            string prefix = Localize(language, "更新未完成。", "更新未完成。", "The update did not finish.");
            string detail = ex switch
            {
                TimeoutException => Localize(language, "纸鸢仍在运行。请等待当前任务完成后重试。", "紙鳶仍在執行。請等待目前工作完成後重試。",
                    "FileKite is still running. Wait for the current task and retry."),
                InvalidDataException => Localize(language, "更新包或安装路径未通过校验。", "更新包或安裝路徑未通過校驗。",
                    "The update package or installation path failed validation.") + "\n" + ex.Message,
                Win32Exception { NativeErrorCode: 1223 } => Localize(language, "已取消管理员授权。", "已取消系統管理員授權。",
                    "Administrator approval was cancelled."),
                AggregateException => Localize(language, "旧文件已保存在备份目录，请查看下方路径。", "舊檔案已儲存在備份目錄，請查看下方路徑。",
                    "Original files were retained in the backup directory shown below.") + "\n" + ex.Message,
                _ => ex.Message
            };
            if (!(ex is ElevatedUpdateFailed)) MessageBox(IntPtr.Zero, prefix + "\n\n" + detail, "FileKite", 0x10);
            if (!elevated && canRestart && args[8] == "--restart" && ex is not AggregateException and not ElevatedUpdateFailed { CanRestart: false })
            {
                try { Start(PortableUpdate.Executable(args[3]), args.Skip(9).ToArray()); } catch { }
            }
            return ex is AggregateException ? 3 : 1;
        }
        finally
        {
            if (!elevated)
            {
                try
                {
                    using var current = Process.GetCurrentProcess();
                    var installed = Path.Combine(Path.GetDirectoryName(PortableUpdate.Executable(args[3]))!, "FileAssistant.Updater.exe");
                    Start(installed, new[] { "--cleanup", current.Id.ToString(CultureInfo.InvariantCulture),
                        current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), current.MainModule!.FileName });
                }
                catch { }
            }
        }
    }

    private sealed class ElevatedUpdateFailed(int exitCode) : IOException { internal bool CanRestart => exitCode == 1; }

    private static void InstallElevated(string[] args, Action activate)
    {
        string token = Guid.NewGuid().ToString("N"), handshake = "Local\\FileKite-Update-" + token;
        // Over-the-shoulder elevation can run under a different account.
        using var identity = WindowsIdentity.GetCurrent();
        var permissions = new EventWaitHandleSecurity();
        permissions.AddAccessRule(new EventWaitHandleAccessRule(identity.User!, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        permissions.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify, AccessControlType.Allow));
        EventWaitHandle Signal(string suffix) => new(false, EventResetMode.ManualReset, handshake + suffix, out _, permissions);
        using var ready = Signal("-ready");
        using var commit = Signal("-commit");
        using var abort = Signal("-abort");
        using var current = Process.GetCurrentProcess();
        var arguments = (string[])args.Clone();
        arguments[0] = "--elevated";
        arguments[1] = token;
        var info = new ProcessStartInfo(current.MainModule!.FileName, Join(arguments)) { UseShellExecute = true, Verb = "runas" };
        using var worker = Process.Start(info) ?? throw new Win32Exception("The update could not be elevated.");
        while (!ready.WaitOne(200))
            if (worker.HasExited) throw new ElevatedUpdateFailed(worker.ExitCode);
        try { activate(); commit.Set(); }
        catch { abort.Set(); worker.WaitForExit(); throw; }
        worker.WaitForExit();
        if (worker.ExitCode != 0) throw new ElevatedUpdateFailed(worker.ExitCode);
    }

    private static void Wait(string pidText, string timeText)
    {
        int pid = int.Parse(pidText, CultureInfo.InvariantCulture);
        long ticks = long.Parse(timeText, CultureInfo.InvariantCulture);
        Process process;
        try { process = Process.GetProcessById(pid); } catch (ArgumentException) { return; }
        using (process)
        {
            try
            {
                if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != ticks) return;
                if (!process.WaitForExit(60000)) throw new TimeoutException();
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
    }

    private static void Start(string path, string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(path, Join(args))
        {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
        }) ?? throw new IOException("The application could not be started.");
    }

    // Quote for CommandLineToArgvW, including trailing backslashes and embedded quotes.
    private static string Join(string[] args) => string.Join(" ", args.Select(value =>
    {
        var quoted = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            quoted.Append('\\', c == '"' ? 2 * slashes + 1 : slashes).Append(c);
            slashes = 0;
        }
        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }));

    private static void DeleteCachedPackage(string package, string profile, string expected)
    {
        try
        {
            var file = new FileInfo(package);
            if (file.Directory?.Parent == null || !UpdatePackage.Names.Equals(file.Directory.Parent.FullName, Path.Combine(profile, "Updates")) ||
                !file.Name.StartsWith("FileKite-", StringComparison.OrdinalIgnoreCase) || !UpdatePackage.Names.Equals(file.Extension, ".zip") ||
                !Version.TryParse(file.Directory.Name.TrimStart('v'), out _)) return;
            PortableUpdate.CheckLinks(package);
            using var hash = SHA256.Create();
            using var stream = new FileStream(package, FileMode.Open, FileSystemRights.Read | FileSystemRights.Delete,
                FileShare.Read, 81920, FileOptions.SequentialScan);
            if (!UpdatePackage.Names.Equals(expected, BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", ""))) return;
            byte delete = 1;
            // Mark the exact verified file, even if another download is about to reuse this cache path.
            SetFileInformationByHandle(stream.SafeFileHandle, 4, ref delete, 1);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidDataException) { }
    }

    private static string Localize(string language, string simplified, string traditional, string english)
    {
        if (!language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return english;
        return language.EndsWith("TW", StringComparison.OrdinalIgnoreCase) || language.EndsWith("HK", StringComparison.OrdinalIgnoreCase) ||
            language.EndsWith("Hant", StringComparison.OrdinalIgnoreCase) ? traditional : simplified;
    }
}
