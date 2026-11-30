using System.Runtime.InteropServices;
using System.ComponentModel;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.FileSystem;

internal static partial class SpaceFileMetadata
{
    private static bool relativeStatAvailable = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100);

    internal static unsafe SpaceStamp ReadDirectoryStamp(SafeFileHandle directory)
    {
        if (relativeStatAvailable && NtQueryInformationFile(directory, out _, out var stat, (uint)sizeof(StatBasic),
            FileStatBasicInformation) == 0 && TryMetadata(stat, out var result)) return result.Stamp;
        return Read(directory).Stamp;
    }

    private const int FileStatBasicInformation = 77;

    // A local DOS path can be opened in a single kernel name lookup. Reject reparse
    // traversal during that lookup, including ancestor junctions inserted during a scan.
    internal static unsafe SafeFileHandle OpenLocalDuplicate(string fullPath, bool sequential)
    {
        string path = @"\??\" + fullPath;
        if (path.Length > ushort.MaxValue / sizeof(char)) throw new PathTooLongException();
        fixed (char* buffer = path)
        {
            var name = new UnicodeName { Length = (ushort)(path.Length * sizeof(char)), Buffer = buffer };
            name.MaximumLength = name.Length;
            const uint caseInsensitive = 0x40, dontReparse = 0x1000;
            var attributes = new ObjectAttributes
            {
                Length = (uint)sizeof(ObjectAttributes), Name = &name, Attributes = caseInsensitive | dontReparse
            };
            const uint read = 0x00100081; // SYNCHRONIZE | FILE_READ_ATTRIBUTES | FILE_READ_DATA
            const uint shareRead = 1, synchronousFile = 0x60, openNoRecall = 0x00400000;
            const uint sequentialAccess = 4;
            int status = NtOpenFile(out var handle, read, &attributes, out _, shareRead,
                synchronousFile | openNoRecall | (sequential ? sequentialAccess : 0));
            if (status >= 0 && !handle.IsInvalid) return handle;
            handle.Dispose();
            throw new Win32Exception((int)RtlNtStatusToDosError(status));
        }
    }

    internal static unsafe Metadata ReadDuplicateFile(SafeFileHandle handle, out DateTime created)
    {
        if (relativeStatAvailable && NtQueryInformationFile(handle, out _, out var stat, (uint)sizeof(StatBasic),
            FileStatBasicInformation) == 0 && TryMetadata(stat, out var result))
        {
            created = DateTime.FromFileTimeUtc(stat.Created);
            return result;
        }
        var metadata = Read(handle);
        created = File.GetCreationTimeUtc(handle);
        return metadata;
    }

    // The caller holds the enumerated directory open until all of its children have been checked.
    // A counted, relative name lets NTFS look up the child without resolving every ancestor again.
    internal static unsafe bool TryReadRelative(nint directory, string name, FileAttributes listed, out Metadata result)
    {
        result = default;
        if (!relativeStatAvailable || (listed & SpecialAttributes) != 0 || name.Length > ushort.MaxValue / 2) return false;
        fixed (char* buffer = name)
        {
            var text = new UnicodeName { Length = (ushort)(name.Length * sizeof(char)), Buffer = buffer };
            text.MaximumLength = text.Length;
            var attributes = new ObjectAttributes { Length = (uint)sizeof(ObjectAttributes), Root = directory, Name = &text };
            try
            {
                var status = NtQueryInformationByName(&attributes, out _, out var stat, (uint)sizeof(StatBasic), FileStatBasicInformation);
                return status == 0 && TryMetadata(stat, out result);
            }
            catch (EntryPointNotFoundException) { relativeStatAvailable = false; return false; }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UnicodeName { public ushort Length, MaximumLength; public char* Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ObjectAttributes
    {
        public uint Length;
        public nint Root;
        public UnicodeName* Name;
        public uint Attributes;
        public nint SecurityDescriptor, SecurityQualityOfService;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public nint Status; public nuint Information; }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern unsafe int NtQueryInformationByName(ObjectAttributes* name, out IoStatus status, out StatBasic info, uint length, int kind);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryInformationFile(SafeFileHandle file, out IoStatus status, out StatBasic info, uint length, int kind);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern unsafe int NtOpenFile(out SafeFileHandle handle, uint access, ObjectAttributes* name,
        out IoStatus status, uint share, uint options);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);
}
