using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Duplicates;
using UninstallTools.Factory;

namespace FileAssistant.McpServer;

public sealed partial class PathEvidence
{
    private sealed record Installation(string Name, string Publisher, string? Location, string ProductName, string VendorName, string? ExecutableName)
    {
        public bool MatchesProduct(string value) => Same(value, Name) || Same(value, ProductName) ||
            (Location is not null && Same(value, Path.GetFileName(Location))) ||
            (ExecutableName is not null && Same(value, ExecutableName));
    }
    private sealed record Inventory(Installation[] Entries, string? Warning);
    private static readonly object InventoryGate = new();
    private static Inventory? CachedInventory;
    private static DateTimeOffset CachedInventoryAt;

    private static Inventory ReadInventory()
    {
        lock (InventoryGate)
        {
            if (CachedInventory is not null && DateTimeOffset.UtcNow - CachedInventoryAt < TimeSpan.FromSeconds(60))
                return CachedInventory;
        }
        Inventory fresh;
        try
        {
            var entries = new RegistryFactory([]).GetUninstallerEntries(_ => { });
            fresh = new(entries.Where(item => !item.IsUpdate && !string.IsNullOrWhiteSpace(item.DisplayName))
                .Select(item => new Installation(item.DisplayName, item.Publisher ?? "",
                    DuplicatePathPolicy.RegisteredLocation(item.InstallLocation, item.DisplayIcon, item.UninstallString),
                    item.DisplayNameTrimmed, item.PublisherTrimmed,
                    Path.GetFileNameWithoutExtension(DuplicatePathPolicy.RegisteredExe(item.DisplayIcon))))
                .ToArray(), null);
        }
        catch (Exception error)
        {
            fresh = new([], $"Installed-software evidence is unavailable: {error.GetBaseException().Message}");
        }
        lock (InventoryGate)
        {
            CachedInventory = fresh;
            CachedInventoryAt = DateTimeOffset.UtcNow;
        }
        return fresh;
    }

    private static readonly (string category, string path)[] Locations =
    [
        ("windows", Folder(Environment.SpecialFolder.Windows)),
        ("programFiles", Folder(Environment.SpecialFolder.ProgramFiles)),
        ("programFiles", Folder(Environment.SpecialFolder.ProgramFilesX86)),
        ("temp", Path.TrimEndingDirectorySeparator(Path.GetTempPath())),
        ("programData", Folder(Environment.SpecialFolder.CommonApplicationData)),
        ("appDataLocal", Folder(Environment.SpecialFolder.LocalApplicationData)),
        ("appDataRoaming", Folder(Environment.SpecialFolder.ApplicationData)),
        ("appDataLocalLow", Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow")),
        ("userProfile", Folder(Environment.SpecialFolder.UserProfile))
    ];

    private static readonly HashSet<string> DevelopmentDirectories = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".git", ".cache", "bin", "obj", ".gradle", ".nuget", ".venv", "__pycache__" };

    private static string Folder(Environment.SpecialFolder special) => Environment.GetFolderPath(special);

    private static string Category(string path)
    {
        var location = Locations.FirstOrDefault(item => item.path.Length != 0 && CleanupPathPolicy.Within(path, item.path)).category;
        if (location is "windows" or "programFiles") return location;
        if (path.Split(Path.DirectorySeparatorChar).Any(DevelopmentDirectories.Contains)) return "developmentCache";
        return location ?? (Same(path, Path.GetPathRoot(path)!) ? "volumeRoot" : "other");
    }

    private static object Ownership(string path, Inventory inventory)
    {
        var install = inventory.Entries.Where(item => item.Location is not null && CleanupPathPolicy.Within(path, item.Location))
            .OrderByDescending(item => item.Location!.Length).Take(8)
            .Select(item => new { name = item.Name, publisher = item.Publisher, evidencePath = item.Location }).ToArray();
        if (install.Length > 0) return new { status = "registeredInstall", matches = install };

        // BCU supplies registered products. A matching data-folder name is a hint, never
        // proof of ownership. An absent registration alone does not establish an uninstall.
        foreach (var (category, folder) in Locations)
        {
            if (category is not ("programData" or "appDataLocal" or "appDataRoaming" or "appDataLocalLow" or "programFiles") ||
                folder.Length == 0 || !CleanupPathPolicy.Within(path, folder) || Same(path, folder)) continue;
            var segments = Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar);
            var product = segments[0];
            var matches = inventory.Entries.Select(item =>
                {
                    var evidence = item.MatchesProduct(product) ? Path.Combine(folder, product) :
                        segments.Length > 1 && (Same(product, item.Publisher) || Same(product, item.VendorName)) &&
                        item.MatchesProduct(segments[1]) ? Path.Combine(folder, product, segments[1]) : null;
                    return new { name = item.Name, publisher = item.Publisher, evidencePath = evidence };
                }).Where(item => item.evidencePath is not null).Take(8).ToArray();
            if (matches.Length > 0) return new { status = "possibleProductData", matches };
            if (inventory.Warning is not null) break;
            var candidate = Path.Combine(folder, product);
            if (Directory.Exists(candidate) && (File.Exists(Path.Combine(candidate, "unins000.dat")) ||
                File.Exists(Path.Combine(candidate, "uninstall.log"))))
                return new { status = "possibleResidue", evidencePath = candidate, matches,
                    evidence = "Uninstaller metadata exists but no matching product registration was found. Uninstallation is unverified." };
            break;
        }
        return new { status = inventory.Warning is null ? "noRegisteredMatch" : "unknown", matches = Array.Empty<object>() };
    }
}
