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
        var scan = ScanCandidates(selected with { InstallLocation = plan.InstallPath }, others, progress, token);
        return scan with
        {
            DirectPlan = plan,
            Residues = scan.Residues.Where(candidate => candidate.Confidence >= 5 &&
                (candidate.Kind is ResidueKind.File or ResidueKind.Directory
                    ? !Overlaps(candidate.Path, plan.InstallPath) && !Overlaps(candidate.Path, OwnProfileDirectory) &&
                        !otherLocations.Any(location => Overlaps(candidate.Path, location))
                    : !Overlaps(candidate.Path, plan.Registration.Path) &&
                        !others.Any(other => !string.IsNullOrEmpty(other.RegistryPath) && Overlaps(candidate.Path, other.RegistryPath)))).ToArray()
        };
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
            candidates.TryGetValue(candidate.Id, out var fresh) && candidate.Fingerprint == fresh.Fingerprint ? fresh : null).ToArray();
        if (current.DirectPlan != reviewed || checkedResidues.Any(item => item is null))
            throw new IOException("卸载清单已变化，请重新检查后确认。");

        var results = new List<CleanupResult>();
        if (reviewed.InstallDirectory is { } install)
        {
            results.AddRange(RegistryCleanup.Remove([install], request.Method, progress, token).Results);
            if (results.Any(result => result.Status != CleanupStatus.Succeeded))
                return new() { Results = results.ToArray() };
        }
        // Leave the installed-app entry in place if program files cannot be removed.
        results.AddRange(RegistryCleanup.Remove([reviewed.Registration], request.Method, progress, token, backupRegistry: true).Results);
        bool removed = results.Last().Status == CleanupStatus.Succeeded && !RegistrationExists(selected.Id);
        if (removed && checkedResidues.Length > 0)
            results.AddRange(RegistryCleanup.Remove(checkedResidues.OfType<CleanupResidue>().ToArray(), request.Method, progress, token, backupRegistry: true).Results);
        return new() { Results = results.ToArray(), SoftwareRegistrationRemoved = removed };
    }

    private static DirectUninstallPlan PrepareDirectPlan(InstalledSoftware selected, List<ApplicationUninstallerEntry> entries, CancellationToken token)
    {
        var entry = entries.SingleOrDefault(item => string.Equals(item.RegistryPath, selected.Id, StringComparison.OrdinalIgnoreCase))
            ?? throw new IOException("软件登记已不存在，请刷新列表。");
        var fresh = ToSoftware(entry);
        if (fresh.Fingerprint != selected.Fingerprint || !fresh.CanDirectUninstall || DirectDirectory(entry) is not { } directory)
            throw new IOException("无法确认此软件的独立安装目录，请刷新后使用可用的卸载方式。");

        if (entries.Any(other => other != entry && RegisteredLocations(other).Any(location => Overlaps(location, directory))))
            throw new IOException("安装目录与其他软件共用，无法单独执行自主卸载。");
        if (HasRegisteredService(directory))
            throw new IOException("安装目录包含已登记的服务或驱动，请使用软件提供的卸载方式。");

        CleanupResidue? install = FileCleanupEngine.IsGone(directory) ? null : Create(ResidueKind.Directory, directory, "软件安装目录");
        return new(directory, install, Create(ResidueKind.RegistryKey, fresh.Id, "软件卸载登记"));

        CleanupResidue Create(ResidueKind kind, string path, string reason) => new(
            RegistryCleanup.Hash(new { kind, path }), kind, path, null, 5, reason,
            RegistryCleanup.Fingerprint(kind, path, null, token), fresh.Id);
    }

    private static string? DirectDirectory(ApplicationUninstallerEntry entry)
    {
        if (entry.UninstallerKind is not (UninstallerType.Unknown or UninstallerType.Nsis or UninstallerType.InnoSetup) ||
            !IsDesktopRegistration(entry.RegistryPath, entry.RegistryKeyName)) return null;
        var location = LocalPath(entry.InstallLocation);
        var icon = ParentOfExecutable(IconPath(entry.DisplayIcon));
        var command = ParentOfExecutable(CommandPath(entry.UninstallString));
        // With a missing InstallLocation, require two independent registered paths in the same folder.
        var directory = location ?? (string.Equals(icon, command, StringComparison.OrdinalIgnoreCase) ? icon : null);
        if (directory is null || !string.Equals(directory, icon, StringComparison.OrdinalIgnoreCase) &&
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
