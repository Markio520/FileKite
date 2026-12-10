using System.Text.Json;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.Organize;
using FileAssistant.Core.Features.Preview;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Core.Models;
using FileAssistant.Core.Paths;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class SharedFoundationsAndPerfTests
{
    [Fact]
    public void WindowsPathSyntax_HandlesDriveRootsSubtreesAndRejectsInvalidSegments()
    {
        Assert.Equal(@"C:\Projects\Demo", WindowsPathSyntax.NormalizeLocal(@"C:\Projects\Demo\"));
        Assert.True(WindowsPathSyntax.IsSameOrUnder(@"C:\Projects\Demo\a.txt", @"C:\Projects\Demo"));
        Assert.True(WindowsPathSyntax.IsSameOrUnder(@"C:\Projects\Demo", @"C:\"));
        Assert.False(WindowsPathSyntax.IsSameOrUnder(@"C:\ProjectsExtra\a.txt", @"C:\Projects"));

        Assert.Throws<IOException>(() => WindowsPathSyntax.NormalizeLocal(@"\\server\share\file.txt"));
        Assert.Throws<IOException>(() => WindowsPathSyntax.NormalizeLocal(@"C:\Projects\file.txt:ads"));
        Assert.Throws<IOException>(() => WindowsPathSyntax.NormalizeLocal(@"C:\Projects\trailing. \file.txt"));
    }

    [Fact]
    public void SystemPathCatalog_DetectsCriticalBootRootsAndManagedSegmentsZeroAlloc()
    {
        Assert.True(SystemPathCatalog.IsCriticalBootRootChild(@"C:\Windows\System32\cmd.exe", @"C:\"));
        Assert.True(SystemPathCatalog.IsCriticalBootRootChild(@"C:\pagefile.sys", @"C:\"));
        Assert.False(SystemPathCatalog.IsCriticalBootRootChild(@"C:\Users\Alice\Documents", @"C:\"));

        Assert.True(SystemPathCatalog.ContainsManagedSegment(@"D:\Repo\node_modules\pkg\index.js", SystemPathCatalog.DevelopmentCacheNames));
        Assert.True(SystemPathCatalog.ContainsManagedSegment(@"C:\$Recycle.Bin\S-1-5-21\item", SystemPathCatalog.VolumeManagedSegmentNames));
        Assert.False(SystemPathCatalog.ContainsManagedSegment(@"D:\Repo\src\Program.cs", SystemPathCatalog.DevelopmentCacheNames));
    }

    [Fact]
    public void FileCategoryCatalog_MapsExtensionsConsistentlyAcrossModules()
    {
        Assert.Equal(SpaceKind.Image, FileCategoryCatalog.SpaceKindOf("photo.WEBP", isDirectory: false));
        Assert.Equal(SpaceKind.Folder, FileCategoryCatalog.SpaceKindOf("photo.WEBP", isDirectory: true));
        Assert.Equal("表格", FileCategoryCatalog.CopyCategoryFolder(@"D:\Reports\Q4.xlsm"));
        Assert.Equal("演示", FileCategoryCatalog.CopyCategoryFolder(@"D:\Reports\Deck.pptx"));
        Assert.Equal("安装程序", FileCategoryCatalog.CopyCategoryFolder(@"D:\Setup\installer.msix"));
        Assert.True(FileCategoryCatalog.MatchesGatherFilter("a.xlsx", GatherFilter.DocumentsAndSheets));
        Assert.False(FileCategoryCatalog.MatchesGatherFilter("a.png", GatherFilter.DocumentsAndSheets));
        Assert.True(FileCategoryCatalog.MatchesGatherFilter("a.png", GatherFilter.Images));
    }

    [Fact]
    public void WorkspacePalettes_ResolvesAllEightPalettesAndFallbacks()
    {
        Assert.Equal(8, WorkspacePalettes.All.Count);
        Assert.Equal("ocean", WorkspacePalettes.Resolve("OCEAN", darkFallback: false).Id);
        Assert.Equal("sand", WorkspacePalettes.Resolve("unknown", darkFallback: false).Id);
        Assert.Equal("charcoal", WorkspacePalettes.Resolve(null, darkFallback: true).Id);
    }

    [Fact]
    public void SearchFileDirectoryComparisonAndSyntaxTokenizerCoalescePlainRuns()
    {
        var f1 = new SearchFile(@"D:\Alpha\1.txt", false, 10, null);
        var f2 = new SearchFile(@"D:\Beta\1.txt", false, 10, null);
        Assert.True(f1.CompareDirectoryTo(f2) < 0);
        Assert.Equal(0, f1.CompareDirectoryTo(new SearchFile(@"d:\alpha\2.txt", false, 20, null)));

        // Indentation + punctuation + plain identifiers coalesce into single contiguous spans
        var lines = SyntaxTokenizer.Tokenize("    foo.bar(baz);", "test.cs");
        var single = Assert.Single(lines);
        var span = Assert.Single(single.Spans);
        Assert.Equal(SyntaxTokenKind.Plain, span.Kind);
        Assert.Equal("    foo.bar(baz);", span.Text);
    }

    [Fact]
    public void SourceGeneratedJsonContexts_RoundTripCollectionsAndSpaceMetadata()
    {
        var folderId = Guid.NewGuid();
        var snapshot = new FileCollectionSnapshot(
            1,
            [new CollectionFolder(folderId, Guid.Empty, "精选素材")],
            [new CollectionEntry(Guid.NewGuid(), folderId, new SearchFile(@"D:\Media\clip.mp4", false, 4096, DateTimeOffset.UnixEpoch))],
            folderId);

        var collectionJson = JsonSerializer.Serialize(snapshot, FileCollectionJsonContext.Default.FileCollectionSnapshot);
        Assert.DoesNotContain("\"Directory\":", collectionJson);
        var restoredCollection = JsonSerializer.Deserialize(collectionJson, FileCollectionJsonContext.Default.FileCollectionSnapshot)!;
        Assert.Equal(snapshot.CurrentFolderId, restoredCollection.CurrentFolderId);
        Assert.Equal(@"D:\Media\clip.mp4", Assert.Single(restoredCollection.Entries).File.FullPath);

        var baseline = new SpaceBaselineSnapshot(
            "snap-1", @"D:\", DateTimeOffset.UnixEpoch, "Baseline", true, false, "MFT", false,
            1048576, 10, 2, [new SpaceBaselineFolder("", 1048576), new SpaceBaselineFolder("Media", 524288)]);
        var baselineJson = JsonSerializer.Serialize(baseline, SpaceDataJsonContext.Default.SpaceBaselineSnapshot);
        var restoredBaseline = JsonSerializer.Deserialize(baselineJson, SpaceDataJsonContext.Default.SpaceBaselineSnapshot)!;
        Assert.Equal(2, restoredBaseline.Directories.Length);

        var migration = new FolderMigrationRecord("m1", @"C:\Games\Demo", @"D:\FileKiteMigrated\Demo", 2048, 4, DateTimeOffset.UnixEpoch, "ok");
        var migJson = JsonSerializer.Serialize([migration], FolderMigrationJsonContext.Default.FolderMigrationRecordArray);
        var restoredMig = JsonSerializer.Deserialize(migJson, FolderMigrationJsonContext.Default.FolderMigrationRecordArray)!;
        Assert.Equal(@"C:\Games\Demo", Assert.Single(restoredMig).SourcePath);
    }
}
