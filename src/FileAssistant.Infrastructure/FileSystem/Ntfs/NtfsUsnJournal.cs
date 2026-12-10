using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.FileSystem.Ntfs;

/// <summary>
/// Shared Win32 <c>FSCTL_QUERY_USN_JOURNAL</c> helper used by both MFT fast-scan and live USN journal tracking.
/// </summary>
public static class NtfsUsnJournal
{
    public const uint FsctlQueryUsnJournal = 0x000900f4;
    public const uint FsctlReadUnprivilegedUsnJournal = 0x000903ab;

    public readonly record struct UsnJournalSummary(ulong JournalId, long EffectiveFirstUsn, long NextUsn);

    public static SafeFileHandle OpenVolumeRoot(string root) =>
        CreateFileW(Path.GetPathRoot(root)!, 0, 7, 0, 3, 0x02000000, 0);

    public static UsnJournalSummary? TryQuery(SafeFileHandle handle)
    {
        if (handle.IsInvalid) return null;
        Span<byte> data = stackalloc byte[80];
        if (!DeviceIoControl(handle, FsctlQueryUsnJournal, 0, 0, ref MemoryMarshal.GetReference(data), data.Length, out int size, 0) || size < 56)
            return null;

        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(data);
        long firstUsn = BinaryPrimitives.ReadInt64LittleEndian(data[8..]);
        long nextUsn = BinaryPrimitives.ReadInt64LittleEndian(data[16..]);
        long lowestValidUsn = BinaryPrimitives.ReadInt64LittleEndian(data[24..]);
        return new(id, Math.Max(firstUsn, lowestValidUsn), nextUsn);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        nint lpInBuffer,
        int nInBufferSize,
        ref byte lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        nint lpOverlapped);
}
