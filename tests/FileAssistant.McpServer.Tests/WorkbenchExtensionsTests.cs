using System.Text.Json;
using ImageMagick;

namespace FileAssistant.McpServer.Tests;

public sealed partial class WorkbenchToolsTests
{
    [Fact]
    public void MigrationAndRestoreRequireSeparateLedgerPreviews()
    {
        var source = Directory.CreateDirectory(Path.Join(fixture.FullName, "src")).FullName;
        var target = Path.Join(fixture.FullName, "dst");
        File.WriteAllText(Path.Join(source, "report.txt"), "keep");
        JsonElement Preview() => Call("folder_migrate", new { action = "migrate", source, target, confirmed = false });
        var previewId = Preview().GetProperty("previewId").GetString();
        Assert.False(Directory.Exists(target));
        File.AppendAllText(Path.Join(source,"report.txt"), " this");
        Assert.Throws<ArgumentException>(() => Call("folder_migrate", new { action = "migrate", source, target, previewId, confirmed = true }));
        previewId = Preview().GetProperty("previewId").GetString();
        var result = Call("folder_migrate", new { action = "migrate", source, target, confirmed = true, previewId });
        Assert.True(result.GetProperty("succeeded").GetBoolean(), result.GetProperty("message").GetString());
        var recordId = result.GetProperty("record").GetProperty("id").GetString();
        Assert.True(File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("Healthy", Call("folder_migrate", new { action = "list" }).GetProperty("records")[0].GetProperty("health").GetString());
        Assert.Throws<ArgumentException>(() => Call("folder_migrate", new { action = "restore", recordId, confirmed = true }));
        var restore = Call("folder_migrate", new { action = "restore", recordId });
        var restored = Call("folder_migrate", new { action = "restore", recordId, confirmed = true, previewId = restore.GetProperty("previewId").GetString() });
        Assert.True(restored.GetProperty("succeeded").GetBoolean(), restored.GetProperty("message").GetString());
        Assert.False(File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("keep this", File.ReadAllText(Path.Join(source, "report.txt")));
    }

    [Fact]
    public void ResidueCleanupRequiresReviewedEvidenceAndMatchingRecycleReceipt()
    {
        var folder = Directory.CreateDirectory(Path.Join(fixture.FullName,"retired-app")).FullName;
        File.WriteAllText(Path.Join(folder, "uninstall.log"), "test marker");
        var paths = new[] { folder };
        var scan = Call("cleanup_scan", new { kind = "residue", paths });
        var scanId = scan.GetProperty("scanId").GetString();
        Assert.Throws<ArgumentException>(() => Call("clean_residue", new { scanId, paths = new[] { Sample("outside.txt") }, confirmed = false }));
        var preview = Call("clean_residue", new { scanId, paths, confirmed = false });
        Assert.True(Directory.Exists(folder));
        var r = Call("clean_residue", new { scanId, paths, confirmed = true, previewId = preview.GetProperty("previewId").GetString() });
        Assert.Equal("recycled", r.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void MoveUndoLeavesAnIdenticalReplacementInPlace()
    {
        var file = Sample("original.txt");
        var destination = Directory.CreateDirectory(Path.Join(fixture.FullName, "out")).FullName;
        var plan = Call("batch_preview", new { kind = "organize", paths = new[] { file }, layout = "flat", destination, move = true });
        Call("batch_execute", new { planId = Id(plan), confirmed = true });
        var target = Target(plan);
        File.Move(target, target + ".retained");
        File.WriteAllText(target, File.ReadAllText(target + ".retained"));
        Assert.Throws<IOException>(() => Call("batch_undo", new { planId = Id(plan), confirmed = true }));
        Assert.True(File.Exists(target));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void IndividualNamesAndRuleOptionsReachNamingEngine()
    {
        var file = Sample("DropAB.txt");
        var plan = Call("batch_preview", new { kind = "rename", items = new[] { new { source = file, target = "Invoice.txt" } } });
        Assert.Equal("Invoice.txt", Path.GetFileName(Target(plan)));
        Assert.False(plan.GetProperty("fromStaging").GetBoolean());
        var rules = Call("batch_preview", new { kind = "rename", paths = new[] { file }, pattern = "{name}_{n}",
            find = "Drop", replacement = "pre", delete = "A", removeAt = 1, removeCount = 2, @case = "upper", start = 4, step = 3, digits = 3 });
        Assert.Equal("EB_004.txt", Path.GetFileName(Target(rules)));
    }

    [Fact]
    public void MixedCreationTreeCopiesTemplateAndRestoresOnlyOwnedEntries()
    {
        var dest = Directory.CreateDirectory(Path.Join(fixture.FullName, "create")).FullName;
        Directory.CreateDirectory(Path.Join(dest, "retained"));
        var template = Sample("template.txt", "reviewed template");
        var plan = Call("batch_preview", new { kind = "create", destination = dest, entries = new object[] {
            new { relativePath = "retained/new/notes.txt", isDirectory = false, template },
            new { relativePath = "empty" } } });
        var id = Id(plan);
        var target = Path.Join(dest, "retained/new/notes.txt");
        Assert.False(File.Exists(target));
        Assert.True(Call("batch_execute", new { planId = id, confirmed = true }).GetProperty("canUndo").GetBoolean());
        Assert.Equal("reviewed template", File.ReadAllText(target));
        Call("batch_undo", new { planId = id, confirmed = true });
        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(Path.Join(dest, "empty")));
        Assert.True(Directory.Exists(Path.Join(dest, "retained")));
    }

    [Fact]
    public void OrganizeUsesReviewedMoveAndUndoMovesBack()
    {
        var file = Sample("sample.txt");
        var dest = Directory.CreateDirectory(Path.Join(fixture.FullName, "sorted")).FullName;
        File.WriteAllText(Path.Combine(dest, "sample.txt"), "existing");
        JsonElement Preview(string conflict) => Call("batch_preview", new { kind = "organize", paths = new[] { file },
            layout = "flat", destination = dest, move = true, conflict });
        Assert.False(Preview("skip").GetProperty("canExecute").GetBoolean());
        var plan = Preview("number");
        Call("batch_execute", new { planId = Id(plan), confirmed = true });
        Assert.True(File.Exists(Target(plan)));
        Assert.False(File.Exists(file));
        Call("batch_undo", new { planId = Id(plan), confirmed = true });
        Assert.Equal("one", File.ReadAllText(file));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(dest, "sample.txt")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void ShredRequiresExactReviewAndProtectsChangedFiles(int passes)
    {
        var file = Sample("discard.txt");
        var paths = new[] { file };
        Assert.Throws<ArgumentException>(() => Call("shred_paths", new { paths, passes, confirmed = true }));
        string Preview() => Call("shred_paths", new { paths, passes, confirmed = false }).GetProperty("previewId").GetString()!;
        var ticket = Preview();
        Assert.True(File.Exists(file));
        Assert.Throws<ArgumentException>(() => Call("shred_paths", new { paths, passes = 4 - passes, confirmed = true, previewId = ticket }));
        ticket = Preview();
        File.AppendAllText(file, " changed");
        var stale = Call("shred_paths", new { paths, passes, confirmed = true, previewId = ticket });
        Assert.Equal("Failed", stale.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.True(File.Exists(file));
        ticket = Preview();
        Call("shred_paths", new { paths, passes, confirmed = true, previewId = ticket });
        Assert.False(File.Exists(file));
        Assert.Throws<ArgumentException>(() => Call("shred_paths", new { paths, passes, confirmed = true, previewId = ticket }));
        var blocked = Call("shred_paths", new { paths = new[] { Environment.SystemDirectory }, confirmed = false });
        Assert.False(blocked.GetProperty("requiresConfirmation").GetBoolean());
        Assert.NotEmpty(blocked.GetProperty("issues").EnumerateArray());
    }

    [Fact]
    public void GrowthComparesWithSelectedPersistentBaseline()
    {
        var path = Directory.CreateDirectory(Path.Join(fixture.FullName, "track")).FullName;
        var file = Path.Join(path, "data");
        File.WriteAllBytes(file, new byte[4096]);
        var id = Call("space_growth", new { action = "capture", path }).GetProperty("baseline").GetProperty("id").GetString();
        Assert.Equal(id, Call("space_growth", new { action = "list", path }).GetProperty("snapshots")[0].GetProperty("id").GetString());
        File.WriteAllBytes(file, new byte[8192]);
        Assert.Equal(4096, Call("space_growth", new { action = "compare", path, baselineId = id }).GetProperty("netDeltaBytes").GetInt64());
    }

    [Fact]
    public void QuickLookReturnsBoundedTextAndRealImageThumbnail()
    {
        var path = Sample("sample.cs", "// sample " + new string('a', 100_000));
        var text = Call("quicklook", new { path });
        Assert.StartsWith("// sample", text.GetProperty("text").GetString());
        Assert.InRange(text.GetProperty("text").GetString()!.Length, 8, 32768);
        path = Path.Join(fixture.FullName,"image.png");
        using (var image = new MagickImage(MagickColors.Red, 800, 600)) image.Write(path);
        var data = Call("quicklook", new { path });
        using var thumb = new MagickImage(data.GetProperty("png").GetBytesFromBase64());
        Assert.InRange(thumb.Width, 1u, 384u);
    }
}
