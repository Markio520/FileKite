using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Infrastructure.Tests;

public sealed class ExactDuplicatePerformanceTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo root=Directory.CreateTempSubdirectory("FileKite-ExactIo-");
    private DuplicateFile Save(string name, byte[] bytes)
    {
        var path=Path.Join(root.FullName,name);
        File.WriteAllBytes(path,bytes);
        var e=IndexEntryReader.Read(path)!.Value;
        return new(path,e.LogicalBytes,e.AllocatedBytes,e.Stamp);
    }

    [Fact]
    public void AdaptiveReadsRampWithinBoundsAndBackOffOnASlowRead()
    {
        const int mib = 1024 * 1024;
        var budget = new ExactReadBudget(default, adaptive: true);
        Assert.Equal(64L*mib,budget.RateBytesPerSecond);
        for (int i=0;i<4;i++) budget.Observe(8*mib,1);
        Assert.Equal(768L*mib,budget.RateBytesPerSecond);
        budget.Observe(mib, System.Diagnostics.Stopwatch.Frequency/20);
        Assert.Equal(64L*mib,budget.RateBytesPerSecond);
        budget.Observe(8*mib,1);
        Assert.Equal(64L*mib,budget.RateBytesPerSecond);
    }

    [Fact]
    public async Task SmallFilesDoNotDisplaceExpensiveConfirmedHashes()
    {
        if (new DriveInfo(root.Root.FullName) is not { DriveType: DriveType.Fixed, DriveFormat: "NTFS" }) return;
        var content = new byte[4*1024*1024];
        var large = new[] {Save("large-a", content), Save("large-b", content)};
        var scanner = new DuplicateScanner();
        Assert.Single((await scanner.ScanAsync(large,DuplicateMode.Exact,88,null,null,default,true)).Groups);
        var small = Enumerable.Range(0,4100).Select(i=>Save($"small-{i}",BitConverter.GetBytes(i))).ToArray();
        await scanner.ScanAsync(small,DuplicateMode.Exact,88,null,null,default,true);
        var repeat = await scanner.ScanAsync(large,DuplicateMode.Exact,88,null,null,default,true);
        Assert.Single(repeat.Groups);
        Assert.Equal(0,repeat.ContentBytesRead);
    }

    private sealed class InlineProgress(Action<DuplicateProgress> update) : IProgress<DuplicateProgress>
    {
        public void Report(DuplicateProgress value) => update(value);
    }

    [Fact]
    public async Task AProtectedCopyIsNotRecycledEvenWithAValidFileStamp()
    {
        Directory.CreateDirectory(Path.Join(root.FullName, "node_modules"));
        var original = Save("original", [1, 2, 3]);
        var managed = Save(Path.Join("node_modules", "installed"), [1, 2, 3]);
        var hiddenPath = Path.Join(root.FullName, "hidden");
        File.WriteAllBytes(hiddenPath, [1, 2, 3]);
        File.SetAttributes(hiddenPath, FileAttributes.Hidden);
        try
        {
            var stat = IndexEntryReader.Read(hiddenPath)!.Value;
            var hidden = new DuplicateFile(hiddenPath, stat.LogicalBytes, stat.AllocatedBytes, stat.Stamp);
            var result = await DuplicateRecycler.RecycleAsync([new([original, managed, hidden])], [managed.Path, hidden.Path], 0, default);
            Assert.Empty(result.Removed);
            Assert.Equal(2, result.Errors.Count);
            Assert.Contains(result.Errors, error => error.Contains("系统或软件管理", StringComparison.Ordinal));
            Assert.All(new[] { original, managed, hidden }, file => Assert.True(File.Exists(file.Path)));
        }
        finally { File.SetAttributes(hiddenPath, FileAttributes.Normal); }
    }

    [Fact]
    public async Task LargeGroupReportsBytesAndCanBeCancelledMidFile()
    {
        var files = new List<DuplicateFile>();
        foreach (var name in new[]{"a","b"})
        {
            var path=Path.Join(root.FullName,name);
            using (var file=File.Create(path)) file.SetLength(96L*1024*1024);
            var info=IndexEntryReader.Read(path)!.Value;
            files.Add(new(path,info.LogicalBytes,info.AllocatedBytes,info.Stamp));
        }
        using var stop = new CancellationTokenSource();
        var progress = new InlineProgress(p=>
        {
            if (p.GroupBytesRead<=0 || p.GroupBytesRead>=p.GroupBytes) return;
            Assert.Equal(192L*1024*1024,p.GroupBytes);
            stop.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new DuplicateScanner().ScanAsync(files,DuplicateMode.Exact,88,null,progress,stop.Token,true));
    }

    [Fact]
    public async Task LargeFilesWithIdenticalEndsAndMiddleOnlyHashSurvivingCandidates()
    {
        var data = new byte[4 * 1024 * 1024];
        var first = Save("original", data);
        var same = Save("copy", data);
        data[data.Length / 4]++;
        var other = Save("different", data);
        var report = await new DuplicateScanner().ScanAsync([first, same, other], DuplicateMode.Exact, 88, null, null, default);
        Assert.Equal(2, Assert.Single(report.Groups).Files.Count);
        Assert.Equal(2, report.FullReads);
        Assert.True(report.ContentBytesRead < 9L * 1024 * 1024);
    }

    [Fact]
    public async Task CompactTailSampleRejectsAnUnequalPairBeforeFullHash()
    {
        var data = new byte[512 * 1024];
        var first = Save("first", data);
        data[^1] = 1;
        var second = Save("second", data);
        var report = await new DuplicateScanner().ScanAsync([first, second], DuplicateMode.Exact, 88, null, null, default);
        Assert.Empty(report.Groups);
        Assert.Equal(0, report.FullReads);
        Assert.Equal(2L * (8 + 16) * 1024, report.ContentBytesRead);
    }

    [Fact]
    public async Task ParallelBucketReusesOneVerifiedHandlePerFile()
    {
        var bytes = new byte[256 * 1024];
        var files = Enumerable.Range(0, 12).Select(i => Save($"copy-{i}.bin", bytes)).ToArray();
        for (int run = 0; run < 8; run++)
        {
            var report = await new DuplicateScanner().ScanAsync(files, DuplicateMode.Exact, 88, null, null, default);
            Assert.Equal(files.Length, Assert.Single(report.Groups).Files.Count);
            Assert.Equal(files.Length, report.ExactMetrics!.OpenedFiles);
            Assert.Equal(0, report.Skipped);
        }
    }

    [Fact]
    public async Task SmallCopiesReadOnceAndRestoringModificationTimeCannotReuseChangedContent()
    {
        var bytes=new byte[8192];
        var a=Save("A.dat",bytes);
        var b=Save("B.dat",bytes);
        var scanner=new DuplicateScanner();
        var first=await scanner.ScanAsync([b,a,a],DuplicateMode.Exact,88,null,null,default);
        Assert.Single(first.Groups); Assert.Equal(2,first.Candidates);
        Assert.Equal(16384,first.ContentBytesRead); Assert.Equal(2,first.FullReads);
        var cached=await scanner.ScanAsync([a,b],DuplicateMode.Exact,88,null,null,default);
        if(new DriveInfo(root.Root.FullName) is { DriveType: DriveType.Fixed, DriveFormat: "NTFS" })
        {
            Assert.Equal(0,cached.ContentBytesRead);
            Assert.Equal(2,cached.CacheHits);
        }
        var time=File.GetLastWriteTimeUtc(b.Path);
        bytes[3000]=1;
        File.WriteAllBytes(b.Path,bytes);
        File.SetLastWriteTimeUtc(b.Path,time);
        Assert.Empty((await scanner.ScanAsync([a,b],DuplicateMode.Exact,88,null,null,default)).Groups);
        var alias=a with { Path=Path.Join(root.FullName,"a.DAT") };
        Assert.Empty((await scanner.ScanAsync([a,alias],DuplicateMode.Exact,88,null,null,default)).Groups);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task FixedNtfsArchiveSurvivesNewScannersAndRevalidatesFileRevisions(int mebibytes)
    {
        if (new DriveInfo(root.Root.FullName) is not { DriveType: DriveType.Fixed, DriveFormat: "NTFS" }) return;
        byte[] bytes = new byte[mebibytes * 1024 * 1024];
        var first = Save("first.bin", bytes);
        var second = Save("second.bin", bytes);
        string cache = Path.Combine(root.FullName, "hashes.bin");
        string cacheFile = Path.Combine(root.FullName, $"hashes-{char.ToUpperInvariant(root.Root.FullName[0])}.bin");

        Task<DuplicateReport> Scan() => new DuplicateScanner(exactCachePath: cache)
            .ScanAsync([first, second], DuplicateMode.Exact, 88, null, null, default, adaptiveReads: true);

        var initial = await Scan();
        Assert.Single(initial.Groups);
        Assert.Equal(2, initial.FullReads);
        var repeated = await Scan();
        Assert.Single(repeated.Groups);
        // NTFS volumes without a usable change journal continue to read complete files.
        if (!File.Exists(cacheFile))
        {
            Assert.Equal(0, repeated.CacheHits);
            Assert.Equal(2, repeated.FullReads);
            output.WriteLine("File and volume journal unavailable in this fixture.");
            return;
        }
        Assert.Equal(2, repeated.CacheHits);
        Assert.Equal(0, repeated.ContentBytesRead);
        output.WriteLine($"Cold bytes={initial.ContentBytesRead}, archive bytes={new FileInfo(cacheFile).Length}, repeated bytes={repeated.ContentBytesRead}");

        byte[] damaged = File.ReadAllBytes(cacheFile);
        damaged[^1] ^= 1;
        File.WriteAllBytes(cacheFile, damaged);
        var recovered = await Scan();
        Assert.Single(recovered.Groups);
        Assert.Equal(2, recovered.FullReads);

        var time = File.GetLastWriteTimeUtc(second.Path);
        bytes[500_000] = 1; // Outside the sampled blocks and offsets.
        File.WriteAllBytes(second.Path, bytes);
        File.SetLastWriteTimeUtc(second.Path, time);
        var changed = await Scan();
        Assert.Empty(changed.Groups);
        Assert.Equal(1, changed.FullReads);
    }

    [Fact]
    public async Task LocalFastOpenSkipsAnAncestorJunctionEvenForAValidPhysicalStamp()
    {
        if (new DriveInfo(root.Root.FullName) is not { DriveType: DriveType.Fixed, DriveFormat: "NTFS" }) return;
        var genuine = Save("one.bin", new byte[8192]);
        string data = Directory.CreateDirectory(Path.Combine(root.FullName, "data")).FullName;
        var duplicate = Save(Path.Combine("data", "two.bin"), new byte[8192]);
        string junction = Path.Combine(root.FullName, "junction");
        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "/c", "mklink", "/J", junction, data }) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        try
        {
            var routed = duplicate with { Path = Path.Combine(junction, "two.bin") };
            var scan = await new DuplicateScanner().ScanAsync([genuine, routed], DuplicateMode.Exact, 88, null, null, default, adaptiveReads: true);
            Assert.Empty(scan.Groups);
            Assert.Equal(1, scan.Skipped);
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public async Task CommonHeadersAndTrailersAreEliminatedBeforeFullHash()
    {
        var content=new byte[512*1024];
        var files=Enumerable.Range(0,48).Select(i=>
        {
            content[content.Length/2]=(byte)i;
            return Save($"{i}.bin",content);
        }).ToArray();
        var result=await new DuplicateScanner().ScanAsync(files,DuplicateMode.Exact,88,null,null,default);
        Assert.Empty(result.Groups); Assert.Equal(0,result.FullReads);
        Assert.Equal(files.Length*8192L,result.ContentBytesRead);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(64)]
    public async Task SustainedReadsShareAnAllowanceAndCanBeCancelled(int fileMiB)
    {
        var files=new List<DuplicateFile>();
        foreach(var name in new[]{"first","second"})
        {
            var path=Path.Join(root.FullName,name);
            using(var stream=File.Create(path)) stream.SetLength(fileMiB*1024L*1024);
            var e=IndexEntryReader.Read(path)!.Value;
            files.Add(new(path,e.LogicalBytes,e.AllocatedBytes,e.Stamp));
        }
        var r=await new DuplicateScanner().ScanAsync(files,DuplicateMode.Exact,88,null,null,default);
        output.WriteLine($"Content bytes={r.ContentBytesRead}, budgeted bytes={r.ThrottledBytes}, elapsed ms={r.Elapsed.TotalMilliseconds:F1}");
        Assert.Single(r.Groups); Assert.True(r.ThrottledBytes>=16L*1024*1024);
        if (fileMiB>=64) Assert.True(r.ThrottledBytes>=2L*fileMiB*1024*1024);
        Assert.True(r.Elapsed.TotalSeconds+.08 >= (r.ThrottledBytes-512*1024)/(64d*1024*1024));
        using var stop=new CancellationTokenSource(TimeSpan.FromMilliseconds(75));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new DuplicateScanner().ScanAsync(files,DuplicateMode.Exact,88,null,null,stop.Token));
    }
    public void Dispose() => root.Delete(true);
}
