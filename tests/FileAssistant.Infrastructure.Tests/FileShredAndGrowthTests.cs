using System.Runtime.InteropServices;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.Infrastructure.Tests;

public sealed class FileShredAndGrowthTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "FileKite-v140-test-" + Guid.NewGuid().ToString("N")[..8]);

    public FileShredAndGrowthTests() => Directory.CreateDirectory(tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
    }

    [Theory]
    [InlineData(CleanupMethod.ShredQuick)]
    [InlineData(CleanupMethod.ShredStandard)]
    public void ShredOverwritesReadOnlyFileAndDirectoryTreeLeavingNoTrace(CleanupMethod method)
    {
        var folder = Path.Combine(tempDir, "secret-" + method);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "confidential.txt");
        File.WriteAllText(file, new string('S', 64 * 1024));
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden);

        var engine = new FileCleanupEngine();
        var plan = engine.Plan([folder], null, CancellationToken.None);
        Assert.Single(plan.Roots);
        Assert.Empty(plan.Issues);

        var results = engine.Run(plan, method, null, CancellationToken.None, takeOwnership: false);
        var result = Assert.Single(results);
        Assert.Equal(CleanupStatus.Succeeded, result.Status);
        Assert.False(Directory.Exists(folder));
        Assert.False(File.Exists(file));
        // Ensure obfuscated rename leftovers were completely removed.
        Assert.Empty(Directory.EnumerateFileSystemEntries(tempDir, "fk_*"));
    }

    [Fact]
    public void ShredRejectsAPlanWhoseDirectoryWasReplacedWithAJunction()
    {
        var source = Directory.CreateDirectory(Path.Combine(tempDir, "source")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(tempDir, "target")).FullName;
        File.WriteAllText(Path.Combine(source, "document.txt"), "selected");
        var protectedFile = Path.Combine(target, "document.txt");
        File.WriteAllText(protectedFile, "other file");
        var engine = new FileCleanupEngine();
        var plan = engine.Plan([source], null, default);
        Assert.Single(plan.Roots);
        var original = Path.Combine(tempDir, "original");
        Directory.Move(source, original);
        NtfsJunction.Create(source, target);
        try
        {
            var result = Assert.Single(engine.Run(plan, CleanupMethod.ShredQuick, null, default));
            Assert.Equal(CleanupStatus.Failed, result.Status);
            Assert.Equal("other file", File.ReadAllText(protectedFile));
            Assert.Equal("selected", File.ReadAllText(Path.Combine(original, "document.txt")));
        }
        finally { NtfsJunction.DeleteJunction(source); }
    }

    [Fact]
    public void ShredRejectsHardLinksWithoutOverwritingAnyAlias()
    {
        var file = Path.Combine(tempDir, "original.txt");
        var alias = Path.Combine(tempDir, "alias.txt");
        File.WriteAllText(file, "same physical data");
        Assert.True(CreateHardLinkW(alias, file, 0));
        var engine = new FileCleanupEngine();
        var plan = engine.Plan([alias], null, default);

        var result = Assert.Single(engine.Run(plan, CleanupMethod.ShredQuick, null, default));
        Assert.Equal(CleanupStatus.Failed, result.Status);
        Assert.Equal("same physical data", File.ReadAllText(file));
        Assert.Equal("same physical data", File.ReadAllText(alias));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string path, string existingPath, nint security);

    [Fact]
    public void SpaceBaselineStorePersistsCompressedSnapshotsDedupesAndDeletes()
    {
        var store = new SpaceBaselineStore(Path.Combine(tempDir, "snapshots"));
        var now = DateTimeOffset.Now;
        var root = Path.Combine(tempDir, "scope");
        var snap1 = new SpaceBaselineSnapshot("s1", root, now.AddHours(-2), "auto1", false, false, "目录扫描", false, 500_000_000, 100, 10,
            [new("", 500_000_000), new("Logs", 200_000_000)]);
        var snap2 = new SpaceBaselineSnapshot("s2", root, now.AddHours(-1), "pinned", true, false, "目录扫描", false, 800_000_000, 120, 11,
            [new("", 800_000_000), new("Logs", 500_000_000)]);

        store.Save(snap1, autoCapture: true);
        store.Save(snap2, autoCapture: false);

        var list = store.List(root);
        Assert.Equal(2, list.Count);
        Assert.Equal("s2", list[0].Id);

        var loaded = store.Load(root, "s2");
        Assert.NotNull(loaded);
        Assert.Equal(500_000_000, loaded!.Directories.Single(d => d.RelativePath == "Logs").Bytes);

        Assert.True(store.Delete(root, "s1"));
        Assert.Single(store.List(root));
    }

    [Theory]
    [InlineData("CabinetWClass", "DirectUIHWND", true)]
    [InlineData("CabinetWClass", "SysListView32", true)]
    [InlineData("CabinetWClass", "Edit", false)]
    [InlineData("CabinetWClass", "RichEditD2DPT", false)]
    [InlineData("CabinetWClass", "Windows.UI.Input.InputSite.WindowClass", false)]
    [InlineData("CabinetWClass", "AutoSuggestBox", false)]
    [InlineData("Progman", "SysListView32", true)]
    [InlineData("Progman", "Edit", false)]
    [InlineData("WorkerW", "SysListView32", true)]
    [InlineData("WorkerW", "DirectUIHWND", false)]
    public void GlobalQuickLookFocusGuardBlocksTextInputsAndAllowsFileLists(string rootClass, string focusClass, bool expected)
    {
        Assert.Equal(expected, GlobalQuickLookHook.IsAllowedFileListFocusClass(rootClass, focusClass));
    }
}
