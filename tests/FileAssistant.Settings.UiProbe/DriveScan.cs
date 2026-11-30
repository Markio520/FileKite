using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileAssistant.App.Features.Duplicates;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Duplicates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static string scanVolume = "";
    private static bool repeatScan;

    private static async Task MeasureDriveScan(WorkspacePage workspace)
    {
        Require(Path.GetPathRoot(scanVolume) == scanVolume && Directory.Exists(scanVolume), "Select an existing volume root");
        bool measureMemory = Environment.GetEnvironmentVariable("FILEKITE_PERF_MEMORY") == "1";
        if (measureMemory)
        {
            await Task.Delay(1500);
            await SamplePrivate("startup-window", 0);
        }
        Log("Opening duplicate workspace");
        typeof(WorkspacePage).GetMethod("NavigateTo",InstancePrivate)!.Invoke(workspace,["duplicates"]);
        var host = (ContentPresenter)workspace.FindName("DuplicateHost");
        await Until(() => host.Content is DuplicateView, "Duplicate view did not load");
        var page = (DuplicateView)host.Content;
        var start = (Button)page.FindName("PrimaryActionButton");
        var openScope = typeof(DuplicateView).GetMethod("OpenScopeAsync", InstancePrivate)!;
        var status = (TextBlock)page.FindName("StatusText");
        var progress = (ProgressBar)page.FindName("Progress");
        var changeScope = (Button)page.FindName("ChangeScopeButton");
        await Until(() => page.IsLoaded && page.ActualWidth > 0, "Duplicate page not ready.");
        await Settle(page);
        Log("Duplicate workspace ready");
        for(int round=1;round<=(repeatScan?2:1);round++)
        {
            await (Task)openScope.Invoke(page, [scanVolume, null, false])!;
            await Until(() => start.IsEnabled && start.Content as string == "开始查重", "Scope did not become ready.");
            var watch=Stopwatch.StartNew();
            using var process=Process.GetCurrentProcess();
            var cpuBefore = process.TotalProcessorTime;
            long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            ulong peakPrivate = ReadPrivateWorkingSet(process);
            GetProcessIoCounters(process.Handle,out var initial);
            InvokeButton(start);
            await Until(()=>start.Content as string=="取消", $"Scan did not start: {status.Text}");
            long next=0;double? hashStarted=null;
            while(start.Content as string=="取消")
            {
                peakPrivate = Math.Max(peakPrivate, ReadPrivateWorkingSet(process));
                if(!status.Text.Contains("索引") && hashStarted is null) hashStarted=watch.Elapsed.TotalMilliseconds;
                if(watch.ElapsedMilliseconds>=next)
                {
                    GetProcessIoCounters(process.Handle,out var io);
                    Log($"round={round} seconds={watch.Elapsed.TotalSeconds:F1} status={status.Text} readMiB={(io.ReadBytes-initial.ReadBytes)/1048576.0:F1}");
                    next=watch.ElapsedMilliseconds+10000;
                }
                await Task.Delay(100);
            }
            var ms=watch.Elapsed.TotalMilliseconds;
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
            Require(changeScope.IsEnabled && changeScope.Visibility == Visibility.Visible, "No scan results: " + status.Text);
            GetProcessIoCounters(process.Handle,out var final);
            process.Refresh();
            var groups=(IReadOnlyList<DuplicateGroup>)typeof(DuplicateView).GetField("groups",InstancePrivate)!.GetValue(page)!;
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach(var g in groups.OrderBy(g=>g.Files.Min(f=>f.Path),StringComparer.Ordinal))
            {
                foreach(var f in g.Files.OrderBy(f=>f.Path,StringComparer.Ordinal)){digest.AppendData(Encoding.UTF8.GetBytes(f.Path));digest.AppendData([0]);}
                digest.AppendData([0]);
            }
            evidence.Add(new { round,volume=scanVolume,ms,indexMs=hashStarted,candidates=(int)progress.Maximum,groups=groups.Count,files=groups.Sum(g=>g.Files.Count),
                bytesRead=final.ReadBytes-initial.ReadBytes,peakWorkingSet=process.PeakWorkingSet64, peakPrivate, allocated,
                cpuMs=(process.TotalProcessorTime-cpuBefore).TotalMilliseconds,resultDigest=Convert.ToHexString(digest.GetHashAndReset()) });
            Log($"results round={round} ms={ms:F0} groups={groups.Count}");
        }
        if (!measureMemory) return;
        var navigate = typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!;
        await Task.Delay(1500);
        await SamplePrivate("duplicate-results-idle", 0);
        navigate.Invoke(workspace, ["workspace"]);
        await Task.Delay(1500);
        await SamplePrivate("shared-index-idle-after-duplicate-page", 0);

        navigate.Invoke(workspace, ["space"]);
        using var spaceProcess = Process.GetCurrentProcess();
        long spaceAllocated = GC.GetTotalAllocatedBytes(precise: true);
        ulong spacePeak = ReadPrivateWorkingSet(spaceProcess);
        var spaceTime = Stopwatch.StartNew();
        var scan = Space.ScanAsync(scanVolume);
        while (!scan.IsCompleted || Space.IsLoadingView || Space.TypeTotals.Count == 0 && Space.Snapshot is not null)
        {
            Require(spaceTime.Elapsed < TimeSpan.FromSeconds(90), "Whole-volume space view did not settle.");
            spacePeak = Math.Max(spacePeak, ReadPrivateWorkingSet(spaceProcess));
            await Task.Delay(85);
        }
        await scan;
        Require(Space.Snapshot is not null, "Whole-volume space snapshot failed.");
        evidence.Add(new { state = "space-scan", ms = spaceTime.Elapsed.TotalMilliseconds, peakPrivate = spacePeak,
            allocated = GC.GetTotalAllocatedBytes(precise: true) - spaceAllocated, entries = Space.Snapshot!.Entries.Count });
        await Task.Delay(1500);
        await SamplePrivate("space-results-idle", Space.Snapshot.Entries.Count);
        long listAllocated = GC.GetTotalAllocatedBytes(precise: true);
        ulong listPeak = ReadPrivateWorkingSet(spaceProcess);
        var listTime = Stopwatch.StartNew();
        Space.Show(FileAssistant.Core.Features.SpaceAnalysis.SpaceView.LargeFiles);
        while (Space.IsLoadingView)
        {
            Require(listTime.Elapsed < TimeSpan.FromSeconds(60), "Whole-volume list did not settle.");
            listPeak = Math.Max(listPeak, ReadPrivateWorkingSet(spaceProcess));
            await Task.Delay(85);
        }
        Require(Space.Result is { Indices.Length: > 0 }, "Whole-volume list is empty.");
        evidence.Add(new { state = "space-large-list", ms = listTime.Elapsed.TotalMilliseconds, peakPrivate = listPeak,
            allocated = GC.GetTotalAllocatedBytes(precise: true) - listAllocated, entries = Space.Result!.Indices.Length });
        await Task.Delay(1500);
        await SamplePrivate("space-large-list-idle", Space.Result.Indices.Length);
        navigate.Invoke(workspace, ["workspace"]);
        await Until(() => Space.Snapshot is null, "Space snapshot was not released when leaving the page.");
        await Task.Delay(1500);
        await SamplePrivate("shared-index-idle-after-space-page", 0);
    }

    private static ulong ReadPrivateWorkingSet(Process process)
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        Require(GetProcessMemoryInfo(process.Handle, ref counters, counters.Size), "Missing private working-set counters.");
        return (ulong)counters.PrivateWorking;
    }
}
