using System.Runtime;
using System.Runtime.InteropServices;

namespace FileAssistant.App.Bootstrap;

/// <summary>
/// Releases idle managed and native memory (SQLite lookaside/page caches, LOH segments,
/// COM/WinUI bitmap finalizers, and resident OS working-set pages) so steady-state memory stays low.
/// </summary>
internal static class MemoryReclaimer
{
    private static readonly SemaphoreSlim trimGate = new(1, 1);

    private static readonly IdleMemoryPolicy idlePolicy = new();
    private static bool firstIdle = true;

    public static bool ShouldReclaimAfterSync() =>
        idlePolicy.ShouldReclaimAfterSync(Environment.TickCount64, GetWorkingSetMb());

    public static long? GetPrivateWorkingSetBytes()
    {
        try
        {
            var counters = new ProcessMemoryCountersEx2 { Size = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>() };
            if (GetProcessMemoryInfo(GetCurrentProcess(), out counters, counters.Size) && counters.PrivateWorkingSetSize > 0)
                return (long)counters.PrivateWorkingSetSize;
        }
        catch { }

        return null;
    }

    private static double GetWorkingSetMb() => (GetPrivateWorkingSetBytes() ?? 0) / (1024d * 1024d);

    public static async Task TrimAsync(bool compactLoh = true, bool trimWorkingSet = true, CancellationToken token = default)
    {
        if (compactLoh) await trimGate.WaitAsync(token).ConfigureAwait(false);
        else if (!await trimGate.WaitAsync(0, token).ConfigureAwait(false)) return;
        try
        {
            await Task.Run(() => TrimCore(compactLoh, trimWorkingSet, token), token).ConfigureAwait(false);
        }
        finally
        {
            trimGate.Release();
        }
    }

    /// <summary>
    /// Waits for WinUI/DWM window hide or close teardown to settle before trimming working set,
    /// avoiding immediate soft-faults that pull pages right back into RAM.
    /// </summary>
    public static async Task TrimSettledAsync(
        Func<bool> shouldStillTrim,
        Action releaseResources,
        CancellationToken cancellationToken,
        int delayMs)
    {
        try
        {
            // The caller's visibility check can read dispatcher-affine windows.
            await Task.Delay(delayMs, cancellationToken);
            if (!await WaitForIdleAsync()) return;
            releaseResources();
            // A flurry of close/reopen events should not repeatedly compact the managed heap.
            await TrimAsync(compactLoh: false, trimWorkingSet: false, token: cancellationToken);
            // Finalized WinUI objects post cleanup back to the dispatcher. Let it
            // finish before returning resident pages, so cleanup doesn't fault them back in.
            await Task.Delay(idlePolicy.SettleDelay(Environment.TickCount64), cancellationToken);
            if (await WaitForIdleAsync() && GetWorkingSetMb() >= 10)
            {
                await Task.Run(ReleaseWorkingSet, cancellationToken);
                idlePolicy.RecordRelease(Environment.TickCount64);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }

        // A short journal commit can coincide with the idle check. Retry briefly
        // without starting a permanent timer or interrupting foreground work.
        async Task<bool> WaitForIdleAsync()
        {
            for (int retry = 0; retry < 4; retry++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (shouldStillTrim()) return true;
                if (retry < 3) await Task.Delay(400, cancellationToken);
            }
            return false;
        }
    }

    private static void TrimCore(bool compactLoh, bool trimWorkingSet, CancellationToken token)
    {
        try { App.Index?.ReleaseIdleMemory(); }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.Index", error); }

        try { FileAssistant.Indexing.LocalSearchFiles.ClearDocumentTextCache(); }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.DocCache", error); }

        try { FileAssistant.Core.Features.Search.SearchPinyin.ClearCache(); }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.PinyinCache", error); }

        if (token.IsCancellationRequested) return;
        try
        {
            if (!compactLoh)
            {
                if (!idlePolicy.TryCollect(Environment.TickCount64)) return;
                // Only the first idle pass may need to return a large warm-up heap.
                // Keep subsequent automatic collections non-blocking.
                var releaseStartupHeap = firstIdle && GC.GetGCMemoryInfo().TotalCommittedBytes >= 16 * 1024 * 1024;
                firstIdle = false;
                if (!releaseStartupHeap)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);
                    return;
                }
            }
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.GC", error); }

        if (token.IsCancellationRequested) return;

        try { _ = HeapCompact(GetProcessHeap(), 0); }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.Heap", error); }
        if (trimWorkingSet && !token.IsCancellationRequested) ReleaseWorkingSet();
    }

    private static void ReleaseWorkingSet()
    {
        try { _ = SetProcessWorkingSetSizeEx(GetCurrentProcess(), (nint)(-1), (nint)(-1), 0); }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.WorkingSet", error); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern nint GetProcessHeap();

    [DllImport("kernel32.dll")]
    private static extern nuint HeapCompact(nint heap, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(nint process, nint minWorkingSetSize, nint maxWorkingSetSize, uint flags);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(nint process, out ProcessMemoryCountersEx2 counters, uint size);
}
