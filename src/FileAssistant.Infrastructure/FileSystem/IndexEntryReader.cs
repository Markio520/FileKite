using System.ComponentModel;
using System.Buffers;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Infrastructure.FileSystem;

/// <summary>Reads names and metadata without following reparse points or opening file contents.</summary>
public static class IndexEntryReader
{
    public static void CheckAncestors(string directory) => SpaceScanner.CheckAncestors(directory);
    public static SpaceEntry? Read(string path)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { } parent) SpaceScanner.CheckAncestors(parent);
            return SpaceScanner.MakeEntry(Path.GetFileName(path), -1, SpaceFileMetadata.ReadForScan(path, 0));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or Win32Exception { NativeErrorCode: 2 or 3 })
        { return null; }
    }

    public static SpaceEntry? ReadTrustedParentChild(string path)
    {
        try
        {
            return SpaceScanner.MakeEntry(Path.GetFileName(path), -1, SpaceFileMetadata.ReadForScan(path, 0));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or Win32Exception { NativeErrorCode: 2 or 3 })
        { return null; }
    }

    public static IEnumerable<ListedSpaceFile> Names(string directory) => Names(directory, null);

    public static IEnumerable<ListedSpaceFile> Names(string directory, Func<ReadOnlySpan<char>, ulong, ulong, bool>? include)
    {
        SpaceScanner.CheckAncestors(directory);
        using var handle = SpaceFileMetadata.Open(directory, listDirectory: true);
        var stamp = SpaceFileMetadata.ReadDirectoryStamp(handle);
        if (!stamp.IsDirectory || stamp.IsReparsePoint || SpaceFileMetadata.IsOffline(stamp.Attributes)) yield break;
        // Each active enumerator owns one buffer, even during nested lookups.
        var scratch = ArrayPool<byte>.Shared.Rent(SpaceDirectoryReader.BufferSize);
        try
        {
            foreach (var child in new SpaceDirectoryReader(scratch).Read(handle, directory, include))
                yield return new(child.Name, child.IdLow, child.IdHigh, child.Attributes, child.Length, child.Modified, child.Allocation, child.Changed, stamp.Identity.Volume);
        }
        finally { ArrayPool<byte>.Shared.Return(scratch); }
    }
}
