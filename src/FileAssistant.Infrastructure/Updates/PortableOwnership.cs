using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if NETFRAMEWORK
using System.Reflection;
#else
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
#endif

namespace FileAssistant.Infrastructure.Updates;

internal static class PortableOwnership
{
    internal const string PathList = "app/Runtime/FileKite.package-paths.txt";
    private const string Resource = "FileKite.PortableFiles";

    internal static HashSet<string> Read(string root)
    {
        string uninstaller = Path.Combine(root, PortableManifest.Uninstaller);
        PortableUpdate.CheckLinks(uninstaller);
        var files = new HashSet<string>(UpdatePackage.Names);
        try
        {
            if (File.Exists(uninstaller) && new FileInfo(uninstaller).Length <= PortableManifest.MaxBytes)
            {
                using var stream = OpenInventory(uninstaller);
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        var fields = line.Split('\t');
                        if (fields.Length != 2 || fields[0].Length != 64 || !fields[0].All(Uri.IsHexDigit))
                            throw new InvalidDataException("Invalid embedded package inventory.");
                        var path = fields[1].Replace('\\', '/');
                        if (!UpdatePackage.IsFilePath(path) || !files.Add(path))
                            throw new InvalidDataException("Invalid embedded package path.");
                    }
                    files.Add(PortableManifest.Uninstaller);
                    if (UpdatePackage.RequiredPaths.All(files.Contains)) return files;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or InvalidDataException) { }

        // A missing/damaged uninstaller can itself be repaired from the full package.
        string list = Path.Combine(root, PathList);
        PortableUpdate.CheckLinks(list);
        if (File.Exists(list) && new FileInfo(list).Length <= PortableManifest.MaxBytes)
        {
            var fallback = new HashSet<string>(File.ReadAllLines(list), UpdatePackage.Names);
            if (UpdatePackage.RequiredPaths.All(fallback.Contains) && fallback.All(UpdatePackage.IsFilePath)) return fallback;
        }
        throw new InvalidDataException("Cannot establish ownership of the existing installation files.");
    }

    private static Stream? OpenInventory(string path)
    {
#if NETFRAMEWORK
        // Read resources without executing code or locking the installed uninstaller.
        return Assembly.ReflectionOnlyLoad(File.ReadAllBytes(path)).GetManifestResourceStream(Resource);
#else
        using var input = File.OpenRead(path);
        using var pe = new PEReader(input);
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader == null) return null;
        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            if (!resource.Implementation.IsNil || metadata.GetString(resource.Name) != Resource) continue;
            var section = pe.GetSectionData(pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress);
            var reader = section.GetReader();
            if (resource.Offset > reader.Length - 4) throw new InvalidDataException("Invalid package inventory offset.");
            reader.Offset = (int)resource.Offset;
            int length = reader.ReadInt32();
            if (length < 0 || length > reader.RemainingBytes) throw new InvalidDataException("Invalid package inventory length.");
            return new MemoryStream(reader.ReadBytes(length));
        }
        return null;
#endif
    }
}
