using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using FileAssistant.App.Features.Duplicates;

using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Indexing.Windows;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private const int SmallGroups = 1536;
    private static string SeedDuplicateWorkload(string root)
    {
        Directory.CreateDirectory(root);
        var random = new Random(261126);
        for (int i = 0; i < SmallGroups; i++)
        {
            var data = new byte[1000 + i % 17];
            random.NextBytes(data);
            File.WriteAllBytes(Path.Join(root,$"pair-{i:D4}-a.bin"), data);
            File.WriteAllBytes(Path.Join(root,$"pair-{i:D4}-b.bin"), data);
        }
        for (int i = 0; i < 200; i++) File.WriteAllBytes(Path.Join(root,$"copies-{i:D3}.bin"),[1,2,3,4]);
        var decoy = new byte[640 * 1024];
        for (int i = 0; i < 256; i++)
        {
            BitConverter.TryWriteBytes(decoy.AsSpan(decoy.Length / 2), i);
            File.WriteAllBytes(Path.Join(root,$"same-ends-{i:D3}.bin"), decoy);
        }
        var big = new byte[24 * 1024 * 1024];
        random.NextBytes(big);
        File.WriteAllBytes(Path.Join(root,"big-a.bin"),big);
        File.WriteAllBytes(Path.Join(root,"big-b.bin"),big);
        return root;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounts { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32.dll")] private static extern bool GetProcessIoCounters(nint process, out IoCounts counts);

    private async Task MeasureDuplicateWorkload(SharedIndexEngine index, WorkspacePage workspace, string root)
    {
        using var process = Process.GetCurrentProcess();
        long Working()
        {
            var info = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
            Require(GetProcessMemoryInfo(process.Handle,ref info,info.Size),"Missing private working set.");
            return (long)info.PrivateWorking;
        }
        ulong ReadBytes() { Require(GetProcessIoCounters(process.Handle,out var result),"Missing I/O counters."); return result.ReadBytes; }
        await index.SynchronizeAsync();
        var candidates = await index.FindDuplicateCandidatesAsync(root, DuplicateMode.Exact, null, default);
        var scanner = new DuplicateScanner();
        Log($"Indexed {candidates.Count} candidates");
        foreach (var pass in new[] { "first", "repeat" })
        {
            using var stop = new CancellationTokenSource();
            var baseline = Working();
            long peak = baseline;
            var readBefore = ReadBytes();
            var timer = Stopwatch.StartNew();
            var monitor = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested) { peak = Math.Max(peak,Working()); await Task.Delay(15); }
            });
            var report = await Task.Run(() => scanner.ScanAsync(candidates,DuplicateMode.Exact,88,null,null,default));
            timer.Stop();
            var read = ReadBytes() - readBefore;
            stop.Cancel(); await monitor;
            Require(report.Groups.Count == SmallGroups + 2 && report.Groups.Sum(g=>g.Files.Count)==SmallGroups*2+202, "Incorrect exact matches.");
            evidence.Add(new { pass, scanMs=timer.Elapsed.TotalMilliseconds, readBytes=read, privatePeakBytes=peak,
                initialWorkingBytes=baseline, report.Candidates, report.FullReads, groups=report.Groups.Count,
                hashBytes=report.GetType().GetProperty("ContentBytesRead")?.GetValue(report),
                throttledBytes=report.GetType().GetProperty("ThrottledBytes")?.GetValue(report),
                cacheHits=report.GetType().GetProperty("CacheHits")?.GetValue(report) });
        }
        candidates.Clear();
        typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["duplicates"]);
        var open = typeof(WorkspacePage).GetMethod("OpenDuplicates", InstancePrivate)!;
        var page = (DuplicateView)((ContentPresenter)workspace.FindName("DuplicateHost")).Content;
        ((CheckBox)page.FindName("IncludeSmall")).IsChecked = true;
        var start = Stopwatch.StartNew();
        open.Invoke(workspace, [root, null]);
        var results = (ListView)page.FindName("ResultList");
        var primary = (Button)page.FindName("PrimaryActionButton");
        await Until(() => primary.Content as string == "移入回收站" && results.Items.Count > 0, "No scan results.", 120);
        var firstPaint = start.Elapsed.TotalMilliseconds;
        Require(results.Items.Count == 60, "Bounded group page missing.");
        await Task.Delay(250);
        var scroll=Elements(results).OfType<ScrollViewer>().First();
        var steps=new List<double>();
        for(int i=1;i<=30;i++)
        {
            double target=Math.Min(scroll.ScrollableHeight, scroll.ViewportHeight * (i % 8) * .8);
            var time=Stopwatch.StartNew();
            scroll.ChangeView(null,target,null,true);
            await Task.Yield();
            results.UpdateLayout();
            await Until(()=>Math.Abs(scroll.VerticalOffset-target)<2,"List did not scroll.",8);
            await Task.Yield();
            steps.Add(time.Elapsed.TotalMilliseconds);
        }
        var values=steps.Order().ToArray();
        evidence.Add(new { nativeScroll=true, firstPaintMs=firstPaint, boundGroups=results.Items.Count,
            scrollingWorkingBytes=Working(), scrollMedianMs=values[values.Length/2],
            scrollP95Ms=values[(int)Math.Ceiling(values.Length*.95)-1], maxMs=values[^1], samplesMs=steps });
        var next = (Button)page.FindName("NextPageBtn");
        var prev = (Button)page.FindName("PreviousPageBtn");
        InvokeButton(next);
        var row = (DuplicateGroupRow)results.Items[0];
        var change = row.Group.Files.First(f => f != row.Review.Original);
        row.ChooseKeeper(change);
        InvokeButton(prev);
        InvokeButton(next);
        Require(((DuplicateGroupRow)results.Items[0]).Review.Original.Path == change.Path, "Manual original was lost across pages.");
        InvokeButton(prev);
        DuplicateGroupRow? many;
        while ((many = results.Items.OfType<DuplicateGroupRow>().FirstOrDefault(g => g.CopyCount == 200)) is null)
        {
            Require(next.IsEnabled, "Large group was missing.");
            InvokeButton(next);
        }
        results.SelectedItem = many;
        Require(many.CreateCopies().Length == 200, "Large group does not expose every copy.");
        await Settle(page);
        await SaveWorkspacePhoto("many-exact-results");
        evidence.Add(new { allPagesAccessible = true, manualOriginalPreserved = true, groupOf200Accessible = true });
        await MeasureSustainedReads(ReadBytes);
    }

    private static async Task MeasureSustainedReads(Func<ulong> readBytes)
    {
        var paths = new[] { Path.Join(profile,"stream-a.bin"), Path.Join(profile,"stream-b.bin") };
        var created = new List<string>();
        try
        {
            var chunk = new byte[256 * 1024];
            new Random(261126).NextBytes(chunk);
            var files = new List<DuplicateFile>();
            foreach (var path in paths)
            {
                using (var stream = new FileStream(path, FileMode.CreateNew))
                {
                    created.Add(path);
                    for (int i = 0; i < 384; i++) stream.Write(chunk);
                }
                var entry = IndexEntryReader.Read(path)!.Value;
                files.Add(new(path,entry.LogicalBytes,entry.AllocatedBytes,entry.Stamp));
            }

            var samples = new List<double>();
            var first = readBytes();
            var last = first;
            var timer = Stopwatch.StartNew();
            var lastTime = timer.Elapsed;
            var scan = Task.Run(() => new DuplicateScanner().ScanAsync(files,DuplicateMode.Exact,88,null,null,default));
            do
            {
                await Task.WhenAny(scan,Task.Delay(500));
                var now = timer.Elapsed;
                var total = readBytes();
                if ((now-lastTime).TotalMilliseconds >= 450)
                    samples.Add((total-last) / (1024d * 1024) / (now-lastTime).TotalSeconds);
                lastTime = now;
                last = total;
            } while (!scan.IsCompleted);
            var report = await scan;
            Require(report.Groups.Count == 1 && report.Groups[0].Files.Count == 2, "Large exact pair missing.");
            evidence.Add(new { sustained=true, fileMiB=96, elapsedMs=timer.Elapsed.TotalMilliseconds,
                processReadBytes=last-first, halfSecondMiBPerSec=samples,
                throttledBytes=report.GetType().GetProperty("ThrottledBytes")?.GetValue(report) });
        }
        finally
        {
            foreach (var path in created) File.Delete(path);
        }
    }
}
