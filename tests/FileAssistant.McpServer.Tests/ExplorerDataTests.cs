using FileAssistant.Indexing;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.McpServer;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;

namespace FileAssistant.McpServer.Tests;

public sealed class ExplorerDataTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("FileKite-McpIndex-").FullName;
    private string Root => Path.Join(temp, "files");
    private string Folder => Path.Join(Root, "reports");
    private string Profile => Path.Join(temp, "profile");
    private string Document => Path.Join(Folder, "项目报告.pdf");
    private string Small => Path.Join(Folder, "second.txt");
    private string Cache => Path.Join(Profile, "Indexes");

    public ExplorerDataTests()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Document, new byte[32 * 1024]);
        File.WriteAllBytes(Small, new byte[8 * 1024]);
        File.WriteAllBytes(Path.Join(Root, "outside.pdf"), new byte[64 * 1024]);
    }

    [Fact]
    public void ContentQueriesReturnOfficeAndPdfHitSnippetsAndFirstPage()
    {
        var doc = Path.Join(Folder, "notes.docx");
        using (var zip = System.IO.Compression.ZipFile.Open(doc, System.IO.Compression.ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
            w.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Office invoice April</w:t></w:r></w:p></w:body></w:document>""");
        using var pdf = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var page = pdf.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        var font = pdf.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        page.AddText("PDF invoice April", 14, new UglyToad.PdfPig.Core.PdfPoint(40,760), font);
        File.WriteAllBytes(Document, pdf.Build());
        LocalSearchFiles.PdfTextExtractor = FileAssistant.Infrastructure.Engines.Pdf.PdfSearchTextExtractor.Extract;
        Save(Root, true);
        var hits = new ExplorerData(Profile).Search("content:invoice", Root, null, 0, 10);
        Assert.Equal(2, hits.Entries.Count);
        Assert.All(hits.Entries, e => Assert.Contains("invoice", e.Snippet));
        var preview = new WorkbenchTools(Profile).Call("filekite_quicklook", JsonSerializer.SerializeToElement(new { path = Document }));
        Assert.NotEmpty(JsonSerializer.SerializeToElement(preview, McpSession.Json).GetProperty("png").GetBytesFromBase64());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SharedReadersPageFolderAndRankSubtreeAcrossIndexFormats(bool live)
    {
        var store = Save(Root, live);
        var explorer = new ExplorerData(Profile);
        var folder = explorer.Browse(Folder, false, 0, 1);
        Assert.Equal("index", folder.Source);
        Assert.Equal(2, folder.Total);
        Assert.True(folder.HasMore);
        Assert.Equal(Document, Assert.Single(folder.Entries).Path);
        Assert.Equal(Folder, folder.Breadcrumbs[^1].Path);
        Assert.True(folder.AttributedBytes > 0);
        var next = explorer.Browse(Folder, true, 1, 1);
        Assert.False(next.HasMore);
        Assert.Equal(Small, Assert.Single(next.Entries).Path);
        Assert.Equal(Document, Assert.Single(explorer.Search("ext:pdf size:>16kb dm:7days", Folder, "documents", 0, 10).Entries).Path);
        Assert.Equal(Document, Assert.Single(explorer.Search("xiangmu", Root, null, 0, 10).Entries).Path);
        Assert.Empty(explorer.Search("ext:pdf", Folder, "folders", 0, 10).Entries);
        Assert.Empty(explorer.Search("ext:pdf", Folder, null, 90, 10).Entries);
        Assert.Equal(store.DatabasePath, Assert.Single(Directory.GetFiles(Cache, "*.sqlite3")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LargeFileKindFiltersTheSubtreeAndKeepsUnfilteredChildCapacity(bool live)
    {
        var nested = Directory.CreateDirectory(Path.Combine(Folder, "nested")).FullName;
        var image = Path.Combine(nested, "picture.JPG");
        var clip = Path.Combine(Folder, "clip.mp4");
        var archive = Path.Combine(Folder, "archive.zip");
        File.WriteAllBytes(image, new byte[32 * 1024]);
        File.WriteAllBytes(clip, new byte[64 * 1024]);
        File.WriteAllBytes(archive, new byte[48 * 1024]);
        File.WriteAllBytes(Path.Join(Root, "elsewhere.jpg"), new byte[96 * 1024]);
        Save(Root, live);
        var explorer = new ExplorerData(Profile);

        var media = explorer.Browse(Folder, true, 0, 1, kind: "MEDIA");
        Assert.Equal("media", media.Kind);
        Assert.Equal(2, media.Total);
        Assert.Equal(clip, Assert.Single(media.Entries).Path);
        Assert.True(media.HasMore);
        var next = explorer.Browse(Folder, true, 1, 1, kind: "media");
        Assert.Equal(image, Assert.Single(next.Entries).Path);
        Assert.False(next.HasMore);

        Assert.Equal("children", media.CategoryScope);
        var categories = Assert.IsAssignableFrom<IReadOnlyList<IndexedSpaceCategory>>(media.Categories);
        Assert.Equal(media.AttributedBytes, categories.Sum(category => category.Bytes));
        Assert.Equal(5, categories.Sum(category => category.Count));
        Assert.Equal(2, categories.Single(category => category.Kind == "documents").Count);
        Assert.Equal(1, categories.Single(category => category.Kind == "media").Count);
        Assert.Equal(archive, Assert.Single(explorer.Browse(Folder, true, 0, 10, kind: "other").Entries).Path);
        Assert.Equal(nested, Assert.Single(explorer.Browse(Folder, false, 0, 10, kind: "folders").Entries).Path);
        Assert.Empty(explorer.Browse(Folder, true, 0, 10, kind: "folders").Entries);
        Assert.Throws<ArgumentException>(() => explorer.Browse(Folder, true, 0, 10, kind: "unexpected"));
    }

    [Fact]
    public void ListVolumesSeparatesNameAndSpaceIndexesAndSummarizesTheVolumeRoot()
    {
        var drive = Path.GetPathRoot(Root)!;
        using var scan = new SpaceScanner().Scan(Root, null, default);
        var store = new IndexCatalog(Cache).ForRoot(drive);
        // Seed the drive's catalog entry with isolated file data, never enumerate the live drive.
        var metadata = scan.Metadata with { Root = drive };
        store.Replace(metadata with { ScanMethod = "目录名称索引" }, scan.Entries.Count, scan.Entries, default);
        var explorer = new ExplorerData(Profile);

        var names = explorer.ListVolumes().Volumes.Single(volume => volume.Path == drive);
        Assert.True(names.NameIndexed);
        Assert.False(names.SpaceIndexed);
        Assert.False(names.Indexed);
        Assert.Null(names.Categories);

        store.Replace(metadata, scan.Entries.Count, scan.Entries, default);
        var space = explorer.ListVolumes().Volumes.Single(volume => volume.Path == drive);
        Assert.True(space.NameIndexed);
        Assert.True(space.SpaceIndexed);
        Assert.True(space.Indexed);
        Assert.Equal("children", space.CategoryScope);
        var categories = Assert.IsAssignableFrom<IReadOnlyList<IndexedSpaceCategory>>(space.Categories);
        Assert.Equal(2, categories.Sum(category => category.Count));
        Assert.Equal(scan.Entries[0].CountedBytes, categories.Sum(category => category.Bytes));
    }

    [Fact]
    public void SearchUsesEachIndexedSubtreeOnceAndIncludesSeparateRoots()
    {
        Save(Root);
        Save(Folder);
        var other = Directory.CreateDirectory(Path.Join(temp, "more")).FullName;
        File.WriteAllText(Path.Join(other, "other.pdf"), "sample");
        Save(other);
        var data = new ExplorerData(Profile);
        var first = data.Search("ext:pdf", null, null, 0, 2);
        var second = data.Search("ext:pdf", null, null, 2, 2);
        Assert.Equal(3, first.Total);
        Assert.Equal(3, first.Entries.Concat(second.Entries).Select(e => e.Path).Distinct().Count());
        Assert.False(second.HasMore);
    }

    [Fact]
    public void RecycledSubtreeDisappearsFromCountsRankingAndSearchUntilRestored()
    {
        Save(Root);
        var explorer = new ExplorerData(Profile);
        var before = explorer.Browse(Root, false, 0, 3);
        var moved = Path.Join(temp, "isolated-recycle");
        Directory.Move(Folder, moved);
        explorer.Invalidate([Folder, Small]);
        var after = explorer.Browse(Root, false, 0, 3);
        Assert.Single(after.Entries);
        Assert.DoesNotContain(after.Categories!, category => category.Kind == "folders");
        Assert.True(after.AttributedBytes < before.AttributedBytes);
        Assert.Equal(1, explorer.Browse(Root, true, 0, 1).Total);
        Assert.Equal(1, explorer.Search("ext:pdf", null, null, 0, 10).Total);
        Directory.Move(moved, Folder);
        Assert.Equal(2, explorer.Search("ext:pdf", null, null, 0, 10).Total);
        Assert.Equal(before.AttributedBytes, explorer.Browse(Root, false, 0, 3).AttributedBytes);
    }

    [Fact]
    public void UnindexedVolumeUsesSingleLevelMetadataAndLeavesProfileUntouched()
    {
        var explorer = new ExplorerData(Profile);
        Assert.Contains(explorer.ListVolumes().Volumes, volume => volume.Path == Path.GetPathRoot(Root) && !volume.Indexed);
        var folder = explorer.Browse(Root, false, 0, 10);
        Assert.Equal("directory", folder.Source);
        Assert.Null(folder.Entries.Single(e => e.IsDirectory).SizeBytes);
        Assert.DoesNotContain(folder.Entries, e => e.Path == Document);
        Assert.Equal(1, folder.Categories!.Single(category => category.Kind == "folders").UnknownCount);
        Assert.Equal("outside.pdf", Assert.Single(explorer.Browse(Root, false, 0, 1, kind: "documents").Entries).Name);
        Assert.Equal("needsIndex", explorer.Browse(Root, true, 0, 50).Source);
        Assert.Equal("needsIndex", explorer.Search("ext:pdf", null, null, 0, 50).Source);
        Assert.False(Directory.Exists(Profile));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StagingReadsIndexedLogicalSizesAndCountsNestedSelectionsOnce(bool live)
    {
        var store = Save(Root, live);
        var scan = Assert.Single(new IndexCatalog(Cache).List());
        Assert.Equal(40 * 1024, store.ReadDirectoryLogicalBytes(scan, Folder, default));
        Assert.Null(store.ReadDirectoryLogicalBytes(scan, Document, default));
        File.WriteAllBytes(Document, new byte[96 * 1024]);

        var tools = new WorkbenchTools(Profile);
        var args = JsonSerializer.SerializeToElement(new { action = "add", paths = new[] { Root, Folder, Document } });
        var basket = JsonSerializer.SerializeToElement(tools.Call("filekite_staging", args), McpSession.Json);
        Assert.Equal(104 * 1024, basket.GetProperty("totalBytes").GetInt64());
        var sizes = basket.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("path").GetString()!, item => item.GetProperty("sizeBytes").GetInt64());
        Assert.Equal(40 * 1024, sizes[Folder]);
        Assert.Equal(96 * 1024, sizes[Document]);
    }

    [Fact]
    public void NameOnlySnapshotCanSearchButDoesNotReportZeroDirectoryAllocation()
    {
        var store = new IndexCatalog(Cache).ForRoot(Root);
        Assert.True(store.PublishSearchNames(Cache, default));
        var data = new ExplorerData(Profile);
        Assert.Equal(Document, Assert.Single(data.Search("xiangmu", Root, null, 0, 10).Entries).Path);
        Assert.Equal("partialIndex", data.Search("ext:pdf", Root, null, 0, 10).Source);
        Assert.Null(data.Browse(Root, false, 0, 10).Entries.Single(e => e.IsDirectory).SizeBytes);
        Assert.Contains("Only the name index", data.Browse(Root, true, 0, 10).Notice);
    }

    [Fact]
    public async Task SidebarReadsCommittedPagesDuringDesktopRebuildAndReleasesWalBeforeNextRequest()
    {
        var writer = Save(Root);
        var data = new ExplorerData(Profile);
        File.WriteAllBytes(Document, new byte[96 * 1024]);
        File.WriteAllBytes(Path.Join(Folder, "new.pdf"), new byte[16 * 1024]);
        using var next = new SpaceScanner().Scan(Root, null, default);
        using var resume = new ManualResetEventSlim();
        var insideTransaction = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IEnumerable<SpaceEntry> PausedRows()
        {
            insideTransaction.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Reader did not finish.");
            foreach (var entry in next.Entries) yield return entry;
        }
        var rebuild = Task.Run(() => writer.ReplaceLive(next.Metadata, next.Entries.Count, PausedRows(), default, null));
        await insideTransaction.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var before = Fingerprints(writer.DatabasePath);
            var frozen = data.Search("ext:pdf", Folder, null, 0, 10);
            Assert.Equal(32 * 1024, Assert.Single(frozen.Entries).LogicalBytes);
            Assert.Equal(2, data.Browse(Folder, true, 0, 10).Total);
            Assert.Equal(before, Fingerprints(writer.DatabasePath));
        }
        finally { resume.Set(); await rebuild; }

        var after = data.Search("ext:pdf", Folder, null, 0, 10);
        Assert.Equal(2, after.Total);
        Assert.Equal(96 * 1024, after.Entries.Single(e => e.Path == Document).LogicalBytes);
        using var checkpoint = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = writer.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        checkpoint.Open();
        using var command = checkpoint.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        using var status = command.ExecuteReader();
        Assert.True(status.Read());
        Assert.Equal(0, status.GetInt32(0));
        Assert.Equal(0, status.GetInt32(1));

        static string[] Fingerprints(string database) => new[] { database, database + "-wal" }.Select(path =>
        {
            if (!File.Exists(path)) return "absent";
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(file));
        }).ToArray();
    }

    private IndexStore Save(string root, bool live = true)
    {
        var store = new IndexCatalog(Cache).ForRoot(root);
        using var scan = new SpaceScanner().Scan(root, null, default);
        if (live) store.ReplaceLive(scan.Metadata, scan.Entries.Count, scan.Entries, default, null);
        else store.Replace(scan.Metadata, scan.Entries.Count, scan.Entries, default);
        return store;
    }

    public void Dispose() => Directory.Delete(temp, true);
}
