using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Infrastructure.Duplicates;

internal sealed partial class ExactDuplicateScan(string? exactCachePath)
{
    private const int Block = 64 * 1024, Probe = 4096, EndProbe = 8192, MinimumArchiveSize = 2 * Probe;
    private const int CacheCapacity = 4096, DiskCacheCapacity = CacheCapacity * 4;
    private enum Pass { Quick, Ends, Full }
    private readonly record struct Digest(ulong A, ulong B, ulong C, ulong D)
    {
        public static Digest From(ReadOnlySpan<byte> hash) => new(BinaryPrimitives.ReadUInt64LittleEndian(hash),
            BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]), BinaryPrimitives.ReadUInt64LittleEndian(hash[16..]),
            BinaryPrimitives.ReadUInt64LittleEndian(hash[24..]));
    }
    private readonly record struct Revision(SpaceStamp Stamp, long Size, long Created, long Usn, ulong Journal = 0);
    private sealed class Fingerprints { public Digest? Quick, Ends, Full; }
    private readonly Dictionary<Revision,Fingerprints> cache = [];
    private readonly Queue<Revision> insertionOrder = new();
    // A sweep visits the small files first. Reserve up to a quarter of the existing cache for
    // expensive revisions so thousands of cheap probes cannot evict them on the next sweep.
    private readonly PriorityQueue<Revision,long> large = new();
    private readonly Dictionary<string,bool> localNtfs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,bool> seekPenaltyByRoot = new(StringComparer.OrdinalIgnoreCase);
    private int capacity = CacheCapacity;

    private bool HasSeekPenalty(string? root)
    {
        if (root is not { Length: 3 } || !char.IsAsciiLetter(root[0]) || root[1] != ':') return false;
        lock (cache)
        {
            if (seekPenaltyByRoot.TryGetValue(root, out var cached)) return cached;
            bool rotational = QueryVolumeSeekPenalty(root[..2]);
            seekPenaltyByRoot[root] = rotational;
            return rotational;
        }
    }

    private static bool QueryVolumeSeekPenalty(string driveDevice)
    {
        try
        {
            using var handle = CreateVolumeHandle(@"\\.\" + driveDevice, 0, FileShare.ReadWrite | FileShare.Delete, 0, 3, 0, 0);
            if (handle.IsInvalid) return false;
            Span<byte> query = stackalloc byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(query, 7); // StorageDeviceSeekPenaltyProperty
            Span<byte> descriptor = stackalloc byte[12];
            if (!QueryStorageProperty(handle, 0x002D1400, ref MemoryMarshal.GetReference(query), query.Length,
                ref MemoryMarshal.GetReference(descriptor), descriptor.Length, out int returned, 0) || returned < 9)
                return false;
            return descriptor[8] != 0;
        }
        catch { return false; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateVolumeHandle(
        string name, uint access, FileShare share, nint security, uint creation, uint flags, nint template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    private static extern bool QueryStorageProperty(
        Microsoft.Win32.SafeHandles.SafeFileHandle device, uint ioctl, ref byte inBuf, int inSize,
        ref byte outBuf, int outSize, out int returned, nint overlapped);

    internal void TrimDriveCache()
    {
        lock (cache)
        {
            if (capacity == CacheCapacity) return;
            capacity = CacheCapacity;
            // The volume archive restores confirmed hashes when the page is reopened.
            // Keep the larger in-memory working set only while that page is active.
            cache.Clear();
            cache.TrimExcess();
            insertionOrder.Clear();
            insertionOrder.TrimExcess();
            large.Clear();
            large.TrimExcess();
        }
    }

    private void SetCapacity(int limit)
    {
        lock (cache)
        {
            if (capacity == limit) return;
            capacity = limit;
            if (cache.Count <= limit) return;
            while (cache.Count > limit) cache.Remove(insertionOrder.Dequeue());
            cache.TrimExcess();
            insertionOrder.TrimExcess();
        }
    }

    private Fingerprints? Cached(DuplicateFile file, Revision revision, FingerprintArchive? archive)
    {
        if (file.Stamp.Changed <= 0 || file.CreatedUtc == default) return null;
        string? root = Path.GetPathRoot(file.Path);
        if (root is not { Length: 3 }) return null;
        lock (cache)
        {
            if (!localNtfs.TryGetValue(root,out bool supported))
            {
                try
                {
                    var drive = new DriveInfo(root);
                    supported = drive.DriveType == DriveType.Fixed && drive.DriveFormat == "NTFS";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { supported = false; }
                localNtfs[root] = supported;
            }
            if (!supported) return null;
            if (cache.TryGetValue(revision,out var existing)) return existing;
            bool protect = file.Size >= 4L * 1024 * 1024 &&
                (large.Count < CacheCapacity / 4 || large.TryPeek(out _, out var smallest) && file.Size > smallest);
            if (protect && large.Count == CacheCapacity / 4) cache.Remove(large.Dequeue());
            else if (cache.Count == capacity) cache.Remove(insertionOrder.Dequeue());
            if (protect) large.Enqueue(revision, file.Size); else insertionOrder.Enqueue(revision);
            return cache[revision] = archive?.Find(revision) ?? new();
        }
    }

    public DuplicateReport Scan(IReadOnlyList<DuplicateFile> input, string? reference,
        IProgress<DuplicateProgress>? progress, CancellationToken token, bool adaptiveReads) =>
        Scan(input, reference, progress, token, adaptiveReads, allowArchive: true);

    private DuplicateReport Scan(IReadOnlyList<DuplicateFile> input, string? reference,
        IProgress<DuplicateProgress>? progress, CancellationToken token, bool adaptiveReads, bool allowArchive)
    {
        var clock = Stopwatch.StartNew();
        SetCapacity(adaptiveReads ? Math.Clamp(input.Count, CacheCapacity, 4 * CacheCapacity) : CacheCapacity);
        string? root = adaptiveReads && input.Count != 0 ? DuplicateScanner.LocalNtfsRoot(input[0].Path) : null;
        var archiveStart = Stopwatch.GetTimestamp();
        var archive = allowArchive && root is not null && reference is null && exactCachePath is not null
            ? FingerprintArchive.Open(exactCachePath, root, token) : null;
        var loadArchive = Stopwatch.GetElapsedTime(archiveStart);
        var files = input.ToArray();
        Array.Sort(files, static (a,b) => a.Size == b.Size ? StringComparer.Ordinal.Compare(a.Path,b.Path) : a.Size.CompareTo(b.Size));
        int count=0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (count == 0 || files[count-1].Size != file.Size || files[count-1].Path != file.Path) files[count++] = file;
        }
        var matches = new List<DuplicateGroup>();
        var budget = new ExactReadBudget(token, adaptiveReads);
        int partial=0, full=0, skipped=0, hits=0, done=0;
        int opens = 0, journalReads = 0, zeroSequences = 0, unavailableSequences = 0;
        long metadataTicks = 0, journalTicks = 0, sampleTicks = 0, fullTicks = 0, fullBytes = 0;
        long lastReport = -200;
        bool rotational = HasSeekPenalty(root ?? (count > 0 ? Path.GetPathRoot(files[0].Path) : null));
        int probeDegree = rotational ? 1 : adaptiveReads ? Math.Clamp(Environment.ProcessorCount / 2, 2, 4) : 2;
        int fullDegree = rotational ? 1 : 2;
        var probeParallel = new ParallelOptions { MaxDegreeOfParallelism = probeDegree, CancellationToken = token };
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = fullDegree, CancellationToken = token };
        progress?.Report(new("精确查重",0,count));
        int largeFiles = root is not null
            ? Array.FindIndex(files, 0, count, item => item.Size >= 4L * 1024 * 1024) : 0;
        if (largeFiles < 0) largeFiles = count;
        if (largeFiles > 0)
        {
            if (rotational)
                foreach (var bucket in Buckets(0, largeFiles)) CheckBucket(bucket, parallelMembers: false);
            else
                Parallel.ForEach(Buckets(0, largeFiles), probeParallel, bucket => CheckBucket(bucket, parallelMembers: false));
        }
        foreach (var bucket in Buckets(largeFiles, count)) CheckBucket(bucket, parallelMembers: !rotational);
        token.ThrowIfCancellationRequested();
        archiveStart = Stopwatch.GetTimestamp();
        if (archive is not null && !archive.Commit(token))
            return Scan(input, reference, progress, token, adaptiveReads, allowArchive: false);
        progress?.Report(new("精确查重",count,count));
        return new(matches.OrderByDescending(g=>g.Reclaimable).ThenBy(g=>g.Files[0].Path,StringComparer.Ordinal).ToArray(),
            count,partial,full,skipped,clock.Elapsed)
        {
            ContentBytesRead = budget.Bytes, CacheHits = hits, ThrottledBytes = budget.ThrottledBytes,
            ExactMetrics = new(opens, Stopwatch.GetElapsedTime(0, metadataTicks), journalReads, zeroSequences, unavailableSequences,
                Stopwatch.GetElapsedTime(0, journalTicks), budget.Bytes - fullBytes, Stopwatch.GetElapsedTime(0, sampleTicks),
                fullBytes, Stopwatch.GetElapsedTime(0, fullTicks), budget.WaitTime, archive?.LoadedCount ?? 0,
                archive?.RetainedCount ?? 0, loadArchive, Stopwatch.GetElapsedTime(archiveStart))
        };

        IEnumerable<ArraySegment<DuplicateFile>> Buckets(int first, int limit)
        {
            while (first < limit)
            {
                token.ThrowIfCancellationRequested();
                int end = first + 1;
                while (end < limit && files[end].Size == files[first].Size) end++;
                yield return new ArraySegment<DuplicateFile>(files, first, end - first);
                first = end;
            }
        }

        void CheckBucket(ArraySegment<DuplicateFile> bucket, bool parallelMembers)
        {
            if (Eligible(bucket))
            {
                var pass = bucket[0].Size <= 2 * Probe ? Pass.Full : Pass.Quick;
                // Keep a small bucket's verified handles between passes. FileShare.Read freezes
                // their file revisions and avoids walking the same parent directories again.
                var handles = pass == Pass.Quick && bucket.Count <= 16
                    ? new ConcurrentDictionary<string, (FileStream Stream, DuplicateFile File, Revision Revision)>(fullDegree, bucket.Count, StringComparer.Ordinal)
                    : null;
                try { Verify(bucket, pass, handles, parallelMembers); }
                finally
                {
                    if (handles is not null)
                        foreach (var item in handles.Values) item.Stream.Dispose();
                }
            }
            Interlocked.Add(ref done, bucket.Count);
            Notify("精确查重");
        }

        bool Eligible(IReadOnlyList<DuplicateFile> members) => members.Count>1 &&
            (reference is null || members.Any(f=>f.Path.Equals(reference,StringComparison.Ordinal)));

        void Notify(string stage, long bytes = 0, long totalBytes = 0)
        {
            if (progress is null) return;
            var time=clock.ElapsedMilliseconds;
            var previous=Volatile.Read(ref lastReport);
            if (time-previous>=150 && Interlocked.CompareExchange(ref lastReport,time,previous)==previous)
                progress.Report(new(stage,Volatile.Read(ref done),count) { GroupBytesRead=bytes, GroupBytes=totalBytes });
        }

        void Verify(IReadOnlyList<DuplicateFile> members, Pass pass,
            ConcurrentDictionary<string, (FileStream Stream, DuplicateFile File, Revision Revision)>? handles, bool parallelMembers)
        {
            long bytesDone=0;
            long length=members[0].Size;
            long groupBytes=pass == Pass.Full && length >= 4L * 1024 * 1024 && length <= long.MaxValue / members.Count
                ? length * members.Count : 0;
            Action<long>? reportBytes=groupBytes != 0 && progress is not null
                ? n => Notify("SHA-256", Interlocked.Add(ref bytesDone,n),groupBytes) : null;
            var hashed = new (DuplicateFile File,Digest Key)[members.Count];
            if (members.Count < 8 || !parallelMembers)
                for (int i=0;i<members.Count;i++) Read(i);
            else Parallel.For(0,members.Count,parallel,Read);
            if (hashed.Length == 2)
            {
                var (first, firstKey) = hashed[0];
                var (second, secondKey) = hashed[1];
                if (first is not null && second is not null && firstKey == secondKey)
                    Confirm([first, second]);
                return;
            }
            foreach (var group in hashed.Where(x=>x.File is not null).GroupBy(x=>x.Key))
            {
                token.ThrowIfCancellationRequested();
                if (group.Count()<2) continue;
                Confirm(group.Select(x=>x.File).ToArray());
            }

            void Confirm(DuplicateFile[] same)
            {
                token.ThrowIfCancellationRequested();
                if (!Eligible(same)) return;
                if (pass==Pass.Full)
                {
                    // Overlapping scopes, or a reference with different casing, can name the same physical file.
                    if (same.Length==2 && same[0].Stamp.Identity==same[1].Stamp.Identity) return;
                    if (same.Length>2)
                        same=same.GroupBy(f=>f.Stamp.Identity).Select(g=>g.FirstOrDefault(f=>f.Path==reference) ?? g.First()).ToArray();
                    if (same.Length>1) lock (matches) matches.Add(new(same));
                }
                else Verify(same,pass==Pass.Quick && same[0].Size>2*Block ? Pass.Ends : Pass.Full, handles, parallelMembers);
            }

            void Read(int i)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    FileStream? release = null;
                    try
                    {
                        var member = members[i];
                        bool local = root is not null && member.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
                        var activeArchive = local && member.Size >= MinimumArchiveSize ? archive : null;
                        if (handles is null || !handles.TryGetValue(member.Path, out var opened))
                        {
                            var verifyStart = Stopwatch.GetTimestamp();
                            var handle = DuplicateScanner.OpenVerified(member,
                                pass == Pass.Full ? FileOptions.SequentialScan : FileOptions.None, out var verified, local);
                            Interlocked.Increment(ref opens);
                            Interlocked.Add(ref metadataTicks, Stopwatch.GetTimestamp() - verifyStart);
                            release = handle;
                            var revision = new Revision(verified.Stamp, verified.Size, verified.CreatedUtc.Ticks, 0);
                            if (activeArchive is not null)
                            {
                                verifyStart = Stopwatch.GetTimestamp();
                                revision = activeArchive.ReadRevision(verified, handle.SafeFileHandle, out var supported);
                                Interlocked.Add(ref journalTicks, Stopwatch.GetTimestamp() - verifyStart);
                                Interlocked.Increment(ref journalReads);
                                if (!supported) Interlocked.Increment(ref unavailableSequences);
                                else if (revision.Usn == 0) Interlocked.Increment(ref zeroSequences);
                            }
                            opened = (handle, verified, revision);
                            if (handles?.TryAdd(member.Path, opened) == true) release = null;
                        }
                        ReadVerified(opened.Stream, opened.File, opened.Revision, activeArchive, local);
                    }
                    finally { release?.Dispose(); }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
                { Interlocked.Increment(ref skipped); }
                finally { Notify(pass==Pass.Full ? "SHA-256" : "筛选同大小文件"); }

                void ReadVerified(FileStream stream, DuplicateFile file, Revision revision, FingerprintArchive? activeArchive, bool local)
                {
                    var entry=Cached(file,revision,activeArchive);
                    Digest? saved;
                    lock (cache) saved=pass switch { Pass.Quick=>entry?.Quick, Pass.Ends=>entry?.Ends, _=>entry?.Full };
                    if (saved is { } key)
                    {
                        hashed[i]=(file,key);
                        reportBytes?.Invoke(file.Size);
                        if(pass==Pass.Full) Interlocked.Increment(ref hits);
                        if(pass==Pass.Full && entry is not null) activeArchive?.Remember(revision, entry);
                        return;
                    }
                    if(pass==Pass.Full) Interlocked.Increment(ref full);
                    else if(pass==Pass.Quick) Interlocked.Increment(ref partial);
                    // A foreground fixed NTFS volume sweep is paced by the shared
                    // adaptive budget. Other scans also ask Windows to lower I/O priority.
                    if (!local) ExactReadBudget.SetLowPriority(stream.SafeFileHandle);
                    if (stream.Position != 0) stream.Position = 0;
                    var hashStart = Stopwatch.GetTimestamp();
                    var value=Hash(stream,file.Size,pass,budget,token,reportBytes,adaptiveReads);
                    long duration = Stopwatch.GetTimestamp() - hashStart;
                    if (pass == Pass.Full)
                    {
                        Interlocked.Add(ref fullTicks, duration);
                        Interlocked.Add(ref fullBytes, file.Size);
                    }
                    else Interlocked.Add(ref sampleTicks, duration);
                    hashed[i]=(file,value);
                    if(entry is not null) lock (cache)
                    {
                        if(pass==Pass.Full) entry.Full=value;
                        else if(pass==Pass.Quick) entry.Quick=value;
                        else entry.Ends=value;
                    }
                    if (pass == Pass.Full && entry is not null) activeArchive?.Remember(revision, entry);
                }
            }
        }
    }

    private static Digest Hash(FileStream stream, long size, Pass pass, ExactReadBudget budget, CancellationToken token,
        Action<long>? reportBytes, bool adaptiveReads)
    {
        int capacity = pass switch { Pass.Quick=>2*Probe, Pass.Ends=>2*EndProbe, _=>(int)Math.Clamp(size,1,adaptiveReads && size >= 4L*1024*1024 ? 8*Block : 2*Block) };
        if (pass == Pass.Full) budget.BeginFullRead(size);
        var buffer=ArrayPool<byte>.Shared.Rent(capacity);
        try
        {
            Span<byte> hash=stackalloc byte[32];
            if (pass!=Pass.Full)
            {
                int block=capacity/2;
                if (pass == Pass.Ends) stream.Position = Probe; // The quick pass already covered the header.
                budget.Read(stream,buffer.AsSpan(0,block));
                stream.Position=pass==Pass.Quick ? Math.Min(size-block,size/2) : size-block;
                budget.Read(stream,buffer.AsSpan(block,block));
                SHA256.HashData(buffer.AsSpan(0,capacity),hash);
                if (pass == Pass.Ends && size >= 4L * 1024 * 1024)
                {
                    // Large disk images and packaged files can share ends and a zero-filled middle.
                    // Reuse this buffer for two interior samples before committing to a full read.
                    hash.CopyTo(buffer);
                    stream.Position = size / 4;
                    budget.Read(stream, buffer.AsSpan(hash.Length, Probe));
                    stream.Position = size - size / 4;
                    budget.Read(stream, buffer.AsSpan(hash.Length + Probe, Probe));
                    SHA256.HashData(buffer.AsSpan(0, hash.Length + 2 * Probe), hash);
                }
            }
            else if (size<=capacity)
            {
                var bytes=buffer.AsSpan(0,(int)size);
                budget.Read(stream,bytes);
                SHA256.HashData(bytes,hash);
            }
            else
            {
                using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (long left=size;left>0;)
                {
                    token.ThrowIfCancellationRequested();
                    var bytes=buffer.AsSpan(0,(int)Math.Min(left,capacity));
                    budget.Read(stream,bytes);
                    digest.AppendData(bytes);
                    left-=bytes.Length;
                    reportBytes?.Invoke(bytes.Length);
                }
                digest.GetHashAndReset(hash);
            }
            return Digest.From(hash);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

}
