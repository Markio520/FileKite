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
    private const long MaxExpandedSize = 4L << 30;

#if !NETFRAMEWORK
    public static string Validate(string packagePath, CancellationToken cancellationToken)
    {
        using var input = File.OpenRead(packagePath);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, true);
        var files = Files(zip);
        var buffer = new byte[81920];
        foreach (var file in files.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var source = file.Open();
            uint crc = uint.MaxValue;
            long length = 0;
            int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                length += count;
                if (length > file.Length) throw new InvalidDataException("Invalid ZIP entry length.");
                for (int i = 0; i < count; i++) crc = CrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
            }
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

    internal static Dictionary<string, ZipArchiveEntry> Files(ZipArchive zip)
    {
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
            if (!Allowed(relative, directory)) throw new InvalidDataException("Unexpected package path: " + name);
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
        foreach (string required in Required.Select(f => Runtime + f).Concat(new[] { "FileKite.exe" }))
            if (!files.TryGetValue(required, out var entry) || entry.Length == 0)
                throw new InvalidDataException("Missing required release file: " + required);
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
