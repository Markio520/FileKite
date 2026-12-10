using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.FileSystem;

/// <summary>
/// Shared handle-verified Win32 file operations (extended path formatting, final path resolution,
/// non-overwriting handle rename, and handle disposition deletion).
/// </summary>
internal static class Win32FileOperations
{
    public static string ExtendedPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path[2..]
                : @"\\?\" + path;

    public static string? ResolveLocalPath(SafeFileHandle file)
    {
        Span<char> resolved = stackalloc char[512];
        var length = GetFinalPathNameByHandleW(file, ref MemoryMarshal.GetReference(resolved), (uint)resolved.Length, 0);
        char[]? rented = null;
        try
        {
            if (length >= resolved.Length)
            {
                rented = ArrayPool<char>.Shared.Rent(checked((int)length + 1));
                resolved = rented.AsSpan(0, checked((int)length + 1));
                length = GetFinalPathNameByHandleW(file, ref MemoryMarshal.GetReference(resolved), (uint)resolved.Length, 0);
            }
            return length >= 7 && length < resolved.Length && resolved[..4].SequenceEqual(@"\\?\") &&
                char.IsAsciiLetter(resolved[4]) && resolved[5] == ':' && resolved[6] == Path.DirectorySeparatorChar
                ? resolved[4..(int)length].ToString()
                : null;
        }
        finally
        {
            if (rented is not null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    public static void RenameByHandle(SafeFileHandle handle, string targetPath, bool replaceIfExists = false)
    {
        var extended = ExtendedPath(targetPath);
        int nameByteCount = Encoding.Unicode.GetByteCount(extended);
        int headerOffset = IntPtr.Size == 8 ? 20 : 12;
        int totalSize = headerOffset + nameByteCount + sizeof(char);

        byte[]? rented = null;
        Span<byte> buffer = totalSize <= 1088
            ? stackalloc byte[totalSize]
            : (rented = ArrayPool<byte>.Shared.Rent(totalSize)).AsSpan(0, totalSize);
        try
        {
            buffer[..headerOffset].Clear();
            if (replaceIfExists) buffer[0] = 1;
            MemoryMarshal.Write(buffer.Slice(headerOffset - 4, 4), in nameByteCount);
            Encoding.Unicode.GetBytes(extended.AsSpan(), buffer.Slice(headerOffset, nameByteCount));
            buffer.Slice(headerOffset + nameByteCount, 2).Clear();

            if (!SetFileInformationByHandle(handle, 3, ref MemoryMarshal.GetReference(buffer), (uint)totalSize))
            {
                var code = Marshal.GetLastWin32Error();
                throw new IOException(new Win32Exception(code).Message, unchecked((int)(0x80070000u | (uint)code)));
            }
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static void DeleteByHandle(SafeFileHandle handle, bool ignoreReadOnly = false)
    {
        if (ignoreReadOnly)
        {
            Span<byte> ex = stackalloc byte[sizeof(uint)];
            uint flags = 0x00000001u | 0x00000010u; // FILE_DISPOSITION_DELETE | FILE_DISPOSITION_IGNORE_READONLY_ATTRIBUTE
            MemoryMarshal.Write(ex, in flags);
            if (SetFileInformationByHandle(handle, 21, ref MemoryMarshal.GetReference(ex), sizeof(uint)))
                return;
        }
        byte dispose = 1;
        if (!SetFileInformationByHandle(handle, 4, ref dispose, 1))
        {
            var code = Marshal.GetLastWin32Error();
            throw new IOException(new Win32Exception(code).Message, unchecked((int)(0x80070000u | (uint)code)));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, ref char path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass, ref byte information, uint size);
}
