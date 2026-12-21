using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Cleanup;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.Infrastructure.Tests;

public sealed class EmptyItemServiceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("fk-empty-").FullName;
    private readonly EmptyItemService service = new();
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task BottomUpSkipsPlaceholdersAndProtectedSubtrees()
    {
        Directory.CreateDirectory(Path.Combine(root, "one", "two"));
        foreach (var name in new[] { ".git", "node_modules", "Windows", "Program Files", ".venv" })
            Directory.CreateDirectory(Path.Combine(root, "blocked", name, "empty"));
        var keep = Directory.CreateDirectory(Path.Combine(root, "keep")).FullName;
        foreach (var name in new[] { ".gitkeep", "lock", ".lock", "yarn.lock", ".keep", "bad.lnk" })
            File.WriteAllBytes(Path.Combine(keep, name), []);
        var zero = Path.Combine(root, "zero.txt");
        File.WriteAllBytes(zero, []);
        var scan = await service.ScanAsync(root, null, default);
        Assert.Equal(3, scan.Items.Count);
        Assert.Equal(new[] { "two", "one" }, scan.Items.Where(x => x.Kind == EmptyKind.Folder).Select(x => Path.GetFileName(x.Path)));
        Assert.Equal(zero, Assert.Single(scan.Items, x => x.Kind == EmptyKind.ZeroBytes).Path);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ScanAsync(Path.Combine(root, "blocked", ".git"), null, default));
    }

    [Fact]
    public async Task OnlyMissingLocalShortcutAndRecheckRestoredTarget()
    {
        var target = Path.Combine(root, "missing.txt");
        var present = Path.Combine(root, "present.txt");
        File.WriteAllText(present, "ok");
        foreach (var file in new[] { target, present })
        {
            var link = (ShortcutIcons.IShellLinkW)new ShortcutIcons.ShellLink();
            try { link.SetPath(file); ((IPersistFile)link).Save(file + ".lnk", true); }
            finally { Marshal.FinalReleaseComObject(link); }
        }
        var found = Assert.Single((await service.ScanAsync(root, null, default)).Items);
        Assert.Equal(EmptyKind.BrokenShortcut, found.Kind);
        Assert.Equal(target, found.Target);
        File.WriteAllText(target, "fixed");
        Assert.Throws<IOException>(() => EmptyItemService.CheckTarget(root, found, found.Path, new DuplicatePathPolicy([]), false));
    }

    [Fact]
    public void SkipsOfflineAndRemote()
    {
        Assert.False(EmptyItemService.MissingLocalTarget(@"\\not-a-host\share\missing.txt"));
        var unused = "ZYXWVUTSRQPONMLKJIHGFEDCBA".Select(letter => letter + @":\").Except(Environment.GetLogicalDrives()).First();
        Assert.False(EmptyItemService.MissingLocalTarget(unused + "not-mounted"));
    }

    [Fact]
    public async Task ReplacedFileAndNewContentsFailBeforeRecycle()
    {
        var zero = Path.Combine(root, "zero");
        File.WriteAllBytes(zero, []);
        var dir = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        var scan = await service.ScanAsync(root, null, default);
        Assert.Equal(2, scan.Items.Count);
        File.Move(zero, Path.Combine(dir, "moved"));
        File.WriteAllBytes(zero, []);
        foreach (var item in scan.Items)
            Assert.Throws<IOException>(() => EmptyItemService.CheckTarget(root, item, item.Path, new DuplicatePathPolicy([]), true));
    }

    [Fact]
    public async Task Cancellation()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ScanAsync(root, null, new CancellationToken(true)));
    }
}
