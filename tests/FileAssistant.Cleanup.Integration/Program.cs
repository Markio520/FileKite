using System.Diagnostics;
using System.Text.Json;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Cleanup;
using Microsoft.Win32;

namespace FileAssistant.Cleanup.Integration;

internal static class Program
{
    private static string Root(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new ArgumentException("Invalid fixture ID");
        return Path.Combine(Path.GetTempPath(), "FileAssistant-CleanupIntegration", id);
    }
    private static string Key(string id) => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FileAssistant-CleanupFixture-" + id;
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "--inspect-software")
        {
            var service = new CleanupService(Path.GetFullPath(args[1]));
            var response = await service.RunAsync(new(CleanupOperation.ListSoftware), false, null, default);
            var matches = response.Software.Where(item => item.Name == args[2]).ToArray();
            File.WriteAllText(args[3], JsonSerializer.Serialize(matches, new JsonSerializerOptions { WriteIndented = true }));
            return response.Error.Length == 0 && matches.Length == 1 ? 0 : 1;
        }
        // This executable can only modify its own GUID-scoped fixture registration and directory.
        if (args.Length == 2 && args[0] == "--interactive-fixture")
        {
            if (!Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory).Equals(
                    Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)) return 4;
            File.WriteAllText(Path.Combine(Root(args[1]), "wizard.flag"), "started");
            return 1;
        }
        if (args.Length == 3 && args[0] == "--bundle-fixture")
        {
            _ = Root(args[1]);
            var start = new ProcessStartInfo(Environment.ProcessPath!) { CreateNoWindow = true, UseShellExecute = false };
            start.ArgumentList.Add("--delayed-uninstall-fixture");
            start.ArgumentList.Add(args[1]);
            using var detached = Process.Start(start);
            return detached is null ? 3 : 0;
        }
        if (args.Length == 2 && args[0] is "--uninstall-fixture" or "--delayed-uninstall-fixture")
        {
            var root = Root(args[1]);
            if (args[0] == "--delayed-uninstall-fixture") await Task.Delay(1500);
            using (var key = Registry.CurrentUser.OpenSubKey(Key(args[1])))
                if (key?.GetValue("DisplayName") as string != "FileAssistant Cleanup Fixture " + args[1]) return 2;
            Registry.CurrentUser.DeleteSubKeyTree(Key(args[1]), false);
            File.WriteAllText(Path.Combine(root, "uninstalled.flag"), "done"); return 0;
        }
        if (args.Length == 2 && args[0] == "--hold-fixture")
        {
            var root = Root(args[1]);
            using var held = File.Open(Path.Combine(root, "locked.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);
            File.WriteAllText(Path.Combine(root, "locked.flag"), "ready");
            await Task.Delay(TimeSpan.FromMinutes(2)); return 0;
        }
        if (args.Length != 2) return 2;
        var results = new List<string>(); var fixtureId = Guid.NewGuid().ToString("N"); var fixture = Root(fixtureId);
        Process? holder = null;
        try
        {
            Directory.CreateDirectory(fixture);
            var service = new CleanupService(Path.GetFullPath(args[0]));
            async Task<CleanupResponse> Run(CleanupRequest request)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                var response = await service.RunAsync(request, false, null, timeout.Token);
                Require(response.Error.Length == 0, request.Operation + ": " + response.Error); return response;
            }
            var install = Path.Combine(fixture, "installed"); Directory.CreateDirectory(install); File.WriteAllText(Path.Combine(install, "residue.txt"), "fixture");
            using (var key = Registry.CurrentUser.CreateSubKey(Key(fixtureId)))
            {
                key.SetValue("DisplayName", "FileAssistant Cleanup Fixture " + fixtureId);
                key.SetValue("Publisher", "FileAssistant Isolated Tests"); key.SetValue("DisplayVersion", "1.0"); key.SetValue("InstallLocation", install);
                key.SetValue("UninstallString", "\"" + Environment.ProcessPath + "\" --interactive-fixture " + fixtureId);
                key.SetValue("EstimatedSize", 1, RegistryValueKind.DWord);
            }
            var list = await Run(new(CleanupOperation.ListSoftware));
            var software = list.Software.Single(item => item.Name == "FileAssistant Cleanup Fixture " + fixtureId);
            Require(software.CanUninstall, "Fixture must be uninstallable"); results.Add("BCU registry discovery through deployed helper: passed");
            var unsupported = await service.RunAsync(new(CleanupOperation.UninstallSoftware) { Software = software, QuietUninstall = true }, false, null, default);
            Require(!software.CanUninstallQuietly && unsupported.Error.Length > 0 && !File.Exists(Path.Combine(fixture, "wizard.flag")), "Quiet request must never start the interactive fallback");
            using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId), true)!)
                key.SetValue("QuietUninstallString", "\"" + Environment.ProcessPath); // Missing closing quote
            list = await Run(new(CleanupOperation.ListSoftware));
            Require(!list.Software.Single(item => item.Id == software.Id).CanUninstallQuietly, "Malformed quiet command must not be offered");
            using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId), true)!)
            {
                key.SetValue("InstallLocation", Path.Combine(fixture, "not-installed", "leaf"));
                key.SetValue("QuietUninstallString", $"\"{Path.Combine(fixture, "missing-quiet.exe")}\" /quiet");
            }
            list = await Run(new(CleanupOperation.ListSoftware));
            var wizard = list.Software.Single(item => item.Id == software.Id);
            Require(!wizard.IsProtected && wizard.CanOpenUninstallWizard && !wizard.CanUninstallQuietly,
                "A missing install directory and quiet executable must leave the valid wizard available");
            var fallback = await Run(new(CleanupOperation.UninstallSoftware) { Software = wizard });
            Require(fallback.Results.Single().Status == CleanupStatus.Failed && File.Exists(Path.Combine(fixture, "wizard.flag")),
                "Wizard should run with its executable's working directory and report the failed exit code");
            File.Delete(Path.Combine(fixture, "wizard.flag"));
            results.Add("Wizard remains available for stale install paths and broken quiet commands: passed");
            using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId), true)!)
            {
                key.SetValue("InstallLocation", install);
                key.SetValue("UninstallString", "");
                key.SetValue("QuietUninstallString", "\"" + Environment.ProcessPath + "\" --uninstall-fixture " + fixtureId);
            }
            list = await Run(new(CleanupOperation.ListSoftware));
            var quietOnly = list.Software.Single(item => item.Id == software.Id);
            Require(quietOnly.CanUninstallQuietly && !quietOnly.CanOpenUninstallWizard, "Quiet-only registrations must offer their real mode");
            using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId), true)!)
                key.SetValue("UninstallString", "\"" + Environment.ProcessPath + "\" --interactive-fixture " + fixtureId);
            list = await Run(new(CleanupOperation.ListSoftware));
            software = list.Software.Single(item => item.Name == "FileAssistant Cleanup Fixture " + fixtureId);
            Require(software.CanUninstallQuietly, "Explicit quiet command should be available");
            var tampered = await service.RunAsync(new(CleanupOperation.UninstallSoftware) { Software = software with { Fingerprint = "stale" } }, false, null, default);
            Require(tampered.Error.Length > 0 && !File.Exists(Path.Combine(fixture, "uninstalled.flag")), "Stale software selection must not execute");
            results.Add("Stale uninstall fingerprint rejected: passed");
            var uninstall = await Run(new(CleanupOperation.UninstallSoftware) { Software = software, QuietUninstall = true });
            Require(!File.Exists(Path.Combine(fixture, "wizard.flag")), "Quiet uninstall must never launch the wizard");
            Require(uninstall.Results.Single().Status == CleanupStatus.Succeeded && File.Exists(Path.Combine(fixture, "uninstalled.flag")), "Fixture uninstall failed: " + JsonSerializer.Serialize(uninstall));
            results.Add("Isolated software uninstall and registry verification: passed");
            var residue = await Run(new(CleanupOperation.ScanResidue) { Software = software });
            var own = residue.Residues.Where(item => item.Path.Equals(install, StringComparison.OrdinalIgnoreCase)).ToArray();
            Require(own.Length > 0, "BCU must detect fixture install directory; warnings=" + string.Join(";", residue.Warnings));
            var cleaned = await Run(new(CleanupOperation.RemoveResidue) { Residues = own, Method = CleanupMethod.Permanent });
            Require(cleaned.Results.All(item => item.Status == CleanupStatus.Succeeded) && !Directory.Exists(install), "Residue cleanup failed");
            results.Add("BCU residue discovery and selected-folder removal: passed");
            File.Delete(Path.Combine(fixture, "uninstalled.flag"));
            var bundleArgument = Path.Combine(fixture, "Package Cache", Guid.NewGuid().ToString("B"), "bundle.exe");
            using (var key = Registry.CurrentUser.CreateSubKey(Key(fixtureId)))
            {
                key.SetValue("DisplayName", software.Name);
                key.SetValue("Publisher", software.Publisher);
                key.SetValue("UninstallString", $"\"{Environment.ProcessPath}\" --bundle-fixture {fixtureId} \"{bundleArgument}\"");
            }
            list = await Run(new(CleanupOperation.ListSoftware));
            var bundle = list.Software.Single(item => item.Id == software.Id);
            // Validate the retained command before starting this fixture. It may only launch the integration executable.
            Require(bundle.InstallerType == "Msiexec" && bundle.UninstallString.Contains("--bundle-fixture", StringComparison.Ordinal),
                "A vendor bundle must retain its registered launcher rather than substitute a Windows Installer product command");
            var detached = await Run(new(CleanupOperation.UninstallSoftware) { Software = bundle });
            for (int i = 0; i < 10 && !File.Exists(Path.Combine(fixture, "uninstalled.flag")); i++)
                await Task.Delay(50);
            Require(detached.Results.Single().Status == CleanupStatus.Succeeded && detached.SoftwareRegistrationRemoved &&
                File.Exists(Path.Combine(fixture, "uninstalled.flag")), "Delayed registration removal was not verified");
            results.Add("Package Cache bundle uses its own launcher and delayed registry removal is verified: passed");
            if (Environment.GetEnvironmentVariable("FILEASSISTANT_TEST_NSIS_FIXTURE") is { Length: > 0 } nsisFixture)
            {
                string nsisDirectory = Directory.CreateDirectory(Path.Combine(fixture, "NSIS install with spaces")).FullName;
                string uninstaller = Path.Combine(nsisDirectory, "uninst.exe");
                string finished = Path.Combine(fixture, "nsis-finished.flag");
                File.Copy(nsisFixture, uninstaller);
                foreach (bool quiet in new[] { true, false })
                {
                    File.Delete(finished);
                    using (var key = Registry.CurrentUser.CreateSubKey(Key(fixtureId)))
                    {
                        key.SetValue("DisplayName", software.Name);
                        key.SetValue("UninstallString", $"\"{uninstaller}\"");
                    }

                    list = await Run(new(CleanupOperation.ListSoftware));
                    var nsis = list.Software.Single(item => item.Id == software.Id);
                    Require(nsis.InstallerType == "Nsis" && nsis.CanUninstallQuietly && nsis.CanOpenUninstallWizard &&
                        nsis.InstallLocation.Length == 0, "The NSIS fixture must match the registration shape of the reported issue.");
                    var result = await Run(new(CleanupOperation.UninstallSoftware) { Software = nsis, QuietUninstall = quiet });
                    for (int i = 0; i < 80 && !File.Exists(finished); i++) await Task.Delay(50);
                    Require(result.SoftwareRegistrationRemoved && result.Results.Single().Status == CleanupStatus.Succeeded &&
                        File.Exists(finished) && File.ReadAllText(finished) == "direct",
                        "NSIS returned before its uninstaller completed: " + JsonSerializer.Serialize(result));
                    results.Add($"NSIS {(quiet ? "quiet" : "wizard")} waits for the real process beyond the bootstrap timeout: passed");
                }
                using (var key = Registry.CurrentUser.CreateSubKey(Key(fixtureId)))
                {
                    key.SetValue("DisplayName", software.Name);
                    key.SetValue("UninstallString", $"\"{uninstaller}\"");
                }
                File.WriteAllText(Path.Combine(fixture, "nsis-cancel.flag"), "cancel");
                list = await Run(new(CleanupOperation.ListSoftware));
                var cancelled = await Run(new(CleanupOperation.UninstallSoftware) { Software = list.Software.Single(item => item.Id == software.Id) });
                using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId)))
                    Require(cancelled.Results.Single().Status == CleanupStatus.Cancelled && key is not null,
                        "Cancelling an NSIS wizard must preserve registration and report cancellation.");
                Registry.CurrentUser.DeleteSubKeyTree(Key(fixtureId), false);
                results.Add("NSIS wizard cancellation is reported without removing registration: passed");
            }
            var directPath = Directory.CreateDirectory(Path.Combine(fixture, "standalone program")).FullName;
            var brokenUninstaller = Path.Combine(directPath, "uninst.exe");
            var program = Path.Combine(directPath, "program.exe");
            File.WriteAllText(brokenUninstaller, "This file cannot be executed.");
            File.WriteAllText(program, "isolated program file");
            using (var key = Registry.CurrentUser.CreateSubKey(Key(fixtureId)))
            {
                key.SetValue("DisplayName", software.Name);
                key.SetValue("DisplayIcon", $"\"{program}\",0");
                key.SetValue("UninstallString", $"\"{brokenUninstaller}\"");
            }
            list = await Run(new(CleanupOperation.ListSoftware));
            var direct = list.Software.Single(item => item.Id == software.Id);
            Require(direct.CanDirectUninstall && direct.InstallLocation.Length == 0, "Direct uninstall did not infer the dedicated directory.");
            var directRequest = new CleanupRequest(CleanupOperation.PlanDirectUninstall) { Software = direct };
            var foreignId = Guid.NewGuid().ToString("N");
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key(foreignId)))
                {
                    key.SetValue("DisplayName", "FileAssistant Cleanup Fixture " + foreignId);
                    key.SetValue("DisplayIcon", program);
                }
                var shared = await service.RunAsync(directRequest, false, null, default);
                Require(shared.Error.Contains("共用", StringComparison.Ordinal) && File.Exists(program), "Direct uninstall accepted a shared directory.");
            }
            finally { Registry.CurrentUser.DeleteSubKeyTree(Key(foreignId), false); }
            results.Add("Direct uninstall excludes a directory referenced by another installed app: passed");

            var prepared = await Run(directRequest);
            Require(prepared.DirectPlan?.InstallPath == directPath && prepared.DirectPlan.InstallDirectory is not null,
                "Direct uninstall did not provide the program and registry targets.");
            Require(prepared.Residues.All(item => item.Confidence >= 5 &&
                !item.Path.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileAssistant"), StringComparison.OrdinalIgnoreCase)),
                "The direct-uninstall preview included weakly associated or protected application data.");
            var executeDirect = new CleanupRequest(CleanupOperation.RunDirectUninstall)
            { Software = direct, DirectPlan = prepared.DirectPlan, Method = CleanupMethod.Permanent };
            File.WriteAllText(Path.Combine(directPath, "new-content.txt"), "changed after preview");
            var stale = await service.RunAsync(executeDirect, false, null, default);
            Require(stale.Error.Length > 0 && File.Exists(program), "A stale direct-uninstall plan changed files.");
            using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId)))
                Require(key is not null, "The stale plan removed registration.");
            results.Add("Direct uninstall revalidates the reviewed installation before deleting: passed");
            prepared = await Run(directRequest);
            var backupProfile = Path.Combine(fixture, "isolated-backup-profile");
            var profileVariable = "FILEASSISTANT_PROFILE_DIRECTORY";
            var previousProfile = Environment.GetEnvironmentVariable(profileVariable);
            CleanupResponse directResult;
            try
            {
                Environment.SetEnvironmentVariable(profileVariable, backupProfile);
                directResult = await Run(executeDirect with { DirectPlan = prepared.DirectPlan });
            }
            finally { Environment.SetEnvironmentVariable(profileVariable, previousProfile); }
            using (var key = Registry.CurrentUser.OpenSubKey(Key(fixtureId)))
                Require(directResult.SoftwareRegistrationRemoved && directResult.Results.All(item => item.Status == CleanupStatus.Succeeded) &&
                    key is null && !Directory.Exists(directPath), "Direct uninstall did not remove the broken program and its registration.");
            var saved = Directory.GetFiles(Path.Combine(backupProfile, "cleanup-backups"), "*.reg", SearchOption.AllDirectories);
            Require(saved.Length == 1 && File.ReadAllText(saved[0]).Contains(fixtureId, StringComparison.Ordinal), "Direct uninstall registry backup is missing.");
            results.Add("Direct uninstall removes a program with a broken vendor executable and backs up registration: passed");

            var locked = Path.Combine(fixture, "locked.txt"); File.WriteAllText(locked, "locked fixture");
            holder = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { Arguments = "--hold-fixture " + fixtureId, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
            for (var i = 0; i < 100 && !File.Exists(Path.Combine(fixture, "locked.flag")); i++) await Task.Delay(50);
            Require(File.Exists(Path.Combine(fixture, "locked.flag")), "Lock fixture did not start");
            var locks = await Run(new(CleanupOperation.FindLocks) { Paths = [locked] });
            var ownLock = locks.Locks.Single(item => item.ProcessId == holder!.Id); Require(ownLock.CanClose, "Own fixture lock must be closable");
            var stopped = await Run(new(CleanupOperation.CloseLocks) { Paths = [locked], Locks = [ownLock], Terminate = true });
            Require(stopped.Results.Single().Status == CleanupStatus.Succeeded, "Fixture termination failed: " + JsonSerializer.Serialize(stopped));
            results.Add("Restart Manager detects and closes only the selected fixture process: passed");
            var plan = await Run(new(CleanupOperation.PlanFiles) { Paths = [locked] });
            var removed = await Run(new(CleanupOperation.RunFiles) { Plan = plan.Plan, Method = CleanupMethod.Permanent });
            Require(removed.Results.Single().Status == CleanupStatus.Succeeded && !File.Exists(locked), "Planned file deletion failed");
            results.Add("IPC plan, verified file removal and returned paths: passed");
            var recycle = Path.Combine(fixture, "recycle.txt"); File.WriteAllText(recycle, "isolated recycle fixture");
            var recyclingPlan = await Run(new(CleanupOperation.PlanFiles) { Paths = [recycle] });
            var recycling = await Run(new(CleanupOperation.RunFiles) { Plan = recyclingPlan.Plan, Method = CleanupMethod.Recycle });
            Require(recycling.Results.Single().Status == CleanupStatus.Succeeded && !File.Exists(recycle), "Recycle fixture failed: " + JsonSerializer.Serialize(recycling));
            results.Add("STA helper recycles the isolated fixture without permanent fallback: passed");
            File.WriteAllText(args[1], string.Join(Environment.NewLine, results)); return 0;
        }
        catch (Exception error) { File.WriteAllText(args[1], string.Join(Environment.NewLine, results) + Environment.NewLine + error); return 1; }
        finally
        {
            if (holder is not null) { if (!holder.HasExited) holder.Kill(); holder.WaitForExit(5000); holder.Dispose(); }
            Registry.CurrentUser.DeleteSubKeyTree(Key(fixtureId), false);
            // Re-resolve the exact GUID-owned test directory before recursive cleanup.
            if (fixture == Root(fixtureId) && Directory.Exists(fixture)) Directory.Delete(fixture, true);
        }
    }
}
