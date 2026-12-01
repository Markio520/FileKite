using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

internal static class PortablePackageFiles
{
    private const uint ReadAttributes = 0x80, ReadData = 0x80000000, DeleteAccess = 0x10000;
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const string Launcher = "FileKite.exe";
    private const string RuntimeProgram = @"app\Runtime\FileAssistant.App.exe";
    private const string LegacyProgram = @"app\FileAssistant.App.exe";

    internal static Dictionary<string, string> ReadInventory()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("FileKite.PortableFiles")))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var fields = line.Split('\t');
                if (fields.Length != 2 || fields[0].Length != 64 || !IsPackagePath(fields[1]))
                    throw new InvalidDataException("便携包文件清单无效。");
                files.Add(fields[1], fields[0]);
            }
        }
        if (!files.ContainsKey(Launcher) || !files.ContainsKey(MainProgram(files)))
            throw new InvalidDataException("便携包文件清单不完整。");
        return files;
    }

    private static string MainProgram(Dictionary<string, string> files)
    {
        return files.ContainsKey(RuntimeProgram) ? RuntimeProgram : LegacyProgram;
    }

    internal static string[] ReadDirectories()
    {
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("FileKite.PortableDirectories")))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line != "app" && (!line.StartsWith(@"app\", StringComparison.Ordinal) || !IsPackagePath(line)))
                    throw new InvalidDataException("便携包目录清单无效。");
                directories.Add(line);
            }
        }
        if (!directories.Contains("app")) throw new InvalidDataException("便携包目录清单不完整。");
        return directories.OrderByDescending(path => path.Length).ToArray();
    }

    private static bool IsPackagePath(string relative)
    {
        if (relative == Launcher || relative == "README.txt" || relative == "LICENSE.txt" || relative == "卸载 FileKite.exe") return true;
        if (!relative.StartsWith(@"app\", StringComparison.Ordinal) || relative.IndexOfAny(new[] { '/', ':' }) >= 0) return false;
        foreach (string part in relative.Split('\\'))
            if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return true;
    }

    internal static bool HasKnownProgram(string directory, Dictionary<string, string> files)
    {
        return Matches(directory, Launcher, files) || Matches(directory, MainProgram(files), files);
    }

    internal static bool Matches(string directory, string relative, Dictionary<string, string> files)
    {
        string hash;
        if (!files.TryGetValue(relative, out hash)) return false;
        try { return CheckFile(directory, relative, hash, false) == FileResult.Confirmed; }
        catch (Win32Exception) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static List<string> Remove(string directory, Dictionary<string, string> files, List<string> errors)
    {
        var directories = ReadDirectories();
        string program = MainProgram(files);
        var retained = new List<string>();
        foreach (var entry in files)
        {
            if (entry.Key != Launcher && entry.Key != program)
                RemoveFile(directory, entry.Key, entry.Value, retained, errors);
        }
        // Leave a package identifier for another attempt if a dependency is locked.
        if (errors.Count == 0)
        {
            RemoveFile(directory, program, files[program], retained, errors);
            RemoveEmptyDirectories(directory, directories, errors);
            if (errors.Count == 0) RemoveFile(directory, Launcher, files[Launcher], retained, errors);
        }
        return retained;
    }

    internal static int RemoveEmptyDirectories(string directory, string[] directories, List<string> errors)
    {
        int removed = 0;
        foreach (string relative in directories)
        {
            string path = Path.Combine(directory, relative);
            try
            {
                if (WithPinnedParents(path, () => RemoveEmptyDirectory(path)) == FileResult.Confirmed) removed++;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception)) throw;
                errors.Add(relative + "：" + error.Message);
            }
        }
        return removed;
    }

    private static FileResult RemoveEmptyDirectory(string path)
    {
        using (var handle = Open(path, ReadAttributes | DeleteAccess, FileShare.Read, BackupSemantics))
        {
            if (handle == null) return FileResult.Missing;
            if ((Attributes(handle).Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return FileResult.Retained;

            // Windows refuses to mark a nonempty directory for deletion. There is no recursive operation.
            byte delete = 1;
            if (SetFileInformationByHandle(handle, 4, ref delete, 1)) return FileResult.Confirmed;
            int error = Marshal.GetLastWin32Error();
            if (error == 145) return FileResult.Retained; // ERROR_DIR_NOT_EMPTY
            throw new Win32Exception(error);
        }
    }

    private static void RemoveFile(string directory, string relative, string hash, List<string> retained, List<string> errors)
    {
        try
        {
            if (CheckFile(directory, relative, hash, true) == FileResult.Retained) retained.Add(relative);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is Win32Exception)) throw;
            errors.Add(relative + "：" + error.Message);
        }
    }

    private enum FileResult { Missing, Retained, Confirmed }

    private static FileResult CheckFile(string directory, string relative, string hash, bool remove)
    {
        if (!IsPackagePath(relative)) return FileResult.Retained;
        string path = Path.Combine(directory, relative);
        return WithPinnedParents(path, () =>
        {
            using (var handle = Open(path, ReadData | (remove ? DeleteAccess : 0), FileShare.Read, BackupSemantics))
            {
                if (handle == null) return FileResult.Missing;
                var info = Attributes(handle);
                if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.Links != 1)
                    return FileResult.Retained;
                using (var stream = new FileStream(handle, FileAccess.Read))
                using (var sha = SHA256.Create())
                {
                    var actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    if (!string.Equals(actual, hash, StringComparison.OrdinalIgnoreCase)) return FileResult.Retained;
                    if (remove)
                    {
                        byte delete = 1;
                        if (!SetFileInformationByHandle(handle, 4, ref delete, 1))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                    return FileResult.Confirmed;
                }
            }
        });
    }

    private static FileResult WithPinnedParents(string path, Func<FileResult> action)
    {
        var ancestors = new Stack<string>();
        for (var parent = new DirectoryInfo(Path.GetDirectoryName(path)); parent != null; parent = parent.Parent)
            ancestors.Push(parent.FullName);

        // Pin every parent against renames while checking and deleting the open file.
        // Opening reparse points themselves prevents crossing into redirected data.
        var pinned = new List<SafeFileHandle>(ancestors.Count);
        try
        {
            foreach (string ancestor in ancestors)
            {
                var handle = Open(ancestor, ReadAttributes, FileShare.Read, BackupSemantics);
                if (handle == null) return FileResult.Missing;
                pinned.Add(handle);
                if ((Attributes(handle).Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return FileResult.Retained;
            }

            return action();
        }
        finally { foreach (var handle in pinned) handle.Dispose(); }
    }

    private static SafeFileHandle Open(string path, uint access, FileShare sharing, uint flags)
    {
        var handle = CreateFile(path, access, sharing, IntPtr.Zero, 3, flags | OpenReparsePoint, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (error == 2 || error == 3) return null;
        throw new Win32Exception(error);
    }

    private static FileInfoByHandle Attributes(SafeFileHandle file)
    {
        FileInfoByHandle info;
        if (!GetFileInformationByHandle(file, out info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoByHandle
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare sharing, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoByHandle info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte info, uint size);
}
