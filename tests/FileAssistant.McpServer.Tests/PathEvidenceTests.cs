using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using FileAssistant.McpServer;

namespace FileAssistant.McpServer.Tests;

public sealed class PathEvidenceTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly DirectoryInfo fixture = Directory.CreateTempSubdirectory("FileKite-Mcp-Evidence-");
    private readonly PathEvidence evidence = new();

    [Fact]
    public void CacheDirectoryReturnsMeasuredSizesStructureAndNoFileContents()
    {
        var cache = fixture.CreateSubdirectory("node_modules");
        var subfolder = cache.CreateSubdirectory("package");
        var file = Path.Combine(subfolder.FullName, "private.txt");
        File.WriteAllText(file, "secret-body-marker");
        for (int i = 0; i < 17; i++)
            File.WriteAllBytes(Path.Combine(cache.FullName, $"asset-{i:D2}.bin"), new byte[8192 + i]);
        var missing = Path.Combine(fixture.FullName, "missing");

        var response = JsonSerializer.SerializeToElement(evidence.Inspect([cache.FullName, file, missing]), Json);
        Assert.DoesNotContain("secret-body-marker", response.GetRawText());
        var rows = response.GetProperty("items");
        Assert.Equal("developmentCache", rows[0].GetProperty("category").GetString());
        Assert.Equal("directory", rows[0].GetProperty("kind").GetString());
        Assert.Equal(18, rows[0].GetProperty("fileCount").GetInt32());
        Assert.Equal(1, rows[0].GetProperty("directoryCount").GetInt32());
        var children = rows[0].GetProperty("children").EnumerateArray().ToArray();
        Assert.Equal(15, children.Length);
        var sizes = children.Select(child => child.GetProperty("allocatedBytes").GetInt64()).ToArray();
        Assert.Equal(sizes.OrderDescending(), sizes);
        Assert.Contains(rows[0].GetProperty("extensions").EnumerateArray(),
            item => item.GetProperty("extension").GetString() == ".bin" && item.GetProperty("count").GetInt32() == 17);
        Assert.Equal(file, rows[1].GetProperty("path").GetString());
        Assert.Equal("file", rows[1].GetProperty("kind").GetString());
        Assert.Equal(new FileInfo(file).Length, rows[1].GetProperty("logicalBytes").GetInt64());
        Assert.False(rows[1].GetProperty("attributes").GetProperty("cloudPlaceholder").GetBoolean());
        Assert.True(rows[1].GetProperty("modifiedUtc").TryGetDateTime(out _));
        Assert.True(rows[1].GetProperty("accessedUtc").TryGetDateTime(out _));
        Assert.False(rows[2].GetProperty("exists").GetBoolean());
        Assert.Equal(JsonValueKind.Null, rows[2].GetProperty("allocatedBytes").ValueKind);
    }

    [Fact]
    public void SystemPathIsProtectedInEvidenceAndPreventsAConfirmationReceipt()
    {
        // This standard Windows subfolder is small enough for an interactive inspection.
        var system = Path.Combine(Environment.SystemDirectory, "drivers", "etc");
        var row = JsonSerializer.SerializeToElement(evidence.Inspect([system]), Json).GetProperty("items")[0];
        Assert.Equal("windows", row.GetProperty("category").GetString());
        Assert.True(row.GetProperty("protected").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("protectionReason").GetString()));
        var file = Path.Combine(fixture.FullName, "retain.txt");
        File.WriteAllText(file, "keep");
        var receipt = evidence.Recycle([file, system], false);
        Assert.Contains(receipt.Items, item => item.Path == system && item.Status == "protected");
        Assert.False(receipt.RequiresConfirmation);
        Assert.Null(receipt.PreviewId);
        Assert.Empty(receipt.InvalidatedPaths);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task ReportsProcessHoldingAnIsolatedFile()
    {
        var path = Path.Combine(fixture.FullName, "locked.txt");
        File.WriteAllText(path, "lock fixture");
        var shell = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true
        };
        shell.Environment["FILEKITE_LOCK_FIXTURE"] = path;
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "$held = [IO.File]::Open($env:FILEKITE_LOCK_FIXTURE,'Open','Read','Read'); [Console]::WriteLine('ready'); [void][Console]::ReadLine(); $held.Dispose()" })
            shell.ArgumentList.Add(arg);
        using var owner = Process.Start(shell)!;
        try
        {
            Assert.Equal("ready", await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)));
            var result = JsonSerializer.SerializeToElement(evidence.Inspect([path]), Json).GetProperty("items")[0];
            Assert.Contains(result.GetProperty("locks").EnumerateArray(), item =>
                item.GetProperty("pid").GetInt32() == owner.Id && item.GetProperty("name").GetString()!.Length > 0);
        }
        finally
        {
            owner.StandardInput.Close();
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void ConfirmedIsolatedFileMovesToRecycleBinAfterReview()
    {
        var path = Path.Combine(fixture.FullName, "recycle-" + Guid.NewGuid().ToString("N") + ".bin");
        File.WriteAllBytes(path, new byte[8192]);
        var preview = evidence.Recycle([path], false);
        Assert.True(preview.RequiresConfirmation);
        Assert.NotNull(preview.PreviewId);
        Assert.NotNull(preview.PreviewExpiresAt);
        Assert.Equal("pending", Assert.Single(preview.Items).Status);
        Assert.True(preview.TotalBytes > 0);
        Assert.Empty(preview.InvalidatedPaths);
        Assert.True(File.Exists(path));
        var receipt = evidence.Recycle([path], true, previewId: preview.PreviewId);
        Assert.Equal("recycled", Assert.Single(receipt.Items).Status);
        Assert.Equal(path, Assert.Single(receipt.InvalidatedPaths));
        Assert.Equal(preview.TotalBytes, receipt.RecycledBytes);
        Assert.Equal(0, receipt.ReleasedBytes);
        Assert.False(File.Exists(path));
        Assert.Equal("recycle_preview_expired", evidence.Recycle([path], true, previewId: preview.PreviewId).ErrorCode);
    }

    [Fact]
    public void ConfirmationRequiresAReceiptForTheEntireSelection()
    {
        var folder = fixture.CreateSubdirectory("selected");
        var file = Path.Combine(folder.FullName, "included.txt");
        var added = Path.Combine(fixture.FullName, "unreviewed.txt");
        File.WriteAllText(file, "retain");
        File.WriteAllText(added, "retain");
        var preview = evidence.Recycle([folder.FullName, file], false);
        Assert.True(preview.RequiresConfirmation);
        var missing = evidence.Recycle([folder.FullName, file], true);
        Assert.Equal("recycle_preview_required", missing.ErrorCode);
        Assert.Empty(missing.InvalidatedPaths);
        foreach (var selection in new[] { new[] { folder.FullName }, new[] { folder.FullName, file, added } })
        {
            var receipt = evidence.Recycle(selection, true, previewId: preview.PreviewId);
            Assert.Equal("recycle_preview_mismatch", receipt.ErrorCode);
            Assert.Empty(receipt.InvalidatedPaths);
            Assert.Equal("recycle_preview_expired", evidence.Recycle([folder.FullName, file], true, previewId: preview.PreviewId).ErrorCode);
            preview = evidence.Recycle([folder.FullName, file], false);
        }
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(added));
    }

    [Fact]
    public void CaseVariantsCannotBecomeAnAmbiguousRecycleSelection()
    {
        var file = Path.Combine(fixture.FullName, "retain.txt");
        var variant = Path.Combine(fixture.FullName, "RETAIN.txt");
        File.WriteAllText(file, "retain");
        var ambiguous = evidence.Recycle([file, variant], false);
        Assert.False(ambiguous.RequiresConfirmation);
        Assert.Null(ambiguous.PreviewId);
        Assert.Contains(ambiguous.Items, item => item.Path == variant && item.Status == "protected");
        var preview = evidence.Recycle([file, file], false);
        Assert.True(preview.RequiresConfirmation);
        Assert.Single(preview.Items);
        var attempted = evidence.Recycle([file, variant], true, previewId: preview.PreviewId);
        Assert.Equal("recycle_preview_mismatch", attempted.ErrorCode);
        Assert.Empty(attempted.InvalidatedPaths);
        Assert.True(File.Exists(file));
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ExpiredAndOtherConnectionReceiptsCannotBeConfirmed()
    {
        var file = Path.Combine(fixture.FullName, "retain.txt");
        File.WriteAllText(file, "retain");
        var clock = new TestClock(DateTimeOffset.UtcNow);
        var local = new PathEvidence(null, clock);
        var preview = local.Recycle([file], false);
        Assert.Equal("recycle_preview_expired", evidence.Recycle([file], true, previewId: preview.PreviewId).ErrorCode);
        clock.Now = preview.PreviewExpiresAt!.Value;
        var receipt = local.Recycle([file], true, previewId: preview.PreviewId);
        Assert.Equal("recycle_preview_expired", receipt.ErrorCode);
        Assert.Empty(receipt.InvalidatedPaths);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void ChangingDescendantAfterPreviewBlocksTheEntireBatch()
    {
        var folder = fixture.CreateSubdirectory("reviewed");
        var path = Path.Combine(folder.FullName, "retain.txt");
        var second = Path.Combine(fixture.FullName, "second.txt");
        File.WriteAllText(path, "version one");
        File.WriteAllText(second, "retain");
        var selected = new[] { folder.FullName, path, second };
        var preview = evidence.Recycle(selected, false);
        Assert.True(preview.RequiresConfirmation);
        File.AppendAllText(path, " version two");
        var receipt = evidence.Recycle(selected, true, previewId: preview.PreviewId);
        Assert.Equal("recycle_target_changed", receipt.ErrorCode);
        Assert.Contains(receipt.Items, item => item.Path == folder.FullName && item.Status == "failed");
        Assert.Contains(receipt.Items, item => item.Path == second && item.Status == "blocked");
        Assert.Empty(receipt.InvalidatedPaths);
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public void ReplacementAtTheSamePathNeedsANewPreview()
    {
        var path = Path.Combine(fixture.FullName, "reviewed.txt");
        var previous = Path.Combine(fixture.FullName, "moved.txt");
        File.WriteAllText(path, "same size");
        var modified = File.GetLastWriteTimeUtc(path);
        var preview = evidence.Recycle([path], false);
        Assert.True(preview.RequiresConfirmation);
        File.Move(path, previous);
        File.WriteAllText(path, "same size");
        File.SetLastWriteTimeUtc(path, modified);
        var receipt = evidence.Recycle([path], true, previewId: preview.PreviewId);
        Assert.Equal("recycle_target_changed", receipt.ErrorCode);
        Assert.Empty(receipt.InvalidatedPaths);
        Assert.True(File.Exists(path));
        Assert.True(File.Exists(previous));
    }

    [Fact]
    public void RefusesProfileAndInvalidPathsAndEnforcesBatchLimit()
    {
        var customProfile = fixture.CreateSubdirectory("profile");
        var local = new PathEvidence(customProfile.FullName);
        Assert.Equal("protected", Assert.Single(local.Recycle([fixture.FullName], false).Items).Status);
        Assert.Equal("protected", Assert.Single(local.Recycle(["relative.txt"], false).Items).Status);
        Assert.Throws<ArgumentException>(() => local.Inspect(Enumerable.Repeat(fixture.FullName, 11).ToArray()));
        Assert.Throws<ArgumentException>(() => local.Recycle([], true));
    }

    [Fact]
    public void DirectoryPreviewCountsDescendantsAndDeduplicatesHardLinkedBytesAcrossSelections()
    {
        var source = fixture.CreateSubdirectory("source");
        var nested = source.CreateSubdirectory("nested");
        var path = Path.Combine(nested.FullName, "original.bin");
        var alias = Path.Combine(fixture.FullName, "second-name.bin");
        File.WriteAllBytes(path, new byte[16384]);
        Assert.True(CreateHardLinkW(alias, path, 0));
        var preview = evidence.Recycle([source.FullName, alias, path], false);
        Assert.True(preview.RequiresConfirmation);
        var directory = Assert.Single(preview.Items, item => item.Path == source.FullName);
        Assert.Equal(1, directory.FileCount);
        Assert.Equal(1, directory.DirectoryCount);
        var link = Assert.Single(preview.Items, item => item.Path == alias);
        Assert.Equal(directory.AllocatedBytes, link.AllocatedBytes);
        Assert.True(preview.TotalBytes > 0);
        Assert.Equal(directory.AllocatedBytes, preview.TotalBytes);
        Assert.Equal("covered", Assert.Single(preview.Items, item => item.Path == path).Status);
    }

    [Fact]
    public void ProtectedDescendantBlocksDirectorySelectionInBothTools()
    {
        var nested = fixture.CreateSubdirectory("data").CreateSubdirectory("deep").CreateSubdirectory("WindowsApps");
        var file = Path.Combine(nested.FullName, "keep.bin");
        File.WriteAllText(file, "fixture");
        var report = JsonSerializer.SerializeToElement(evidence.Inspect([fixture.FullName]), Json).GetProperty("items")[0];
        Assert.True(report.GetProperty("protected").GetBoolean());
        var result = evidence.Recycle([fixture.FullName], false);
        Assert.Equal("protected", Assert.Single(result.Items).Status);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task JunctionAndItsAncestorCannotRecycleTheTarget()
    {
        var target = fixture.CreateSubdirectory("target");
        var holder = fixture.CreateSubdirectory("holder");
        var protectedFile = Path.Combine(target.FullName, "retained.bin");
        File.WriteAllText(protectedFile, "retained");
        var junction = Path.Combine(holder.FullName, "junction");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["FILEKITE_TEST_JUNCTION"] = junction;
        start.Environment["FILEKITE_TEST_TARGET"] = target.FullName;
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "New-Item -ItemType Junction -Path $env:FILEKITE_TEST_JUNCTION -Target $env:FILEKITE_TEST_TARGET -ErrorAction Stop | Out-Null" })
            start.ArgumentList.Add(arg);
        using var creator = Process.Start(start)!;
        await creator.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, creator.ExitCode);
        try
        {
            var evidenceRow = JsonSerializer.SerializeToElement(evidence.Inspect([junction]), Json).GetProperty("items")[0];
            Assert.True(evidenceRow.GetProperty("protected").GetBoolean());
            Assert.True(evidenceRow.GetProperty("attributes").GetProperty("reparsePoint").GetBoolean());
            foreach (var path in new[] { holder.FullName, junction, Path.Combine(junction, "retained.bin") })
                Assert.Equal("protected", Assert.Single(evidence.Recycle([path], false).Items).Status);
            Assert.True(File.Exists(protectedFile));
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public void ReportsOnlySuccessfulMovesWhenAnotherReviewedFileIsLocked()
    {
        var keep = Path.Combine(fixture.FullName, "held.bin");
        var move = Path.Combine(fixture.FullName, "move.bin");
        File.WriteAllBytes(move, new byte[8192]);
        File.WriteAllBytes(keep, new byte[16384]);
        using var locked = File.Open(keep, FileMode.Open, FileAccess.Read, FileShare.Read);
        var preview = evidence.Recycle([move, keep], false);
        Assert.True(preview.RequiresConfirmation);
        var receipt = evidence.Recycle([keep, move], true, previewId: preview.PreviewId);
        Assert.Equal("failed", Assert.Single(receipt.Items, item => item.Path == keep).Status);
        Assert.Equal("recycled", Assert.Single(receipt.Items, item => item.Path == move).Status);
        Assert.Equal(Assert.Single(preview.Items, item => item.Path == move).AllocatedBytes, receipt.RecycledBytes);
        Assert.Equal(move, Assert.Single(receipt.InvalidatedPaths));
        Assert.Equal(0, receipt.ReleasedBytes);
        Assert.True(File.Exists(keep));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newName, string existing, nint security);

    public void Dispose() => fixture.Delete(recursive: true);
}
