using System.Diagnostics;
using System.Text.Json;
using FileAssistant.McpServer;
using ImageMagick;

namespace FileAssistant.McpServer.Tests;

public sealed partial class WorkbenchToolsTests : IDisposable
{
    private readonly DirectoryInfo fixture = Directory.CreateTempSubdirectory("FileKite-AiWorkbench-");
    private readonly string profile;
    private readonly WorkbenchTools workbench;
    public WorkbenchToolsTests()
    {
        profile = Path.Combine(fixture.FullName, "separate-profile");
        workbench = new(profile);
    }

    private string Sample(string name, string content = "one")
    {
        var path = Path.Combine(fixture.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }
    private static JsonElement Invoke(WorkbenchTools backend, string name, object args) =>
        JsonSerializer.SerializeToElement(backend.Call("filekite_" + name, JsonSerializer.SerializeToElement(args)), McpSession.Json);
    private JsonElement Call(string name, object args) => Invoke(workbench, name, args);
    private static string Id(JsonElement plan) => plan.GetProperty("planId").GetString()!;
    private static string Target(JsonElement plan) => plan.GetProperty("rows")[0].GetProperty("target").GetString()!;

    [Fact]
    public async Task ProfileBasketMergesTwoClientsAndOnlyRemovesReferences()
    {
        var first = Sample("first.txt", "123");
        var second = Sample("second.txt","4567");
        var other = new WorkbenchTools(profile);
        await Task.WhenAll(Task.Run(() => Call("staging", new { action = "add", paths = new[] { first,first } })),
            Task.Run(() => Invoke(other, "staging", new { action = "add", paths = new[] { second } })));
        var basket = Call("staging", new { action = "list" });
        Assert.Equal(2, basket.GetProperty("count").GetInt32());
        Assert.Equal(7, basket.GetProperty("totalBytes").GetInt64());
        Assert.Equal(1, Invoke(other, "staging", new { action = "remove", paths = new[] { first } }).GetProperty("count").GetInt32());
        Assert.Equal(0, Call("staging", new { action = "clear" }).GetProperty("count").GetInt32());
        Assert.True(File.Exists(first) && File.Exists(second));
    }

    [Fact]
    public void RenameUsesReviewedPlanAndUndoRemapsBasket()
    {
        var input = Sample("rename.txt");
        Call("staging", new { action = "add", paths = new[] { input } });
        var plan = Call("batch_preview", new { kind = "rename", pattern = "{name}_{n}" });
        var id = Id(plan);
        var target = Target(plan);
        Assert.Equal("rename_01.txt", Path.GetFileName(target));
        Assert.True(plan.GetProperty("canExecute").GetBoolean());
        Assert.False(Call("batch_execute", new { planId = id, confirmed = false }).GetProperty("executed").GetBoolean());
        Assert.True(File.Exists(input));
        Assert.Equal("batch_preview_expired",
            Assert.Throws<ToolFailure>(() => Call("batch_execute", new { planId = "missing", confirmed = true })).Code);
        var run = Call("batch_execute", new { planId = id, confirmed = true });
        Assert.True(run.GetProperty("canUndo").GetBoolean());
        Assert.Equal(target, Call("staging", new { action = "list" }).GetProperty("items")[0].GetProperty("path").GetString());
        Assert.False(File.Exists(input));
        Assert.True(Call("batch_execute", new { planId = id, confirmed = true }).GetProperty("executed").GetBoolean());
        Call("batch_undo", new { planId = id, confirmed = false });
        Assert.True(File.Exists(target));
        Assert.True(Call("batch_undo", new { planId = id, confirmed = true }).GetProperty("undone").GetBoolean());
        Assert.Equal(input, Call("staging", new { action = "list" }).GetProperty("items")[0].GetProperty("path").GetString());
        Assert.True(File.Exists(input));
    }

    [Fact]
    public void ConflictAndStaleInputLeaveBatchUntouched()
    {
        var input = Sample("original.txt");
        Sample("taken.txt");
        var bad = Call("batch_preview", new { kind = "rename", paths = new[] { input }, pattern = "taken" });
        Assert.False(bad.GetProperty("canExecute").GetBoolean());
        Assert.Throws<IOException>(() => Call("batch_execute", new { planId = Id(bad), confirmed = true }));
        var plan = Call("batch_preview", new { kind = "rename", paths = new[] { input }, pattern = "unused" });
        File.AppendAllText(input, "changed");
        Assert.Equal("batch_preview_stale",
            Assert.Throws<ToolFailure>(() => Call("batch_execute", new { planId = Id(plan), confirmed = true })).Code);
        Assert.False(File.Exists(Target(plan)));
    }

    [Fact]
    public void ImplicitPreviewRejectsAChangedBasketFromAnotherClient()
    {
        var input = Sample("before.txt");
        Call("staging", new { action = "add", paths = new[] { input } });
        var plan = Call("batch_preview", new { kind = "rename", pattern = "after" });
        Assert.True(plan.GetProperty("fromStaging").GetBoolean());
        Assert.Equal(input, plan.GetProperty("inputPaths")[0].GetString());
        Invoke(new WorkbenchTools(profile), "staging", new { action = "clear" });
        Assert.Equal("batch_preview_stale",
            Assert.Throws<ToolFailure>(() => Call("batch_execute", new { planId = Id(plan), confirmed = true })).Code);
        Assert.True(File.Exists(input));
    }

    [Fact]
    public void OrganizeCopiesWithoutOverwriteAndUndoRetainsUnrelatedFiles()
    {
        var input = Sample("one.txt");
        var destination = Path.Combine(fixture.FullName, "archive");
        var plan = Call("batch_preview", new { kind = "organize", paths = new[] { input }, destination, layout = "extension" });
        var target = Target(plan);
        var run = Call("batch_execute", new { planId = Id(plan), confirmed = true });
        Assert.True(run.GetProperty("canUndo").GetBoolean());
        Assert.Equal("one", File.ReadAllText(target));
        var outsider = Path.Combine(Path.GetDirectoryName(target)!, "unrelated.txt");
        File.WriteAllText(outsider, "keep");
        var undo = Call("batch_undo", new { planId = Id(plan), confirmed = true });
        Assert.False(undo.GetProperty("undone").GetBoolean());
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(input) && File.Exists(outsider));
        File.Delete(outsider);
        Assert.True(Call("batch_undo", new { planId = Id(plan), confirmed = true }).GetProperty("undone").GetBoolean());
        Assert.False(Directory.Exists(destination));
    }

    [Fact]
    public void FormatsUseTheIntersectionOfEveryInputAndExcludeSameFormat()
    {
        var image = Sample("photo.png");
        var document = Sample("notes.docx");
        var single = Call("batch_status", new { paths = new[] { image } });
        var formats = single.GetProperty("conversionTargets").EnumerateArray().Select(s => s.GetString()).ToArray();
        Assert.Contains("jpeg", formats);
        Assert.Contains("avif", formats);
        Assert.DoesNotContain("png", formats);
        Call("staging", new { action = "add", paths = new[] { image, document } });
        Assert.Empty(Call("batch_status", new { }).GetProperty("conversionTargets").EnumerateArray());
        Assert.Throws<ArgumentException>(() => Call("batch_preview", new { kind = "convert", format = "pdf" }));
    }

    [Fact]
    public void OfflineConversionCreatesARealImageAndUndoProtectsReplacement()
    {
        var input = Path.Combine(fixture.FullName,"source.png");
        using (var image = new MagickImage(MagickColors.Blue, 4, 3)) image.Write(input, MagickFormat.Png);
        var plan = Call("batch_preview", new { kind = "convert", paths = new[] { input }, format = "webp", quality = 85 });
        var target = Target(plan);
        var run = Call("batch_execute", new { planId = Id(plan), confirmed = true });
        Assert.True(run.GetProperty("canUndo").GetBoolean());
        using (var converted = new MagickImage(target)) Assert.Equal(MagickFormat.WebP, converted.Format);
        File.Move(target, Path.Combine(fixture.FullName,"moved-generated.webp"));
        File.WriteAllText(target, "external replacement");
        var undo = Call("batch_undo", new { planId = Id(plan), confirmed = true });
        Assert.False(undo.GetProperty("undone").GetBoolean());
        Assert.Equal("external replacement", File.ReadAllText(target));
        Assert.True(File.Exists(input));
    }

    [Fact]
    public void DuplicateScanHashesExactCopiesAndGuardsSurvivorAndChangedTargets()
    {
        var first = Sample("A.txt","duplicate sample");
        var second = Sample("B.txt","duplicate sample");
        Sample("C.txt","not a duplicate!");
        var scan = Call("cleanup_scan", new { kind = "duplicates", paths = new[] { fixture.FullName }, minBytes = 0 });
        var group = Assert.Single(scan.GetProperty("groups").EnumerateArray());
        var keep = group.GetProperty("keepPath").GetString()!;
        var copy = keep == first ? second : first;
        Assert.Throws<IOException>(() => workbench.GuardRecycle([keep]));
        Assert.Throws<IOException>(() => workbench.GuardRecycle([fixture.FullName]));
        using (workbench.GuardRecycle([copy])) Assert.True(File.Exists(keep));
        var unrelated = fixture.CreateSubdirectory("empty");
        var otherScan = Call("cleanup_scan", new { kind = "duplicates", paths = new[] { unrelated.FullName }, minBytes = 0 });
        Assert.Empty(otherScan.GetProperty("groups").EnumerateArray());
        Assert.Throws<IOException>(() => workbench.GuardRecycle([keep]));
        using (workbench.GuardRecycle([copy])) Assert.True(File.Exists(keep));
        File.AppendAllText(copy, "changed");
        Assert.Throws<IOException>(() => workbench.GuardRecycle([copy]));
        var refreshed = Call("cleanup_scan", new { kind = "duplicates", paths = new[] { fixture.FullName }, minBytes = 0 });
        Assert.Empty(refreshed.GetProperty("groups").EnumerateArray());
        using (workbench.GuardRecycle([copy])) Assert.True(File.Exists(copy));
    }

    [Fact]
    public void TruncatedDuplicateScanReportsAllGroupsAndRetainsRefreshThreshold()
    {
        for (var i = 0; i < 101; i++)
        {
            Sample($"first-{i:D3}.txt", $"unique-{i:D3}");
            Sample($"second-{i:D3}.txt", $"unique-{i:D3}");
        }
        var scan = Call("cleanup_scan", new { kind = "duplicates", paths = new[] { fixture.FullName }, minBytes = 1 });
        Assert.Equal(101, scan.GetProperty("totalGroups").GetInt32());
        Assert.Equal(100, scan.GetProperty("groups").GetArrayLength());
        Assert.Equal(1L, scan.GetProperty("minBytes").GetInt64());
    }

    [Fact]
    public void BatchCreationRequiresDestinationBeforeReviewingEntries()
    {
        var failure = Assert.Throws<ArgumentException>(() => Call("batch_preview", new { kind = "create", entries = new[] { new { relativePath = "draft" } } }));
        Assert.Contains("existing destination", failure.Message);
        Assert.False(Directory.Exists(Path.Combine(fixture.FullName, "draft")));
    }

    [Fact]
    public void DuplicateGroupReportsFullCountWhenItsRowsAreTruncated()
    {
        for (var i = 0; i < 105; i++) Sample($"copy-{i:D3}.txt", "same content");
        var scan = Call("cleanup_scan", new { kind = "duplicates", paths = new[] { fixture.FullName }, minBytes = 0 });
        var group = Assert.Single(scan.GetProperty("groups").EnumerateArray());
        Assert.Equal(105, group.GetProperty("count").GetInt32());
        Assert.Equal(105, group.GetProperty("totalCount").GetInt32());
        Assert.True(group.GetProperty("truncated").GetBoolean());
        Assert.Equal(100, group.GetProperty("items").GetArrayLength());
        Assert.True(group.GetProperty("items")[0].GetProperty("keep").GetBoolean());
    }

    [Fact]
    public void ResidueScanRequiresEvidenceBeforeFlaggingCandidate()
    {
        var marked = fixture.CreateSubdirectory("orphan-candidate");
        File.WriteAllText(Path.Combine(marked.FullName, "uninstall.log"), "private fixture text");
        var plain = fixture.CreateSubdirectory("private-documents");
        var scan = Call("cleanup_scan", new { kind = "residue", paths = new[] { fixture.FullName } });
        Assert.Contains(scan.GetProperty("items").EnumerateArray(), e => e.GetProperty("path").GetString() == marked.FullName &&
            e.GetProperty("status").GetString() == "possibleResidue");
        Assert.DoesNotContain(scan.GetProperty("items").EnumerateArray(), e => e.GetProperty("path").GetString() == plain.FullName);
        Assert.DoesNotContain("private fixture text", scan.GetRawText());
        Assert.True(Directory.Exists(marked.FullName));
    }

    [Fact]
    public async Task LocksExposeOnlyScannedOwnersAndRejectUnreviewedClose()
    {
        var path = Sample("locked.txt");
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell","v1.0","powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        command.Environment["FILEKITE_WORKBENCH_FIXTURE"] = path;
        foreach (var arg in new[] { "-NoProfile","-NonInteractive","-Command",
            "$handle=[IO.File]::Open($env:FILEKITE_WORKBENCH_FIXTURE,'Open','Read','Read'); [Console]::WriteLine('ready'); [void][Console]::ReadLine(); $handle.Dispose()" })
            command.ArgumentList.Add(arg);
        using var owner = Process.Start(command)!;
        try
        {
            Assert.Equal("ready", await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)));
            var scan = Call("cleanup_scan", new { kind = "locks", paths = new[] { path } });
            var id = scan.GetProperty("scanId").GetString();
            Assert.Contains(scan.GetProperty("locks").EnumerateArray(), row => row.GetProperty("pid").GetInt32() == owner.Id);
            Assert.Throws<IOException>(() => Call("unlock", new { scanId = id, pids = new[] { 1 }, confirmed = true }));
            Assert.False(owner.HasExited);
        }
        finally { owner.StandardInput.Close(); await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
    }

    public void Dispose() => fixture.Delete(recursive: true);
}
