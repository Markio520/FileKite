using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FileAssistant.Infrastructure.Duplicates;

// Keep short, cache-resident jobs responsive. A slow read, sustained I/O time or a long stream
// switches both workers to a single cancellable bandwidth budget for the rest of this scan.
internal sealed class ExactReadBudget(CancellationToken token, bool adaptive)
{
    private const long QuietRate = 64L * 1024 * 1024;
    private const long MaxRate = 768L * 1024 * 1024;
    private long rate = QuietRate, sampleBytes, sampleTicks, holdUntil;
    private long due, bytes, readTicks, throttled, waitTicks;
    private volatile bool limiting;
    public long Bytes => Interlocked.Read(ref bytes);
    public long ThrottledBytes => Interlocked.Read(ref throttled);
    public TimeSpan WaitTime => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref waitTicks));
    internal long RateBytesPerSecond => Interlocked.Read(ref rate);

    internal static void SetLowPriority(SafeFileHandle file)
    {
        const int fileIoPriorityHintInfo = 12;
        // Use an eight-byte-aligned buffer for the native four-byte priority enum.
        long alignedLowPriority = 1;
        _ = SetFileInformationByHandle(file, fileIoPriorityHintInfo, ref alignedLowPriority, sizeof(int));
    }

    public void BeginFullRead(long length)
    {
        // One file needs at least a full second of budget. Pace it from the first block.
        if (length >= QuietRate) limiting = true;
    }

    public void Read(FileStream stream, Span<byte> target)
    {
        if (target.IsEmpty) return;
        token.ThrowIfCancellationRequested();
        if (limiting)
        {
            long now = Stopwatch.GetTimestamp(), deadline;
            int creditDivisor = adaptive ? 32 : 128;
            int minDelayMs = adaptive ? 16 : 4;
            lock (this)
            {
                due = Math.Max(due, now - Stopwatch.Frequency / creditDivisor) + target.Length * Stopwatch.Frequency / rate;
                deadline = due;
            }
            int delay = (int)((deadline - now) * 1000 / Stopwatch.Frequency);
            if (delay >= minDelayMs)
            {
                bool stopped = token.WaitHandle.WaitOne(delay);
                Interlocked.Add(ref waitTicks, Stopwatch.GetTimestamp() - now);
                if (stopped) token.ThrowIfCancellationRequested();
            }
            Interlocked.Add(ref throttled,target.Length);
        }
        long start = Stopwatch.GetTimestamp();
        stream.ReadExactly(target);
        long elapsed = Stopwatch.GetTimestamp()-start;
        long consumed = Interlocked.Add(ref bytes,target.Length);
        if (!limiting && (elapsed >= Stopwatch.Frequency/200 ||
            Interlocked.Add(ref readTicks,elapsed) >= Stopwatch.Frequency/10 || consumed >= QuietRate))
            limiting = true;
        if (adaptive && limiting) Observe(target.Length, elapsed);
    }

    internal void Observe(int length, long elapsed)
    {
        lock (this)
        {
            long now = Stopwatch.GetTimestamp();
            if (elapsed >= Stopwatch.Frequency / 40)
            {
                rate = QuietRate;
                holdUntil = now + Stopwatch.Frequency;
                sampleBytes = sampleTicks = 0;
                return;
            }
            if (now < holdUntil) return;
            sampleBytes += length;
            sampleTicks += elapsed;
            if (sampleBytes < 8 * 1024 * 1024) return;
            // Measure time inside ReadExactly, excluding our own pacing and hashing.
            // Leave headroom for other users of the disk, then ramp up at most one step per sample.
            long available = (long)(sampleBytes * (double)Stopwatch.Frequency / Math.Max(1, sampleTicks) / 3);
            rate = Math.Clamp(available, QuietRate, Math.Min(MaxRate, rate * 2));
            sampleBytes = sampleTicks = 0;
        }
    }

    [DllImport("kernel32.dll", SetLastError = false)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref long value,uint size);
}
