using System.Text.Json;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.McpServer;

public sealed partial class PathEvidence
{
    internal static object ScanResidues(string[] roots, CancellationToken token, bool refresh = false)
    {
        var inventory = ReadInventory(refresh);
        var warnings = new List<string>();
        if (inventory.Warning is { } warning) warnings.Add(warning);
        var items = new List<object>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                CleanupPathPolicy.CheckAncestors(root);
                var data = SpaceFileMetadata.Read(root);
                if (data.Cloud || data.Stamp.IsReparsePoint) { warnings.Add("Skipped link/cloud item: " + root); continue; }
                Add(root, data, selected: true);
                if (!data.Stamp.IsDirectory) continue;
                foreach (var path in Directory.EnumerateDirectories(root))
                {
                    token.ThrowIfCancellationRequested();
                    if (visited.Count >= 500) { warnings.Add("Examined up to 500 direct folders. Narrow the scan scope."); break; }
                    try { Add(path, SpaceFileMetadata.Read(path), selected: false); }
                    catch (Exception error) when (SpaceScanner.IsFileError(error)) { if (warnings.Count < 10) warnings.Add(error.Message); }
                }
            }
            catch (Exception error) when (SpaceScanner.IsFileError(error)) { warnings.Add(root + " · " + error.Message); }
        }
        return new { kind = "residue", scanId = Guid.NewGuid().ToString("N"), items, warnings };

        void Add(string path, SpaceFileMetadata.Metadata data, bool selected)
        {
            if (!visited.Add(path) || data.Cloud || data.Stamp.IsReparsePoint) return;
            var ownership = JsonSerializer.SerializeToElement(Ownership(path, inventory), McpSession.Json);
            var status = ownership.GetProperty("status").GetString();
            // No registration alone is insufficient evidence for declaring a residue.
            var marker = data.Stamp.IsDirectory && status == "noRegisteredMatch" ?
                new[] { "unins000.dat", "uninstall.log" }.FirstOrDefault(name => File.Exists(Path.Combine(path, name))) : null;
            if (marker is not null)
            {
                status = "possibleResidue";
                ownership = JsonSerializer.SerializeToElement(new { status, evidencePath = Path.Combine(path, marker),
                    evidence = "Uninstaller metadata exists without a matching registration. Uninstallation is unverified.", matches = Array.Empty<object>() });
            }
            if (status == "possibleResidue" && inventory.Entries.Any(i => i.Location != null && CleanupPathPolicy.Within(i.Location, path)))
            {
                status = "registeredInstall";
                ownership = JsonSerializer.SerializeToElement(new { status, matches = inventory.Entries
                    .Where(i => i.Location != null && CleanupPathPolicy.Within(i.Location, path)).Take(8)
                    .Select(i => new { name = i.Name, evidencePath = i.Location }) });
            }
            if (!selected && status is "noRegisteredMatch" or "unknown") return;
            items.Add(new { path, name = Path.GetFileName(path), kind = data.Stamp.IsDirectory ? "directory" : "file",
                sizeBytes = data.Stamp.IsDirectory ? (long?)null : data.Length, status, ownership, modifiedUtc = DateTime.FromFileTimeUtc(data.Stamp.Modified) });
        }
    }
}
