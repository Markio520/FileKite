using System.ComponentModel;
using System.Security;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Cleanup;
using Klocman.Tools;
using Microsoft.Win32;
using UninstallTools;

namespace FileAssistant.CleanupHost;

internal sealed partial class BcuSoftwareEngine
{
    public CleanupResponse PlanDirectUninstall(InstalledSoftware selected, IProgress<CleanupProgress> progress, CancellationToken token)
    {
        var entries = ReadEntries(progress, token);
        var plan = PrepareDirectPlan(selected, entries, token);
        var others = entries.Where(other => !string.Equals(other.RegistryPath, selected.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        var otherLocations = others.SelectMany(RegisteredLocations).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var scan = ScanCandidates(selected with { InstallLocation = plan.InstallPath }, others, progress, token, minConfidence: 2);
        bool uniqueName = !others.Any(other => string.Equals(other.DisplayName, selected.Name, StringComparison.OrdinalIgnoreCase));
        // Direct directory and Steam plans have already checked every other registered location.
        var exclusivePath = !plan.UseWindowsInstaller || plan.InstallPath.Length > 0 &&
            !otherLocations.Any(location => Overlaps(location, plan.InstallPath));
        var eligible = new List<CleanupResidue>();
        var unconfirmed = new List<CleanupResidue>();
        foreach (var candidate in scan.Residues)
        {
            var file = candidate.Kind is ResidueKind.File or ResidueKind.Directory;
            // The install tree and the registration already have distinct, mandatory reviews.
            if (file && plan.InstallPath.Length > 0 && CleanupPathPolicy.Within(candidate.Path, plan.InstallPath) ||
                !file && CleanupPathPolicy.Within(candidate.Path, plan.Registration.Path)) continue;
            var ownedRegistry = IsOwnedRegistryResidue(candidate, selected, exclusivePath ? plan.InstallPath : "", uniqueName);
            var isolated = file
                ? !plan.UseWindowsInstaller && selected.InstallerType != nameof(UninstallerType.Steam) &&
                    !Overlaps(candidate.Path, plan.InstallPath) && !Overlaps(candidate.Path, OwnProfileDirectory) &&
                    !otherLocations.Any(location => Overlaps(candidate.Path, location))
                : !Overlaps(candidate.Path, plan.Registration.Path) &&
                    !others.Any(other => !string.IsNullOrEmpty(other.RegistryPath) && Overlaps(candidate.Path, other.RegistryPath));
            if (isolated && (candidate.Confidence >= 5 || ownedRegistry))
                eligible.Add(candidate with { AutoCleanRegistry = ownedRegistry });
            else
                unconfirmed.Add(candidate);
        }
        return scan with { DirectPlan = plan, Residues = eligible.ToArray(), UnconfirmedResidues = unconfirmed.ToArray() };
    }

    private static bool IsOwnedRegistryResidue(CleanupResidue item, InstalledSoftware software, string directory, bool uniqueName)
    {
        if (item.Confidence < 2) return false;
        if (item.Kind == ResidueKind.RegistryValue)
            return directory.Length > 0 && LocalPath(item.ValueName) is { } path && CleanupPathPolicy.Within(path, directory);
        if (item.Kind != ResidueKind.RegistryKey || !uniqueName) return false;
        var parts = item.Path.Replace(@"\SOFTWARE\WOW6432Node\", @"\SOFTWARE\", StringComparison.OrdinalIgnoreCase).Split('\\');
        if (!parts[^1].Equals(software.Name, StringComparison.OrdinalIgnoreCase) ||
            !parts[1].Equals("SOFTWARE", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length == 4) return parts[2].Equals(software.Publisher, StringComparison.OrdinalIgnoreCase);
        if (parts.Length != 3 || directory.Length == 0 || parts[2].Equals(software.Publisher, StringComparison.OrdinalIgnoreCase)) return false;
        using var key = RegistryTools.OpenRegistryKey(item.Path);
        return key is not null && new[] { "InstallLocation", "InstallDir", "InstallPath", "ExePath" }
            .Any(name => LocalPath(key.GetValue(name) as string) is { } path && CleanupPathPolicy.Within(path, directory));
    }

    public CleanupResponse RunDirectUninstall(CleanupRequest request, IProgress<CleanupProgress> progress, CancellationToken token)
    {
        var selected = request.Software ?? throw new IOException("未选择软件。");
        var reviewed = request.DirectPlan ?? throw new IOException("请先检查自主卸载清单。");
        if (request.Residues.Length > 500) throw new IOException("一次最多清理 500 个附加残留项目。");

        var current = request.Residues.Length == 0
            ? new CleanupResponse { DirectPlan = PrepareDirectPlan(selected, ReadEntries(progress, token), token) }
            : PlanDirectUninstall(selected, progress, token);
        var candidates = current.Residues.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var checkedResidues = request.Residues.Select(candidate =>
            candidates.TryGetValue(candidate.Id, out var fresh) && candidate.Fingerprint == fresh.Fingerprint &&
            (!candidate.AutoCleanRegistry || fresh.AutoCleanRegistry) ? fresh : null).ToArray();
        if (current.DirectPlan != reviewed || checkedResidues.Any(item => item is null))
            throw new IOException("卸载清单已变化，请重新检查后确认。");

        var residues = checkedResidues.OfType<CleanupResidue>().DistinctBy(item => item.Id).ToArray();
        if (reviewed.UseWindowsInstaller)
            return RunWindowsInstallerPlan(selected, reviewed, residues, progress, token);

        var results = new List<CleanupResult>();
        if (reviewed.SteamManifest is not null) EnsureSteamClosed();
        foreach (var target in new[] { reviewed.InstallDirectory, reviewed.SteamManifest }.OfType<CleanupResidue>())
        {
            results.AddRange(RegistryCleanup.Remove([target], request.Method, progress, token).Results);
            if (results[^1].Status != CleanupStatus.Succeeded)
                return new() { Results = results.ToArray() };
        }
        results.AddRange(RegistryCleanup.Remove([reviewed.Registration], request.Method, progress, token).Results);
        bool removed = results[^1].Status == CleanupStatus.Succeeded && !RegistrationExists(selected.Id);
        if (removed) results.AddRange(RegistryCleanup.Remove(residues, request.Method, progress, token).Results);
        return new() { Results = results.ToArray(), SoftwareRegistrationRemoved = removed };
    }

    private CleanupResponse RunWindowsInstallerPlan(InstalledSoftware selected, DirectUninstallPlan plan,
        CleanupResidue[] residues, IProgress<CleanupProgress> progress, CancellationToken token)
    {
        var backups = residues.Append(plan.Registration).ToDictionary(item => item.Id, item => RegistryCleanup.BackupRegistryItem(item, token));
        var uninstall = Uninstall(selected, true, progress, token);
        var results = uninstall.Results.Select(item => item with { Message = item.Message + " 登记备份：" + backups[plan.Registration.Id] }).ToList();
        if (uninstall.SoftwareRegistrationRemoved)
            foreach (var item in residues)
            {
                CleanupResult result;
                try
                {
                    result = RegistryItemRemains(item)
                        ? RegistryCleanup.Remove([item], CleanupMethod.Recycle, progress, token, backupRegistry: false).Results.Single()
                        : new(item.Path, CleanupStatus.Succeeded, "Windows 已移除此项。", [], item.Id);
                }
                catch (Exception error) { result = new(item.Path, CleanupStatus.Failed, FileCleanupEngine.Describe(error), [], item.Id); }
                results.Add(result with { Message = result.Message + " 备份：" + backups[item.Id] });
            }
        return uninstall with { Results = results.ToArray() };
    }

    private static bool RegistryItemRemains(CleanupResidue item)
    {
        using var key = RegistryTools.OpenRegistryKey(item.Path);
        return key is not null && (item.Kind == ResidueKind.RegistryKey ||
            key.GetValueNames().Contains(item.ValueName ?? "", StringComparer.OrdinalIgnoreCase));
    }

    private static DirectUninstallPlan PrepareDirectPlan(InstalledSoftware selected, List<ApplicationUninstallerEntry> entries, CancellationToken token)
    {
        var entry = entries.SingleOrDefault(item => string.Equals(item.RegistryPath, selected.Id, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException("软件登记已不存在，请刷新列表。");
        var fresh = ToSoftware(entry);
        if (fresh.Fingerprint != selected.Fingerprint || !fresh.CanDirectUninstall)
            throw new IOException("无法确认此软件的独立安装目录，请刷新后使用可用的卸载方式。");
        var registration = Create(ResidueKind.RegistryKey, fresh.Id, "软件卸载登记");
        if (IsManagedMsi(entry))
            return new(LocalPath(entry.InstallLocation) ?? "", null, registration) { UseWindowsInstaller = true };
        var directory = DirectDirectory(entry) ?? throw new IOException("安装目录已变化，请刷新后重试。");
        var manifest = entry.UninstallerKind == UninstallerType.Steam ? GetSteamManifest(entry, directory) : null;
        if (manifest is not null)
        {
            EnsureSteamClosed();
            VerifySteamManifest(entry, directory, manifest, token);
        }

        if (entries.Any(other => other != entry && RegisteredLocations(other).Any(location => Overlaps(location, directory)
            && !(manifest is not null && IsSteamClientRoot(other, location, entry)))))
            throw new IOException("安装目录与其他软件共用，无法单独执行自主卸载。");
        if (HasRegisteredService(directory))
            throw new IOException("安装目录包含已登记的服务或驱动，请使用软件提供的卸载方式。");

        CleanupResidue? install = FileCleanupEngine.IsGone(directory) ? null : Create(ResidueKind.Directory, directory, "软件安装目录");
        return new(directory, install, registration)
        {
            SteamManifest = manifest is null || install is null && FileCleanupEngine.IsGone(manifest)
                ? null : Create(ResidueKind.File, manifest, "Steam 应用安装清单")
        };

        CleanupResidue Create(ResidueKind kind, string path, string reason) => new(
            RegistryCleanup.Hash(new { kind, path }), kind, path, null, 5, reason,
            RegistryCleanup.Fingerprint(kind, path, null, token, out var bytes), fresh.Id) { LogicalBytes = bytes };
    }

    private static string? DirectDirectory(ApplicationUninstallerEntry entry)
    {
        if (!IsDesktopRegistration(entry.RegistryPath, entry.RegistryKeyName)) return null;
        var location = LocalPath(entry.InstallLocation);
        var icon = ParentOfExecutable(IconPath(entry.DisplayIcon));
        var command = ParentOfExecutable(CommandPath(entry.UninstallString));
        // With a missing InstallLocation, require two independent registered paths in the same folder.
        var directory = location ?? (string.Equals(icon, command, StringComparison.OrdinalIgnoreCase) ? icon : null);
        if (directory is null) return null;
        if (entry.UninstallerKind == UninstallerType.Steam)
        {
            if (GetSteamManifest(entry, directory) is null) return null;
        }
        else if (entry.UninstallerKind is not (UninstallerType.Unknown or UninstallerType.Nsis or UninstallerType.InnoSetup or UninstallerType.SimpleDelete) ||
            !string.Equals(directory, icon, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(directory, command, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var fullPath = CleanupPathPolicy.Check(directory, allowMissingAncestors: true);
            if (Overlaps(fullPath, OwnProfileDirectory)) return null;
            if (!FileCleanupEngine.IsGone(fullPath) &&
                (File.GetAttributes(fullPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return null;
            return fullPath;
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<string> RegisteredLocations(ApplicationUninstallerEntry entry)
    {
        var directory = LocalPath(entry.InstallLocation);
        if (directory is not null) yield return directory;
        var icon = LocalPath(IconPath(entry.DisplayIcon));
        if (icon is not null) yield return icon;
        var command = LocalPath(CommandPath(entry.UninstallString));
        if (command is not null) yield return command;
    }

    private static string? CommandPath(string? command) =>
        !string.IsNullOrWhiteSpace(command) && ProcessStartCommand.TryParse(command, out var parsed) ? parsed.FileName : null;

    private static string? IconPath(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon)) return null;
        int suffix = icon.LastIndexOf(',');
        return (suffix >= 0 && int.TryParse(icon[(suffix + 1)..], out _) ? icon[..suffix] : icon).Trim().Trim('"');
    }

    private static string? ParentOfExecutable(string? path) =>
        LocalPath(path) is { } local && Path.GetExtension(local).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(local) : null;

    private static string? LocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return CleanupPathPolicy.Normalize(Environment.ExpandEnvironmentVariables(path)); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static bool Overlaps(string one, string other) =>
        CleanupPathPolicy.Within(one, other) || CleanupPathPolicy.Within(other, one);

    private static string OwnProfileDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), FileAssistant.Core.AppProfile.Name);

    private static bool HasRegisteredService(string directory)
    {
        using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        if (services is null) return false;
        foreach (var name in services.GetSubKeyNames())
        {
            try
            {
                using var key = services.OpenSubKey(name);
                if (LocalPath(CommandPath(key?.GetValue("ImagePath") as string)) is { } image &&
                    CleanupPathPolicy.Within(image, directory)) return true;
                using var parameters = key?.OpenSubKey("Parameters");
                if (LocalPath(parameters?.GetValue("ServiceDll") as string) is { } dll &&
                    CleanupPathPolicy.Within(dll, directory)) return true;
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException)
            {
                // Some Windows services deny access to their private parameters to standard users.
            }
        }
        return false;
    }

    private static bool IsDesktopRegistration(string? path, string? leaf)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(leaf) || leaf.Contains('\\')) return false;
        const string uninstall = @"\Microsoft\Windows\CurrentVersion\Uninstall\";
        return path.Equals(@"HKEY_CURRENT_USER\SOFTWARE" + uninstall + leaf, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(@"HKEY_LOCAL_MACHINE\SOFTWARE" + uninstall + leaf, StringComparison.OrdinalIgnoreCase) ||
            path.Equals(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node" + uninstall + leaf, StringComparison.OrdinalIgnoreCase);
    }
}
