using System.Diagnostics;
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

    public static long GetWorkingSetBytes()
    {
        try
        {
            var counters = new ProcessMemoryCountersEx2 { Size = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>() };
            if (GetProcessMemoryInfo(GetCurrentProcess(), out counters, counters.Size) && counters.PrivateWorkingSetSize > 0)
                return (long)counters.PrivateWorkingSetSize;
        }
        catch { }

        try
        {
            using var proc = Process.GetCurrentProcess();
            return proc.WorkingSet64;
        }
        catch { return 0; }
    }

    public static double GetWorkingSetMb() => GetWorkingSetBytes() / (1024d * 1024d);

    public static async Task TrimAsync(bool compactLoh = true)
    {
        if (!await trimGate.WaitAsync(0).ConfigureAwait(false)) return;
        try
        {
            await Task.Run(() => TrimCore(compactLoh)).ConfigureAwait(false);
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
        CancellationToken cancellationToken,
        bool compactLoh = true,
        params int[] delaysMs)
    {
        try
        {
            foreach (var delay in delaysMs)
            {
                if (delay > 0)
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested || !shouldStillTrim())
                    return;
                await TrimAsync(compactLoh).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public static void TrimCore(bool compactLoh = true)
    {
        try { App.Index?.ReleaseIdleMemory(); }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.Index", error); }

        try
        {
            if (compactLoh)
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            if (compactLoh)
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch (Exception error) { App.LogWarning("MemoryReclaimer.GC", error); }

        try
        {
            _ = SetProcessWorkingSetSizeEx(GetCurrentProcess(), (nint)(-1), (nint)(-1), 0);
        }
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

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(nint process, nint minWorkingSetSize, nint maxWorkingSetSize, uint flags);

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(nint process, out ProcessMemoryCountersEx2 counters, uint size);
}
