using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.FileSystem;

/// <summary>
/// Pure Win32 NTFS directory junction (IO_REPARSE_TAG_MOUNT_POINT) helper.
/// Creating a directory junction requires no administrator elevation on NTFS volumes.
/// </summary>
public static class NtfsJunction
{
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint FsctlGetReparsePoint = 0x000900A8;
    private const uint FsctlDeleteReparsePoint = 0x000900AC;

    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private const string NonInterpretedPrefix = @"\??\";

    public static void Create(string junctionPath, string targetPath)
    {
        var fullJunction = Normalize(junctionPath);
        var fullTarget = Normalize(targetPath);

        if (File.Exists(fullJunction))
            throw new IOException($"原路径存在同名文件，无法创建联接：{fullJunction}");

        bool createdDir = false;
        if (!Directory.Exists(fullJunction))
        {
            Directory.CreateDirectory(fullJunction);
            createdDir = true;
        }
        else if (Directory.EnumerateFileSystemEntries(fullJunction).Any())
        {
            throw new IOException($"创建联接前目录必须为空：{fullJunction}");
        }

        try
        {
            using var handle = OpenReparsePoint(fullJunction, GenericWrite);
            var substitute = NonInterpretedPrefix + fullTarget;
            var print = fullTarget;

            var substituteBytes = Encoding.Unicode.GetBytes(substitute);
            var printBytes = Encoding.Unicode.GetBytes(print);

            // REPARSE_DATA_BUFFER for MountPoint:
            // [0..3]   ReparseTag (4)
            // [4..5]   ReparseDataLength (2)
            // [6..7]   Reserved (2)
            // [8..9]   SubstituteNameOffset (2)
            // [10..11] SubstituteNameLength (2)
            // [12..13] PrintNameOffset (2)
            // [14..15] PrintNameLength (2)
            // [16..]   PathBuffer: substitute + NUL + print + NUL
            int pathBufferLength = substituteBytes.Length + 2 + printBytes.Length + 2;
            int reparseDataLength = 8 + pathBufferLength;
            var buffer = new byte[8 + reparseDataLength];

            BitConverter.TryWriteBytes(buffer.AsSpan(0, 4), IoReparseTagMountPoint);
            BitConverter.TryWriteBytes(buffer.AsSpan(4, 2), (ushort)reparseDataLength);
            BitConverter.TryWriteBytes(buffer.AsSpan(6, 2), (ushort)0);
            BitConverter.TryWriteBytes(buffer.AsSpan(8, 2), (ushort)0);
            BitConverter.TryWriteBytes(buffer.AsSpan(10, 2), (ushort)substituteBytes.Length);
            BitConverter.TryWriteBytes(buffer.AsSpan(12, 2), (ushort)(substituteBytes.Length + 2));
            BitConverter.TryWriteBytes(buffer.AsSpan(14, 2), (ushort)printBytes.Length);

            Buffer.BlockCopy(substituteBytes, 0, buffer, 16, substituteBytes.Length);
            Buffer.BlockCopy(printBytes, 0, buffer, 16 + substituteBytes.Length + 2, printBytes.Length);

            if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, (uint)buffer.Length, null, 0, out _, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法创建 NTFS 目录联接：{fullJunction}");
        }
        catch
        {
            if (createdDir)
            {
                try { RemoveDirectoryW(fullJunction); } catch { }
            }
            throw;
        }
    }

    public static bool IsJunction(string path) => TryReadTarget(path, out _);

    public static bool TryReadTarget(string path, out string? targetPath)
    {
        targetPath = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            var full = Normalize(path);
            var attrs = File.GetAttributes(full);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != (FileAttributes.Directory | FileAttributes.ReparsePoint)) return false;

            using var handle = OpenReparsePoint(full, GenericRead);
            var buffer = new byte[16 * 1024];
            if (!DeviceIoControl(handle, FsctlGetReparsePoint, null, 0, buffer, (uint)buffer.Length, out var returned, 0)
                || returned < 16)
            {
                return false;
            }

            uint tag = BitConverter.ToUInt32(buffer, 0);
            if (tag != IoReparseTagMountPoint) return false;

            ushort subOffset = BitConverter.ToUInt16(buffer, 8);
            ushort subLength = BitConverter.ToUInt16(buffer, 10);
            ushort printOffset = BitConverter.ToUInt16(buffer, 12);
            ushort printLength = BitConverter.ToUInt16(buffer, 14);

            string? raw = null;
            if (printLength > 0 && 16 + printOffset + printLength <= returned)
                raw = Encoding.Unicode.GetString(buffer, 16 + printOffset, printLength);
            else if (subLength > 0 && 16 + subOffset + subLength <= returned)
                raw = Encoding.Unicode.GetString(buffer, 16 + subOffset, subLength);

            if (string.IsNullOrWhiteSpace(raw)) return false;
            if (raw.StartsWith(NonInterpretedPrefix, StringComparison.Ordinal))
                raw = raw[NonInterpretedPrefix.Length..];

            targetPath = Normalize(raw);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Removes ONLY the NTFS junction reparse point and its empty directory shell.
    /// Never enumerates or deletes contents in the target directory.
    /// </summary>
    public static void DeleteJunction(string junctionPath)
    {
        var full = Normalize(junctionPath);
        if (!IsJunction(full))
            throw new IOException($"目标不是有效的 NTFS 目录联接，拒绝移除：{full}");

        using (var handle = OpenReparsePoint(full, GenericWrite))
        {
            var header = new byte[8];
            BitConverter.TryWriteBytes(header.AsSpan(0, 4), IoReparseTagMountPoint);
            if (!DeviceIoControl(handle, FsctlDeleteReparsePoint, header, (uint)header.Length, null, 0, out _, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法清除 NTFS 目录联接标记：{full}");
        }

        if (!RemoveDirectoryW(full))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法移除空联接目录壳：{full}");
    }

    private static SafeFileHandle OpenReparsePoint(string path, uint access)
    {
        var handle = CreateFileW(path, access, FileShareAll, 0, OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint, 0);
        if (handle.IsInvalid)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"无法打开目录联接句柄：{path}");
        return handle;
    }

    private static string Normalize(string path)
    {
        var full = Path.GetFullPath(path.Trim());
        var root = Path.GetPathRoot(full) ?? "";
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            ? full
            : Path.TrimEndingDirectorySeparator(full);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, nint lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode,
        byte[]? lpInBuffer, uint nInBufferSize,
        byte[]? lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, nint lpOverlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string lpPathName);
}
