using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace FileAssistant.Infrastructure.Updates;

internal sealed class UpdatePermissionException(UnauthorizedAccessException failure) : IOException(failure.Message, failure);

public static class PortableUpdate
{
    public static string Executable(string appDirectory)
    {
        string grouped = Path.Combine(appDirectory, "Runtime", "FileAssistant.App.exe");
        if (UpdatePackage.Names.Equals(new DirectoryInfo(appDirectory).Name, "app") &&
            (File.Exists(grouped) || File.Exists(Path.Combine(appDirectory, "Runtime", "FileAssistant.App.deps.json"))) &&
            (File.Exists(Path.Combine(appDirectory, "..", "FileKite.exe")) ||
             File.Exists(Path.Combine(appDirectory, "..", PortableManifest.Uninstaller)))) return Path.GetFullPath(grouped);
        return Path.Combine(Path.GetFullPath(appDirectory), "FileAssistant.App.exe");
    }

    public static void Install(string appDirectory, string packagePath, string sha256, string profileDirectory, Action? beforeCommit = null)
    {
        string executable = Executable(appDirectory);
        string runtime = Path.GetDirectoryName(executable)!;
        var app = new DirectoryInfo(appDirectory);
        bool grouped = !UpdatePackage.Names.Equals(runtime.TrimEnd(Path.DirectorySeparatorChar), app.FullName.TrimEnd(Path.DirectorySeparatorChar));
        if (!grouped && (!File.Exists(executable) || !File.Exists(Path.Combine(runtime, "FileAssistant.App.deps.json"))))
            throw new InvalidDataException("The FileKite installation could not be identified.");
        string root = grouped ? app.Parent!.FullName : app.FullName;
        if (UpdatePackage.Names.Equals(root, Path.GetPathRoot(root))) throw new InvalidDataException("Invalid installation directory.");
        CheckLinks(root);
        string defaultProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FileAssistant");
        var protectedFolders = new List<string> { Path.GetFullPath(profileDirectory), defaultProfile };
        if (!grouped) protectedFolders.Add(Path.Combine(app.FullName, "Engines"));
        if (protectedFolders.Any(folder => Within(root, folder))) throw new InvalidDataException("Installation overlaps user data.");

        // Keep this handle open through extraction. No writer can change the file between hashing and staging.
        using var input = File.OpenRead(packagePath);
        using var hash = SHA256.Create();
        if (!UpdatePackage.Names.Equals(sha256, BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "")))
            throw new InvalidDataException("The update package has changed since it was verified.");
        input.Position = 0;
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var files = UpdatePackage.Files(zip, out var delta, out var changed);
        Dictionary<string, ManifestFile>? baseline = null;
        if (delta != null)
        {
            if (!grouped || !delta.MatchesBase(root, default))
                throw new InvalidDataException("The installed files no longer match the delta base.");
            baseline = delta.BaseFiles!.ToDictionary(f => Path.GetFullPath(Path.Combine(root, f.Path)), UpdatePackage.Names);
            files.Remove(PortableManifest.DeltaEntry);
        }
        // New portable packages include an ownership list inside the normal runtime tree.
        // Legacy full packages keep their original external-engine policy.
        bool managedFull = grouped && delta == null && files.ContainsKey(PortableOwnership.PathList) && files.ContainsKey(PortableManifest.Uninstaller);
        var owned = managedFull ? PortableOwnership.Read(root) : null;

        string Target(string name)
        {
            string path = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));
            if (!Within(path, root) || protectedFolders.Any(folder => Within(path, folder) || Within(folder, path)))
                throw new InvalidDataException("Update would modify a protected path: " + path);
            CheckLinks(path);
            return path;
        }
        string work = Path.Combine(root, ".filekite-update-" + Guid.NewGuid().ToString("N"));
        string staging = Path.Combine(work, "new");
        string backup = Path.Combine(work, "backup");
        var changes = new List<Change>();
        var newDirectories = new List<string>();
        bool clean = true, replacing = true;
        try
        {
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(backup);
            var entries = new List<(string? Stage, string Target)>();
            var targets = new HashSet<string>(UpdatePackage.Names);
            var buffer = new byte[81920];
            foreach (var pair in files)
            {
                string name = pair.Key;
                bool engine = name.StartsWith("app/Engines/", StringComparison.OrdinalIgnoreCase);
                if (engine && !managedFull) continue;
                if (!grouped)
                {
                    if (name.StartsWith(UpdatePackage.Runtime, StringComparison.OrdinalIgnoreCase)) name = name.Substring(UpdatePackage.Runtime.Length);
                    else if (name.StartsWith("app/Licenses/", StringComparison.OrdinalIgnoreCase)) name = name.Substring(4);
                    else continue;
                }
                string target = Target(name);
                if (!targets.Add(target)) throw new InvalidDataException("Duplicate installation target.");
                if (owned != null && !owned.Contains(name) && File.Exists(target))
                    throw new InvalidDataException("An existing file conflicts with a new package path: " + target);
                if (managedFull && engine && File.Exists(target))
                {
                    using var current = File.OpenRead(target);
                    using var sourceFile = pair.Value.Open();
                    using var digest = SHA256.Create();
                    if (current.Length == pair.Value.Length && digest.ComputeHash(current).SequenceEqual(digest.ComputeHash(sourceFile))) continue;
                }
                string stage = Path.Combine(staging, entries.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using var source = pair.Value.Open();
                using var output = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Position + count > pair.Value.Length) throw new InvalidDataException("Invalid ZIP entry length.");
                    output.Write(buffer, 0, count);
                }
                if (output.Position != pair.Value.Length) throw new InvalidDataException("Incomplete ZIP entry.");
                if (changed != null)
                {
                    output.Position = 0;
                    if (!PortableManifest.MatchesHash(output, changed[name].Hash, default))
                        throw new InvalidDataException("Delta payload hash mismatch: " + name);
                }
                entries.Add((stage, target));
            }

            if (delta != null)
                foreach (string name in delta.Deleted!) entries.Add((null, Target(name)));
            foreach (var entry in entries)
            {
                CheckLinks(entry.Target);
                EnsureDirectory(Path.GetDirectoryName(entry.Target)!, newDirectories);
                string? previous = null;
                if (File.Exists(entry.Target))
                {
                    if (owned != null && !owned.Contains(entry.Target.Substring(root.Length + 1).Replace('\\', '/')))
                        throw new InvalidDataException("A new package path is already occupied: " + entry.Target);
                    previous = Path.Combine(backup, changes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    // Move instead of truncating in place: existing hard links retain their original data.
                    File.Move(entry.Target, previous);
                }
                var change = new Change(entry.Target, previous);
                changes.Add(change);
                if (baseline != null)
                {
                    bool existed = baseline.TryGetValue(entry.Target, out var expected);
                    if (existed != (previous != null)) throw new InvalidDataException("Delta target changed during installation.");
                    if (previous != null)
                    {
                        using var original = File.OpenRead(previous);
                        if (!PortableManifest.MatchesHash(original, expected!.Hash, default))
                            throw new InvalidDataException("A delta target changed during installation: " + entry.Target);
                    }
                }
                if (entry.Stage != null)
                {
                    File.Move(entry.Stage, entry.Target);
                    change.Installed = true;
                }
            }
            replacing = false;
            beforeCommit?.Invoke();
        }
        catch (Exception failure)
        {
            var errors = new List<Exception>();
            foreach (var change in Enumerable.Reverse(changes))
            {
                try
                {
                    CheckLinks(change.Target);
                    if (change.Installed) File.Delete(change.Target);
                    if (change.Backup != null) File.Move(change.Backup, change.Target);
                }
                catch (Exception repair) { errors.Add(repair); }
            }
            foreach (var dir in Enumerable.Reverse(newDirectories))
            {
                try { CheckLinks(dir); Directory.Delete(dir); }
                catch (IOException) { } // Retain directories that another process has populated.
                catch (UnauthorizedAccessException) { }
                catch (InvalidDataException) { } // A new link belongs to the other process.
            }
            if (errors.Count != 0)
            {
                clean = false;
                errors.Insert(0, failure);
                throw new AggregateException("Rollback could not finish. Original files were retained in " + backup, errors);
            }
            if (replacing && failure is UnauthorizedAccessException denied) throw new UpdatePermissionException(denied);
            throw;
        }
        finally
        {
            if (clean)
            {
                try { if (Directory.Exists(work)) { CheckLinks(work); Directory.Delete(work, true); } }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidDataException) { }
            }
        }
    }

    private sealed class Change(string target, string? backup)
    {
        internal readonly string Target = target;
        internal readonly string? Backup = backup;
        internal bool Installed;
    }

    private static void EnsureDirectory(string directory, List<string> created)
    {
        if (Directory.Exists(directory)) return;
        EnsureDirectory(Path.GetDirectoryName(directory)!, created);
        Directory.CreateDirectory(directory);
        created.Add(directory);
    }

    internal static bool Within(string path, string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        return UpdatePackage.Names.Equals(path, folder) || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static void CheckLinks(string path)
    {
        for (string? part = Path.GetFullPath(path); part != null; part = Path.GetDirectoryName(part))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(part); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A link in the installation path prevents safe replacement: " + part);
        }
    }
}
