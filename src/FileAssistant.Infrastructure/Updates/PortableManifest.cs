using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Threading;

namespace FileAssistant.Infrastructure.Updates;

[DataContract]
internal sealed class ManifestFile
{
    [DataMember(Name = "path", IsRequired = true)] public string Path { get; set; } = "";
    [DataMember(Name = "size", IsRequired = true)] public long Size { get; set; }
    [DataMember(Name = "sha256", IsRequired = true)] public string Hash { get; set; } = "";
    [DataMember(Name = "group", IsRequired = true)] public string Group { get; set; } = "";
    internal bool Same(ManifestFile other) => Size == other.Size && UpdatePackage.Names.Equals(Hash, other.Hash);
}

[DataContract]
internal sealed class PortableManifest
{
    internal const string DeltaEntry = "FileKite.delta.json";
    internal const string Uninstaller = "卸载 FileKite.exe";
    internal const int MaxBytes = 32 * 1024 * 1024;

    [DataMember(Name = "schema", IsRequired = true)] public int Schema { get; set; }
    [DataMember(Name = "version", IsRequired = true)] public string Version { get; set; } = "";
    [DataMember(Name = "architecture", IsRequired = true)] public string Architecture { get; set; } = "";
    [DataMember(Name = "files", IsRequired = true)] public ManifestFile[] Files { get; set; } = [];
    [DataMember(Name = "baseVersion")] public string? BaseVersion { get; set; }
    [DataMember(Name = "baseFiles")] public ManifestFile[]? BaseFiles { get; set; }
    [DataMember(Name = "deleted")] public string[]? Deleted { get; set; }

    internal static PortableManifest Read(Stream stream)
    {
        try
        {
            var serializer = new DataContractJsonSerializer(typeof(PortableManifest));
            var manifest = (PortableManifest?)serializer.ReadObject(stream);
            if (manifest == null || manifest.Schema != 1 || !System.Version.TryParse(manifest.Version, out _) ||
                manifest.Architecture is not ("x64" or "x86" or "arm64"))
                throw new InvalidDataException("Unsupported FileKite package manifest.");
            return manifest;
        }
        catch (SerializationException e) { throw new InvalidDataException("Invalid FileKite package manifest.", e); }
        catch (System.Xml.XmlException e) { throw new InvalidDataException("Invalid FileKite manifest encoding.", e); }
    }

    internal Dictionary<string, ManifestFile> Changed()
    {
        if (!System.Version.TryParse(BaseVersion, out var previous) || previous >= new System.Version(Version) || Deleted == null)
            throw new InvalidDataException("Invalid delta base version or deletion list.");
        var baseline = Index(BaseFiles);
        var target = Index(Files);
        var removed = new HashSet<string>(baseline.Keys.Except(target.Keys, UpdatePackage.Names), UpdatePackage.Names);
        if (removed.Count != Deleted.Length || !removed.SetEquals(Deleted))
            throw new InvalidDataException("Delta deletions differ from the package inventories.");
        var changed = target.Values.Where(f => UpdatePackage.Names.Equals(f.Path, Uninstaller) ||
            !baseline.TryGetValue(f.Path, out var old) || !old.Same(f)).ToDictionary(f => f.Path, UpdatePackage.Names);
        if (changed.Values.Any(f => f.Group == "Engines") || removed.Any(p => baseline[p].Group == "Engines"))
            throw new InvalidDataException("Engine changes require the full package.");
        return changed;
    }

    private static Dictionary<string, ManifestFile> Index(ManifestFile[]? files)
    {
        var index = new Dictionary<string, ManifestFile>(UpdatePackage.Names);
        if (files == null || files.Length > 32768) throw new InvalidDataException("Invalid manifest file count.");
        foreach (var f in files)
        {
            if (f == null || !UpdatePackage.IsFilePath(f.Path) || f.Size < 0 || f.Hash == null || f.Hash.Length != 64 ||
                !f.Hash.All(Uri.IsHexDigit) || index.ContainsKey(f.Path) ||
                f.Group != (f.Path.StartsWith("app/Engines/", StringComparison.OrdinalIgnoreCase) ? "Engines" : "Application"))
                throw new InvalidDataException("Invalid manifest file.");
            index.Add(f.Path, f);
        }
        if (!UpdatePackage.RequiredPaths.Concat(new[] { Uninstaller }).All(index.ContainsKey) ||
            !index.Values.Any(f => f.Group == "Engines"))
            throw new InvalidDataException("Incomplete portable inventory.");
        return index;
    }

    internal bool MatchesBase(string root, CancellationToken token)
    {
        var changed = Changed();
        var owned = new HashSet<string>(BaseFiles!.Select(f => f.Path), UpdatePackage.Names);
        // An incorrect previous manifest must never turn a mixed-in file into a deletion target.
        if (!owned.SetEquals(PortableOwnership.Read(root))) return false;
        foreach (var path in changed.Keys.Where(p => !owned.Contains(p)))
        {
            var target = Path.Combine(root, path);
            PortableUpdate.CheckLinks(target);
            if (File.Exists(target) || Directory.Exists(target)) return false;
        }
        foreach (var file in BaseFiles!)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(root, file.Path);
            PortableUpdate.CheckLinks(path);
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Size) return false;
            using var input = info.OpenRead();
            if (!MatchesHash(input, file.Hash, token)) return false;
        }
        return true;
    }

    internal static bool MatchesHash(Stream input, string expected, CancellationToken token)
    {
        using var hash = SHA256.Create();
        var buffer = new byte[81920];
        int n;
        while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            token.ThrowIfCancellationRequested();
            hash.TransformBlock(buffer, 0, n, buffer, 0);
        }
        hash.TransformFinalBlock(buffer, 0, 0);
        return UpdatePackage.Names.Equals(BitConverter.ToString(hash.Hash!).Replace("-", ""), expected);
    }

    internal static PortableManifest FromZip(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxBytes) throw new InvalidDataException("Delta metadata is too large.");
        using var stream = entry.Open();
        return Read(stream);
    }
}
