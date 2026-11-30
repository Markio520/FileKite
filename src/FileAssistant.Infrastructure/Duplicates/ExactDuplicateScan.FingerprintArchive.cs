using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.Duplicates;

internal sealed partial class ExactDuplicateScan
{
    // Only complete confirmations are persisted. The archive has no names or paths.
    private sealed class FingerprintArchive(string path, string root, ulong journal, Dictionary<Revision, Fingerprints> previous, bool legacy)
    {
        private const uint LegacyFormat = 0x31484644, Format = 0x32484644; // DFH1, DFH2
        private const int HashLength = 32, MaximumBytes = 4 * 1024 * 1024;
        private readonly Dictionary<Revision, Fingerprints> confirmed = new(previous.Count);
        private PriorityQueue<Revision, long>? smallest;

        public static FingerprintArchive? Open(string basePath, string root, CancellationToken token)
        {
            ulong journal = Journal(root);
            if (journal == 0) return null;
            string path = Path.Combine(Path.GetDirectoryName(basePath)!,
                Path.GetFileNameWithoutExtension(basePath) + "-" + char.ToUpperInvariant(root[0]) + Path.GetExtension(basePath));
            var previous = Load(path, journal, token, out bool legacy);
            return new(path, root, journal, previous, legacy);
        }

        public Fingerprints? Find(Revision revision) => previous.GetValueOrDefault(revision);
        public int LoadedCount => previous.Count;
        public int RetainedCount => confirmed.Count;

        public Revision ReadRevision(DuplicateFile file, SafeFileHandle handle, out bool supported)
        {
            long usn = ReadUsn(handle);
            supported = usn >= 0;
            // NTFS can return a valid zero for a file with no changes in this journal generation.
            // A failed query has no such guarantee and must not use a persisted fingerprint.
            return new(file.Stamp, file.Size, file.CreatedUtc.Ticks, Math.Max(0, usn), supported ? journal : 0);
        }

        public void Remember(Revision revision, Fingerprints value)
        {
            if (revision.Journal != journal || value.Full is null ||
                (revision.Size > 2 * Probe && value.Quick is null) ||
                (revision.Size > 2 * Block && value.Ends is null)) return;
            lock (confirmed)
            {
                if (confirmed.ContainsKey(revision)) return;
                if (confirmed.Count == DiskCacheCapacity)
                {
                    smallest ??= new(confirmed.Keys.Select(key => (key, key.Size)));
                    if (smallest.TryPeek(out _, out var size) && revision.Size <= size) return;
                    confirmed.Remove(smallest.Dequeue());
                }
                smallest?.Enqueue(revision, revision.Size);
                confirmed.Add(revision, value);
            }
        }

        public bool Commit(CancellationToken token)
        {
            // A reset during the scan invalidates any reused archive entries. Recheck
            // without the archive in that rare case. The journal identity is also part
            // of the in-memory revision key.
            if (Journal(root) != journal) return false;
            if (confirmed.Count == 0 || (!legacy && confirmed.Count == previous.Count && confirmed.Keys.All(previous.ContainsKey)))
                return true;
            string? temporary = null;
            try
            {
                int length = 16;
                foreach (var value in confirmed.Values)
                    length += 73 + HashLength * (1 + (value.Quick.HasValue ? 1 : 0) + (value.Ends.HasValue ? 1 : 0));
                using var payload = new MemoryStream(length);
                using var writer = new BinaryWriter(payload);
                writer.Write(Format);
                writer.Write(journal);
                writer.Write(confirmed.Count);
                foreach (var (key, value) in confirmed)
                {
                    token.ThrowIfCancellationRequested();
                    WriteKey(writer, key);
                    byte mask = (byte)((value.Quick.HasValue ? 1 : 0) | (value.Ends.HasValue ? 2 : 0));
                    writer.Write(mask);
                    if (value.Quick is { } quick) WriteDigest(writer, quick);
                    if (value.Ends is { } ends) WriteDigest(writer, ends);
                    WriteDigest(writer, value.Full!.Value);
                }
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var data = payload.GetBuffer().AsSpan(0, checked((int)payload.Length));
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(data);
                    output.Write(SHA256.HashData(data));
                }
                token.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            finally
            {
                if (temporary is not null)
                    try { File.Delete(temporary); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return true;
        }

        private static Dictionary<Revision, Fingerprints> Load(string path, ulong journal, CancellationToken token, out bool legacy)
        {
            legacy = false;
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (file.Length is < 48 or > MaximumBytes) return [];
                var bytes = new byte[(int)file.Length];
                file.ReadExactly(bytes);
                int payloadLength = bytes.Length - HashLength;
                if (!SHA256.HashData(bytes.AsSpan(0, payloadLength)).AsSpan().SequenceEqual(bytes.AsSpan(payloadLength)))
                    return [];
                using var payload = new MemoryStream(bytes, 0, payloadLength);
                using var reader = new BinaryReader(payload);
                uint format = reader.ReadUInt32();
                if ((format != Format && format != LegacyFormat) || reader.ReadUInt64() != journal) return [];
                legacy = format == LegacyFormat;
                int count = reader.ReadInt32();
                if (count is <= 0 or > DiskCacheCapacity) return [];
                var entries = new Dictionary<Revision, Fingerprints>(count);
                for (int i = 0; i < count; ++i)
                {
                    token.ThrowIfCancellationRequested();
                    var key = ReadKey(reader, journal);
                    byte mask = reader.ReadByte();
                    if (mask > 3 || key.Usn < 0 || key.Size < MinimumArchiveSize) return [];
                    entries[key] = new()
                    {
                        Quick = (mask & 1) != 0 ? ReadDigest(reader) : null,
                        Ends = (mask & 2) != 0 ? ReadDigest(reader) : null,
                        Full = ReadDigest(reader)
                    };
                    // The old tail sampling read different ranges. Keep only compatible hashes.
                    if (legacy) entries[key].Ends = null;
                }
                return payload.Position == payload.Length ? entries : [];
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
        }

        private static Revision ReadKey(BinaryReader reader, ulong journal) =>
            new(new(new(reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64()),
                reader.ReadInt64(), reader.ReadInt64(), (FileAttributes)reader.ReadInt32(), reader.ReadUInt32()),
                reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), journal);

        private static void WriteKey(BinaryWriter writer, Revision key)
        {
            writer.Write(key.Stamp.Identity.Volume);
            writer.Write(key.Stamp.Identity.Low);
            writer.Write(key.Stamp.Identity.High);
            writer.Write(key.Stamp.Modified);
            writer.Write(key.Stamp.Changed);
            writer.Write((int)key.Stamp.Attributes);
            writer.Write(key.Stamp.Links);
            writer.Write(key.Size);
            writer.Write(key.Created);
            writer.Write(key.Usn);
        }

        private static Digest ReadDigest(BinaryReader reader) =>
            new(reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64());

        private static void WriteDigest(BinaryWriter writer, Digest digest)
        {
            writer.Write(digest.A);
            writer.Write(digest.B);
            writer.Write(digest.C);
            writer.Write(digest.D);
        }

        private static unsafe ulong Journal(string root)
        {
            const uint queryJournal = 0x900f4;
            try
            {
                using var volume = SpaceFileMetadata.Open(root);
                Span<byte> buffer = stackalloc byte[128];
                fixed (byte* bytes = buffer)
                    return DeviceIoControl(volume, queryJournal, 0, 0, bytes, buffer.Length, out int length, 0) && length >= 56
                        ? BinaryPrimitives.ReadUInt64LittleEndian(buffer) : 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { return 0; }
        }

        private static unsafe long ReadUsn(SafeFileHandle handle)
        {
            const uint readFileUsn = 0x900eb;
            Span<byte> buffer = stackalloc byte[1024]; // USN_RECORD_V2 and at most one NTFS file name.
            fixed (byte* bytes = buffer)
            {
                if (!DeviceIoControl(handle, readFileUsn, 0, 0, bytes, buffer.Length, out int length, 0) || length < 60 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(buffer[4..]) != 2) return -1;
                return BinaryPrimitives.ReadInt64LittleEndian(buffer[24..]);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern unsafe bool DeviceIoControl(SafeFileHandle file, uint code, nint input, int inputSize,
            byte* output, int outputSize, out int used, nint overlapped);
    }
}
