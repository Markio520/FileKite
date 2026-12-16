using System.ComponentModel;
using System.Diagnostics;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Cleanup;
using Klocman.Tools;
using UninstallTools;
using UninstallTools.Factory;
using UninstallTools.Junk;
using UninstallTools.Junk.Containers;

namespace FileAssistant.CleanupHost;

/// <summary>BCU supplies discovery and matching. Our adapter owns review, execution and result verification.</summary>
internal sealed partial class BcuSoftwareEngine
{
    private static List<ApplicationUninstallerEntry> ReadEntries(IProgress<CleanupProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        progress.Report(new("正在读取已安装软件", 0, 0));
        var entries = new RegistryFactory(Array.Empty<Guid>()).GetUninstallerEntries(_ => { }).ToList();
        token.ThrowIfCancellationRequested();
        return entries;
    }

    public CleanupResponse List(IProgress<CleanupProgress> progress, CancellationToken token) => new()
    {
        Software = ReadEntries(progress, token).Where(entry => !string.IsNullOrWhiteSpace(entry.DisplayName) && !entry.IsUpdate)
            .Select(ToSoftware).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()
    };

    private static InstalledSoftware ToSoftware(ApplicationUninstallerEntry entry)
    {
        var isProtected = entry.IsProtected || entry.SystemComponent || entry.IsUpdate;
        if (!string.IsNullOrEmpty(entry.InstallLocation))
        {
            try { CleanupPathPolicy.Check(entry.InstallLocation, allowMissingAncestors: true); }
            catch { isProtected = true; }
        }
        var product = MsiProduct(entry);
        var wizard = product is Guid code ? MsiCommand(code, false) : entry.UninstallString ?? "";
        var quiet = isProtected ? "" : QuietCommand(entry, product);
        if (StartInfo(quiet, entry.InstallLocation, quiet: true) is null) quiet = "";
        var canOpenWizard = !isProtected && !string.Equals(wizard.Trim(), quiet.Trim(), StringComparison.OrdinalIgnoreCase) &&
            StartInfo(wizard, entry.InstallLocation, quiet: false) is not null;
        var software = new InstalledSoftware(entry.RegistryPath ?? "", entry.DisplayName ?? "", entry.Publisher ?? "",
            entry.DisplayVersion ?? "", entry.InstallLocation ?? "", Math.Max(0, entry.EstimatedSize.GetKbSize()) * 1024,
            entry.UninstallerKind.ToString(), isProtected, canOpenWizard || quiet.Length > 0,
            "", wizard, entry.RegistryKeyName ?? "")
            { QuietUninstallString = quiet, CanOpenUninstallWizard = canOpenWizard,
                CanDirectUninstall = !isProtected && (IsManagedMsi(entry) || DirectDirectory(entry) is not null) };
        return software with { Fingerprint = RegistryCleanup.Hash(software) };
    }

    private static Guid? MsiProduct(ApplicationUninstallerEntry entry)
    {
        if (entry.UninstallerKind != UninstallerType.Msiexec) return null;
        if (!string.IsNullOrWhiteSpace(entry.UninstallString))
        {
            // BCU also uses its MSI label for bundled vendor launchers from Package Cache.
            if (!ProcessStartCommand.TryParse(entry.UninstallString, out var command) ||
                !Path.GetFileName(command.FileName).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(command.FileName).Equals("msiexec", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetExtension(command.FileName).Equals(".msi", StringComparison.OrdinalIgnoreCase))
                return null;
            if (GuidTools.TryExtractGuid(command.Arguments, out var product)) return product;
        }
        return entry.BundleProviderKey == Guid.Empty ? null : entry.BundleProviderKey;
    }

    private static string MsiCommand(Guid product, bool quiet) =>
        $"\"{Path.Combine(Environment.SystemDirectory, "msiexec.exe")}\" /x {product:B}{(quiet ? " /qn" : "")} /norestart";

    private static bool IsManagedMsi(ApplicationUninstallerEntry entry) =>
        IsDesktopRegistration(entry.RegistryPath, entry.RegistryKeyName) &&
        Guid.TryParse(entry.RegistryKeyName, out var registered) && MsiProduct(entry) == registered;

    private static string QuietCommand(ApplicationUninstallerEntry entry, Guid? product)
    {
        if (product is Guid code) return MsiCommand(code, true);
        if (!string.IsNullOrWhiteSpace(entry.QuietUninstallString)) return entry.QuietUninstallString;
        if (entry.UninstallerKind == UninstallerType.InnoSetup && !string.IsNullOrWhiteSpace(entry.UninstallerFullFilename))
            return $"\"{entry.UninstallerFullFilename}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART";
        if (entry.UninstallerKind == UninstallerType.Nsis && !string.IsNullOrWhiteSpace(entry.UninstallerFullFilename) &&
            string.Equals(entry.UninstallString?.Trim().Trim('"'), entry.UninstallerFullFilename, StringComparison.OrdinalIgnoreCase))
            return $"\"{entry.UninstallerFullFilename}\" /S";
        return "";
    }

    private static ProcessStartInfo? StartInfo(string text, string? installLocation, bool quiet)
    {
        if (!quiet && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) &&
            uri.Scheme == "steam" && uri.Host == "uninstall" && uint.TryParse(uri.AbsolutePath.TrimStart('/'), out _))
            return new(text.Trim()) { UseShellExecute = true };
        if (!ProcessStartCommand.TryParse(text, out var command) || string.IsNullOrWhiteSpace(command.FileName)) return null;
        var executable = Environment.ExpandEnvironmentVariables(command.FileName);
        var extension = Path.GetExtension(executable);
        if (extension.Length == 0) executable += ".exe";
        else if (extension.ToLowerInvariant() is not (".exe" or ".com" or ".cmd" or ".bat")) return null;
        if (Path.IsPathFullyQualified(executable))
        {
            if (!File.Exists(executable)) return null;
        }
        else
        {
            if (executable != Path.GetFileName(executable)) return null;
            var system = Path.Combine(Environment.SystemDirectory, executable);
            var installed = Path.Combine(installLocation ?? "", executable);
            if (File.Exists(system)) executable = system;
            else if (Path.IsPathFullyQualified(installed) && File.Exists(installed)) executable = installed;
        }
        return new(executable, command.Arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.IsPathFullyQualified(executable) ? Path.GetDirectoryName(executable)! : Environment.SystemDirectory
        };
    }

    private static bool RegistrationExists(string path)
    {
        using var key = RegistryTools.OpenRegistryKey(path);
        return key is not null;
    }

    private static string? StageNsisUninstaller(InstalledSoftware software, ProcessStartInfo start, bool quiet)
    {
        if (software.InstallerType != nameof(UninstallerType.Nsis) ||
            !Path.IsPathFullyQualified(start.FileName) ||
            !Path.GetFileNameWithoutExtension(start.FileName).Contains("uninst", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(start.Arguments.Trim(), quiet ? "/S" : "", StringComparison.Ordinal))
            return null;
        if (quiet && (!ProcessStartCommand.TryParse(software.UninstallString, out var wizard) ||
            !string.IsNullOrWhiteSpace(wizard.Arguments) ||
            !string.Equals(Environment.ExpandEnvironmentVariables(wizard.FileName), start.FileName, StringComparison.OrdinalIgnoreCase)))
            return null;

        var originalDirectory = Path.GetDirectoryName(start.FileName)!;
        if (Path.GetFileName(originalDirectory).Equals("uninstall", StringComparison.OrdinalIgnoreCase))
            return null;
        try { CleanupPathPolicy.Check(start.FileName); }
        catch (IOException) { return null; }
        catch (Win32Exception) { return null; }

        // Like BCU's NSIS launcher, run a temporary copy with the original $INSTDIR.
        // The helper can then wait for the actual uninstaller instead of its short-lived bootstrap process.
        var staging = Directory.CreateTempSubdirectory("FileKite-Nsis-");
        var copy = Path.Combine(staging.FullName, Path.GetFileName(start.FileName));
        try { File.Copy(start.FileName, copy); }
        catch
        {
            RemoveNsisCopy(copy);
            throw;
        }
        start.FileName = copy;
        start.Arguments = (quiet ? "/S " : "") + "_?=" + originalDirectory;
        return copy;
    }

    private static void RemoveNsisCopy(string copy)
    {
        try
        {
            File.Delete(copy);
            Directory.Delete(Path.GetDirectoryName(copy)!);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public CleanupResponse Uninstall(InstalledSoftware selected, bool quiet, IProgress<CleanupProgress> progress, CancellationToken token)
    {
        var entry = ReadEntries(progress, token).SingleOrDefault(item => string.Equals(item.RegistryPath, selected.Id, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException("软件登记已不存在，请刷新列表。");
        var current = ToSoftware(entry);
        if (current.Fingerprint != selected.Fingerprint || !current.CanUninstall)
            throw new IOException("软件登记已变化或不允许卸载，请刷新后重新选择。");
        // Use a fresh, verified registry entry, never a command supplied in the IPC request.
        if (quiet ? !current.CanUninstallQuietly : !current.CanOpenUninstallWizard)
            throw new IOException(quiet ? "后台卸载程序不可用。请选择可用的卸载向导。" : "未找到可用的卸载向导。");
        var start = StartInfo(quiet ? current.QuietUninstallString : current.UninstallString, current.InstallLocation, quiet)
            ?? throw new IOException("找不到已登记的卸载程序，请刷新后重试。");
        var hadInstallDirectory = Directory.Exists(current.InstallLocation);
        token.ThrowIfCancellationRequested();
        progress.Report(new(quiet ? "正在后台卸载软件" : "请在软件的卸载向导中完成操作", 0, 0, entry.DisplayName));
        int? exitCode;
        string? nsisCopy = null;
        bool stillRunning = false;
        try
        {
            nsisCopy = StageNsisUninstaller(current, start, quiet);
            token.ThrowIfCancellationRequested();
            using var process = Process.Start(start);
            while (process is not null && !process.WaitForExit(200))
                if (token.IsCancellationRequested)
                {
                    stillRunning = true;
                    return Result(CleanupStatus.Cancelled, "已停止等待。卸载程序可能仍在运行，完成后请刷新软件列表。");
                }
            exitCode = process?.ExitCode;
            stillRunning = process is null;
        }
        catch (Win32Exception error)
        {
            return error.NativeErrorCode switch
            {
                1223 => Result(CleanupStatus.Cancelled, "已取消 Windows 的卸载授权。"),
                5 or 740 => Result(CleanupStatus.Failed, "Windows 未授予运行卸载程序所需的权限。"),
                2 or 3 => Result(CleanupStatus.Failed, "找不到已登记的卸载程序。可以尝试此软件提供的其他卸载方式。"),
                _ => Result(CleanupStatus.Failed, "无法启动卸载程序。"+ error.Message)
            };
        }
        finally
        {
            if (nsisCopy is not null && !stillRunning) RemoveNsisCopy(nsisCopy);
        }

        bool exitedNormally = exitCode is null or 0 or 3010 or 1641;
        bool registrationRemoved = !RegistrationExists(current.Id);
        if (!registrationRemoved && exitedNormally)
        {
            progress.Report(new("正在核对软件登记是否已移除", 0, 0, entry.DisplayName));
            // Some launchers return before the process performing the removal updates the registry.
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(5) && !token.WaitHandle.WaitOne(200))
                if (registrationRemoved = !RegistrationExists(current.Id)) break;
        }
        if (registrationRemoved)
        {
            if (exitCode is 3010 or 1641)
                return Result(CleanupStatus.Succeeded, "软件登记已移除。卸载程序提示需要重启，可检查残留。", true);
            if (!exitedNormally && exitCode is not (1605 or 1614))
                return Result(CleanupStatus.Partial, $"软件登记已移除，卸载程序返回 {exitCode}。请核对软件残留。", true);
            return Result(CleanupStatus.Succeeded, "软件登记已移除，可检查残留。", true);
        }
        if (token.IsCancellationRequested)
            return Result(CleanupStatus.Cancelled, "已停止核对。卸载完成后请刷新软件列表。");
        if (nsisCopy is not null && exitCode == 1)
            return Result(CleanupStatus.Cancelled, "卸载向导已取消，软件登记仍在。");
        return exitCode switch
        {
            1602 => Result(CleanupStatus.Cancelled, "卸载程序已取消操作。"),
            1605 or 1614 => Result(CleanupStatus.NeedsAttention, $"安装程序报告产品已不存在（{exitCode}），但软件登记仍在。请核对卸载向导。"),
            1618 => Result(CleanupStatus.NeedsAttention, "Windows Installer 正在处理其他安装或卸载（1618）。完成后可重试。"),
            3010 or 1641 => Result(CleanupStatus.NeedsAttention, "卸载程序提示需要重启。重启后请刷新软件列表。"),
            null or 0 => Result(CleanupStatus.NeedsAttention, "软件登记仍在。若卸载程序还在运行，完成后请刷新软件列表。"),
            _ => Result(CleanupStatus.Failed, $"卸载程序返回 {exitCode}，软件登记仍在。")
        };

        CleanupResponse Result(CleanupStatus status, string message, bool registrationGone = false)
        {
            string[] removed = [];
            if (hadInstallDirectory)
                try { if (FileCleanupEngine.IsGone(CleanupPathPolicy.Normalize(current.InstallLocation))) removed = [current.InstallLocation]; }
                catch (Exception) { /* An inaccessible path is not proof that it was removed. */ }
            return new() { Results = [new(current.Name, status, message, removed)], SoftwareRegistrationRemoved = registrationGone };
        }
    }

    public CleanupResponse ScanResidue(InstalledSoftware selected, IProgress<CleanupProgress> progress, CancellationToken token)
    {
        if (selected.IsProtected || selected.Fingerprint != RegistryCleanup.Hash(selected with { Fingerprint = "" }))
            throw new IOException("软件信息无效或受保护，请重新选择。");
        // A live registration must be uninstalled first. Retain the selected snapshot for matching after it disappears.
        if (RegistrationExists(selected.Id))
            throw new IOException("此软件仍在已安装列表中。请先完成卸载并刷新，再检查残留。");
        var all = ReadEntries(progress, token);
        return ScanCandidates(selected, all, progress, token);
    }

    private static readonly Type[] JunkScannerTypes = typeof(IJunkCreator).Assembly.GetTypes()
        .Where(type => typeof(IJunkCreator).IsAssignableFrom(type) && type.IsClass && !type.IsAbstract)
        .OrderBy(type => type.FullName, StringComparer.Ordinal)
        .ToArray();

    private static CleanupResponse ScanCandidates(InstalledSoftware selected, List<ApplicationUninstallerEntry> all,
        IProgress<CleanupProgress> progress, CancellationToken token, int minConfidence = 0)
    {
        var target = new ApplicationUninstallerEntry
        {
            DisplayName = selected.Name, Publisher = selected.Publisher, DisplayVersion = selected.Version,
            InstallLocation = selected.InstallLocation, RegistryPath = selected.Id, RegistryKeyName = selected.RegistryKeyName,
            UninstallString = selected.UninstallString,
            UninstallerKind = Enum.TryParse<UninstallerType>(selected.InstallerType, out var kind) ? kind : UninstallerType.Unknown
        };
        var scanners = JunkScannerTypes;
        var otherInstallLocations = all
            .Select(other => other.InstallLocation)
            .Where(loc => !string.IsNullOrWhiteSpace(loc))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray()!;
        var warnings = new List<string>();
        var candidates = new Dictionary<string, CleanupResidue>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < scanners.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var scanner = (IJunkCreator)Activator.CreateInstance(scanners[index])!;
                progress.Report(new("正在检查软件残留", index, scanners.Length, scanner.CategoryName));
                scanner.Setup(all);
                foreach (var junk in scanner.FindJunk(target))
                {
                    token.ThrowIfCancellationRequested();
                    if (candidates.Count >= 500) { warnings.Add("残留清单已达 500 项，请分批清理后重新扫描。"); break; }
                    var confidence = junk.Confidence.GetRawConfidence();
                    if (confidence < minConfidence) continue;
                    ResidueKind type; string path; string? value = null;
                    switch (junk)
                    {
                        case RegistryValueJunk registryValue: type = ResidueKind.RegistryValue; path = registryValue.FullRegKeyPath; value = registryValue.ValueName; break;
                        case RegistryKeyJunk registryKey: type = ResidueKind.RegistryKey; path = registryKey.FullRegKeyPath; break;
                        case FileSystemJunk file: type = file.Path is DirectoryInfo ? ResidueKind.Directory : ResidueKind.File; path = file.Path.FullName; break;
                        default: continue; // Never execute third-party process or startup cleanup actions.
                    }
                    try
                    {
                        if (type is ResidueKind.File or ResidueKind.Directory)
                        {
                            path = CleanupPathPolicy.Check(path);
                            if (otherInstallLocations.Any(loc => CleanupPathPolicy.Within(loc, path) || CleanupPathPolicy.Within(path, loc)))
                                throw new IOException("仍有已安装软件使用此目录，已排除。");
                        }
                        var id = RegistryCleanup.Hash(new { type, path = path.ToUpperInvariant(), value });
                        if (candidates.TryGetValue(id, out var previous) && previous.Confidence >= confidence) continue;
                        candidates[id] = new(id, type, path, value, confidence, scanner.CategoryName,
                            RegistryCleanup.Fingerprint(type, path, value, token, out var bytes), selected.Id) { LogicalBytes = bytes };
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error) { warnings.Add(path + "：" + error.Message); }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) { warnings.Add(scanners[index].Name + "：" + error.Message); }
        }
        // A parent already represents its descendants. Avoid stale duplicate actions in the same execution.
        var compact = candidates.Values.Where(item => !candidates.Values.Any(parent => parent.Id != item.Id &&
            ((parent.Kind == ResidueKind.Directory && item.Kind is ResidueKind.Directory or ResidueKind.File && CleanupPathPolicy.Within(item.Path, parent.Path)) ||
             (parent.Kind == ResidueKind.RegistryKey && item.Kind is ResidueKind.RegistryKey or ResidueKind.RegistryValue && CleanupPathPolicy.Within(item.Path, parent.Path)))));
        return new() { Residues = compact.OrderByDescending(item => item.Confidence).ThenBy(item => item.Path).ToArray(), Warnings = warnings.Distinct().ToArray() };
    }
}
