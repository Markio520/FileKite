using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace FileAssistant.Infrastructure.Updates;

public static class UpdatePackage
{
    internal const string Runtime = "app/Runtime/";
    internal static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly string[] Required = { "FileAssistant.App.exe", "FileAssistant.App.dll",
        "FileAssistant.App.runtimeconfig.json", "FileAssistant.App.deps.json", "FileAssistant.App.pri" };
    internal static IEnumerable<string> RequiredPaths => Required.Select(f => Runtime + f).Concat(new[] { "FileKite.exe" });
    internal static bool IsFilePath(string? path) => !string.IsNullOrEmpty(path) && !path!.Contains("\\") &&
        !path.Split('/').Any(UnsafeComponent) && Allowed(path, false);
    private const long MaxExpandedSize = 4L << 30;

#if !NETFRAMEWORK
    public static string Validate(string packagePath, CancellationToken cancellationToken, string? deltaManifestHash = null)
    {
        using var input = File.OpenRead(packagePath);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, true);
        var files = Files(zip, out _, out var changed);
        bool delta = files.TryGetValue(PortableManifest.DeltaEntry, out var descriptor);
        if (delta != (deltaManifestHash != null)) throw new InvalidDataException("Unexpected update package type.");
        if (delta)
        {
            using var metadata = descriptor!.Open();
            if (!PortableManifest.MatchesHash(metadata, deltaManifestHash!, cancellationToken))
                throw new InvalidDataException("Delta metadata does not match this release.");
        }
        var buffer = new byte[81920];
        foreach (var (name, file) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = file.Open();
            using var payloadHash = changed != null && changed.ContainsKey(name) ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            uint crc = uint.MaxValue;
            long length = 0;
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                length += count;
                if (length > file.Length) throw new InvalidDataException("Invalid ZIP entry length.");
                payloadHash?.AppendData(buffer, 0, count);
                for (int i = 0; i < count; i++) crc = CrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
            }
            if (payloadHash != null && !Names.Equals(Convert.ToHexString(payloadHash.GetHashAndReset()), changed![name].Hash))
                throw new InvalidDataException("Delta payload hash mismatch: " + name);
            if (length != file.Length || ~crc != file.Crc32) throw new InvalidDataException("ZIP checksum mismatch: " + file.FullName);
        }
        input.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        var value = (uint)i;
        for (int bit = 0; bit < 8; bit++)
            value = (value & 1) == 0 ? value >> 1 : 0xedb88320u ^ (value >> 1);
        return value;
    }).ToArray();
#endif

    internal static Dictionary<string, ZipArchiveEntry> Files(ZipArchive zip, out PortableManifest? delta,
        out Dictionary<string, ManifestFile>? changed)
    {
        delta = null;
        changed = null;
        var files = new Dictionary<string, ZipArchiveEntry>(Names);
        var directories = new HashSet<string>(Names);
        long total = 0;
        if (zip.Entries.Count > 32768) throw new InvalidDataException("Too many files in the update.");
        bool? wrapped = null;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            bool directory = name.EndsWith("/", StringComparison.Ordinal);
            var components = (directory ? name.Substring(0, name.Length - 1) : name).Split('/');
            if (components.Any(UnsafeComponent) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("Unsafe ZIP path: " + name);
            bool hasWrapper = Names.Equals(components[0], "FileKite");
            if (wrapped.HasValue && wrapped != hasWrapper) throw new InvalidDataException("Mixed package roots.");
            wrapped = hasWrapper;
            if (hasWrapper && components.Length == 1 && directory) continue;
            string relative = string.Join("/", components.Skip(hasWrapper ? 1 : 0));
            if (!Allowed(relative, directory) && (directory || !Names.Equals(relative, PortableManifest.DeltaEntry))) throw new InvalidDataException("Unexpected package path: " + name);
            if (directory)
            {
                if (entry.Length != 0 || files.ContainsKey(relative)) throw new InvalidDataException("Conflicting ZIP entries.");
                directories.Add(relative);
            }
            else
            {
                if (files.ContainsKey(relative) || directories.Contains(relative)) throw new InvalidDataException("Duplicate ZIP entry: " + name);
                if (entry.Length < 0 || entry.Length > MaxExpandedSize - total) throw new InvalidDataException("Update is too large.");
                total += entry.Length;
                files.Add(relative, entry);
            }
            int slash = relative.LastIndexOf('/');
            while (slash > 0)
            {
                string parent = relative.Substring(0, slash);
                if (files.ContainsKey(parent)) throw new InvalidDataException("ZIP path is also a file: " + parent);
                directories.Add(parent);
                slash = parent.LastIndexOf('/');
            }
        }
        if (files.TryGetValue(PortableManifest.DeltaEntry, out var metadata))
        {
            delta = PortableManifest.FromZip(metadata);
            changed = delta.Changed();
            if (files.Count != changed.Count + 1 || changed.Values.Any(f =>
                !files.TryGetValue(f.Path, out var payload) || payload.Length != f.Size))
                throw new InvalidDataException("Delta payload differs from its manifest.");
            return files;
        }
        foreach (string required in RequiredPaths)
            if (!files.TryGetValue(required, out var entry) || entry.Length == 0)
                throw new InvalidDataException("Missing required release file: " + required);
        if (files.ContainsKey(PortableOwnership.PathList) &&
            (!files.TryGetValue(PortableManifest.Uninstaller, out var uninstaller) || uninstaller.Length == 0 ||
             !files.Keys.Any(p => p.StartsWith("app/Engines/", StringComparison.OrdinalIgnoreCase)) ||
             !files.Keys.Any(p => p.StartsWith("app/Licenses/", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Incomplete self-contained portable package.");
        return files;
    }

    private static bool Allowed(string path, bool directory)
    {
        if (directory && Names.Equals(path, "app")) return true;
        foreach (string group in new[] { "app/Runtime", "app/Engines", "app/Licenses" })
            if ((directory && Names.Equals(path, group)) || path.StartsWith(group + "/", StringComparison.OrdinalIgnoreCase)) return true;
        return !directory && new[] { "FileKite.exe", "卸载 FileKite.exe", "LICENSE.txt", "README.txt",
            "README.md", "CHANGELOG.md", "NOTICE.txt", "THIRD-PARTY-NOTICES.txt" }.Contains(path, Names);
    }

    private static bool UnsafeComponent(string part)
    {
        if (part.Length == 0 || part.Length > 255 || part.EndsWith(".", StringComparison.Ordinal) ||
            part.EndsWith(" ", StringComparison.Ordinal) || part.Contains("~") ||
            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return true;
        var device = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" || device == "CONIN$" ||
            device == "CONOUT$" || (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) ||
            device.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".IndexOf(device[3]) >= 0);
    }
}
