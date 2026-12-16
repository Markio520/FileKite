using System.Diagnostics;
using System.Runtime.InteropServices;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;
using ImageMagick;
using ImageMagick.Drawing;
using Microsoft.Win32;

namespace FileAssistant.Infrastructure.Tests;

public sealed class WaveOneIntegrationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("FileKite-Wave1-").FullName;
    private DuplicateFile Candidate(string path)
    {
        var entry = IndexEntryReader.Read(path)!.Value;
        return new(path, entry.LogicalBytes, entry.AllocatedBytes, entry.Stamp);
    }

    [Fact]
    public async Task StreamingFullHashRejectsMiddleCollisionAndKeepsEmptyCopies()
    {
        var b = new byte[256 * 1024]; new Random(17).NextBytes(b);
        string Save(string name, byte[] bytes) { var path = Path.Join(root, name); File.WriteAllBytes(path, bytes); return path; }
        var a = Save("a", b); var copy = Save("copy", b);
        b[b.Length / 3] ^= 255; Save("collision", b);
        b[0] ^= 255; Save("different-head", b);
        Save("zero-a", []); Save("zero-b", []); Save("singleton", [1]);
        var indexed = Directory.GetFiles(root).Select(Candidate).ToArray();
        var report = await new DuplicateScanner().ScanAsync(indexed, DuplicateMode.Exact, 90, null, null, default);
        Assert.Equal(2, report.Groups.Count);
        Assert.Contains(report.Groups, g => g.Files.Select(f => f.Path).SequenceEqual(new[] { a, copy }));
        Assert.Equal(4, report.PartialReads); Assert.Equal(5, report.FullReads);
        var single = await new DuplicateScanner().ScanAsync(indexed, DuplicateMode.Exact, 90, a, null, default);
        Assert.Equal(2, Assert.Single(single.Groups).Files.Count);
        var group = single.Groups[0];
        Assert.Throws<InvalidOperationException>(() => { _ = DuplicateRecycler.RecycleAsync([group], [a, copy], 0, default); });
        File.WriteAllText(a, "changed keeper");
        var result = await DuplicateRecycler.RecycleAsync([group], [copy], 0, default);
        Assert.Empty(result.Removed); Assert.NotEmpty(result.Errors); Assert.True(File.Exists(copy));
    }

    [Fact]
    public async Task ExplicitWholeGroupRecycleLeavesEveryFileWhenAProtectedMemberIsFound()
    {
        var user = Path.Join(root, "copy.bin");
        File.WriteAllText(user, "same");
        var managed = Directory.CreateDirectory(Path.Join(root, "node_modules")).FullName;
        var installed = Path.Join(managed, "copy.bin");
        File.WriteAllText(installed, "same");
        var result = await DuplicateRecycler.RecycleWholeGroupsAsync([new([Candidate(user), Candidate(installed)])], 0, default);
        Assert.Empty(result.Removed);
        Assert.Single(result.Errors);
        Assert.True(File.Exists(user));
        Assert.True(File.Exists(installed));
    }

    [Fact]
    public async Task SimilarImagesSpanFormatsIgnoreCorruptFilesAndAllowCancellation()
    {
        using var image = new MagickImage(MagickColors.Navy, 120, 96);
        new Drawables().FillColor(MagickColors.Gold).Circle(40, 40, 62, 56).Draw(image);
        image.Write(Path.Join(root, "one.png"));
        image.Resize(240,192); image.Quality = 82; image.Write(Path.Join(root, "two.jpg"));
        using var other = new MagickImage(MagickColors.Red, 40, 40); other.Write(Path.Join(root, "red.png"));
        File.WriteAllText(Path.Join(root, "bad.jpg"), "abc");
        var inputs = Directory.GetFiles(root).Select(Candidate).ToArray();
        var report = await new DuplicateScanner().ScanAsync(inputs, DuplicateMode.SimilarImages, 85, null, null, default);
        Assert.Equal(2, Assert.Single(report.Groups).Files.Count); Assert.Equal(1, report.Skipped);
        var strict = await new DuplicateScanner().ScanAsync(inputs, DuplicateMode.SimilarImages, 100, null, null, default);
        Assert.Empty(strict.Groups);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DuplicateScanner().ScanAsync(inputs,
            DuplicateMode.SimilarImages, 85, null, new InlineProgress(_ => cancel.Cancel()), cancel.Token));
    }

    [Fact]
    public async Task SimilarImagesSkipRejectedSvgAndKeepOtherResults()
    {
        const string vector = """<svg xmlns="http://www.w3.org/2000/svg" width="200" height="180"><rect width="110" height="80" fill="orange"/></svg>""";
        var first = Path.Join(root, "c-valid.svg");
        var second = Path.Join(root, "d-valid.svg");
        File.WriteAllText(Path.Join(root, "a-doctype.svg"), "<!DOCTYPE svg>" + vector);
        File.WriteAllText(Path.Join(root, "b-malformed.svg"), "<svg");
        File.WriteAllText(first, vector);
        File.WriteAllText(second, vector);

        var inputs = Directory.GetFiles(root).Select(Candidate).ToArray();
        var result = await new DuplicateScanner().ScanAsync(inputs, DuplicateMode.SimilarImages, 88, null, null, default);

        Assert.Equal(4, result.Candidates);
        Assert.Equal(2, result.Skipped);
        var group = Assert.Single(result.Groups);
        Assert.Equal([first, second], group.Files.Select(file => file.Path));
        Assert.Equal((200u, 180u), group.ImageSizes![first]);
    }

    [Fact]
    public async Task SimilarImageCacheRechecksTheLiveRevisionAndCanBeReleased()
    {
        var first = Path.Join(root, "a.bmp");
        var second = Path.Join(root, "b.bmp");
        Save(first, MagickColors.Navy);
        File.Copy(first, second);
        var inputs = new[] { Candidate(first), Candidate(second) };
        var scanner = new DuplicateScanner();
        var initial = await scanner.ScanAsync(inputs, DuplicateMode.SimilarImages, 88, null, null, default);
        Assert.Equal(2, initial.FullReads);
        Assert.Single(initial.Groups);

        var cached = await scanner.ScanAsync(inputs, DuplicateMode.SimilarImages, 92, null, null, default);
        bool canReuse = DuplicateScanner.LocalNtfsRoot(first) is not null && inputs.All(file => file.Stamp.Changed > 0);
        Assert.Equal(canReuse ? 2 : 0, cached.CacheHits);
        Assert.Single(cached.Groups);

        var originalTime = File.GetLastWriteTimeUtc(second);
        Save(second, MagickColors.Gold);
        File.SetLastWriteTimeUtc(second, originalTime);
        Assert.Equal(inputs[1].Size, new FileInfo(second).Length);
        var changed = await scanner.ScanAsync(inputs, DuplicateMode.SimilarImages, 88, null, null, default);
        Assert.Equal(canReuse ? 1 : 0, changed.CacheHits);
        Assert.Empty(changed.Groups);

        scanner.TrimDriveCache();
        var released = await scanner.ScanAsync(inputs, DuplicateMode.SimilarImages, 88, null, null, default);
        Assert.Equal(0, released.CacheHits);

        static void Save(string path, MagickColor color)
        {
            using var image = new MagickImage(color, 80, 64) { ColorType = ColorType.TrueColor };
            image.Write(path, MagickFormat.Bmp3);
        }
    }

    [Fact]
    public void LauncherResolvesARealShellShortcutAndDecodesItsIcon()
    {
        var target = Path.Join(Environment.SystemDirectory, "cmd.exe");
        var path = Path.Join(root, "带参数的工具.lnk");
        var link = (ShortcutIcons.IShellLinkW)new ShortcutIcons.ShellLink();
        try
        {
            link.SetPath(target);
            link.SetArguments("/d");
            link.SetWorkingDirectory(root);
            link.SetIconLocation(Path.Join(Environment.SystemDirectory, "shell32.dll"), 3);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
        var resolved = LauncherShortcuts.Read(new(path, false, null, null));
        Assert.Equal(target, resolved.Target, ignoreCase: true);
        Assert.Equal("/d", resolved.Arguments);
        var icon = Assert.IsType<ShellFileIcon.Pixels>(ShellFileIcon.Read(path));
        Assert.Equal(icon.Width * icon.Height * 4, icon.Bgra.Length);
        Assert.Contains(icon.Bgra, value => value != 0);
    }

    [Fact]
    public async Task SimilarVideoRequiresAnExplicitProvider()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => new DuplicateScanner().ScanAsync(
            [], DuplicateMode.SimilarVideos, 90, null, null, default));
        var result = await new DuplicateScanner(new VideoProbe()).ScanAsync([], DuplicateMode.SimilarVideos, 90, null, null, default);
        Assert.Equal(TimeSpan.FromMilliseconds(7), result.Elapsed);
    }

    private sealed class VideoProbe : ISimilarVideoScanner
    {
        public Task<DuplicateReport> ScanAsync(IReadOnlyList<DuplicateFile> candidates, int similarity,
            IProgress<DuplicateProgress>? progress, CancellationToken token)
        {
            Assert.Equal(90, similarity);
            return Task.FromResult(new DuplicateReport([], candidates.Count, 0, 0, 0, TimeSpan.FromMilliseconds(7)));
        }
    }

    [Fact]
    public void ClearingAllVerbsRemovesTheIsolatedMenuAndPreservesNeighborKeys()
    {
        var key = ExplorerMenuRegistration.IsolatedKey(root);
        var exe = Path.Combine(root, "FileKite.exe");
        try
        {
            ExplorerMenuRegistration.Apply(true, exe, root);
            using (var other = Registry.CurrentUser.CreateSubKey(key + @"\Directory\shell\OtherTool")) other.SetValue("label", "keep");
            ExplorerMenuRegistration.Apply(true, exe, root, ExplorerMenuItems.None);
            ExplorerMenuRegistration.Apply(false, exe, root);
            using var hive = Registry.CurrentUser.OpenSubKey(key)!;
            Assert.Equal(["Directory"], hive.GetSubKeyNames());
            using var shell = hive.OpenSubKey(@"Directory\shell")!;
            Assert.Equal(["OtherTool"], shell.GetSubKeyNames());
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }

    [Fact]
    public void CascadeHasContextSpecificQuotedVerbsAndUninstallsToIdenticalKeyTree()
    {
        string sandbox = ExplorerMenuRegistration.IsolatedKey(root);
        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(sandbox);
            using (var other = classes.CreateSubKey(@"*\shell\OtherApp")) other.SetValue("label", "keep");
            foreach (var menu in new[] { "Directory", "Background" })
                using (var legacy = classes.CreateSubKey($@"FileKite.Menu.{menu}\shell\03-pastefile\command"))
                    legacy.SetValue("", "previous menu command");
            string executable = @"D:\Program Files\纸鸢\FileAssistant.App.exe";
            ExplorerMenuRegistration.Install(classes, executable);
            ExplorerMenuRegistration.Install(classes, executable);
            foreach (var (target, groups) in new[] { ("*", "stage,rename,convert,organize|unlock"), ("Directory", "stage,search,rename,organize|analyze,duplicates|unlock"),
                (@"Directory\Background", "stage,search,create|analyze,duplicates"), ("Drive", "search|analyze,duplicates") })
            {
                using var parent = classes.OpenSubKey(target + @"\shell\FileKite")!;
                Assert.Equal("纸鸢 · FileKite", parent.GetValue("MUIVerb"));
                using var verbs = classes.OpenSubKey(parent.GetValue("ExtendedSubCommandsKey") + @"\shell")!;
                var ordered = verbs.GetSubKeyNames().Order().ToArray();
                Assert.Equal(groups.Split(',', '|'), ordered.Select(k => k[3..]));
                var separators = groups.Split('|').SkipLast(1).Select(g => g.Split(',')[^1]).ToHashSet();
                foreach (string key in ordered)
                {
                    string action = key[3..];
                    using var verb = verbs.OpenSubKey(key)!;
                    Assert.Equal(separators.Contains(action) ? 0x40 : 0, (int)verb.GetValue("CommandFlags", 0)!);
                    using var command = verb.OpenSubKey("command")!;
                    var expanded = ((string)command.GetValue("")!).Replace("%1", root).Replace("%V", root);
                    string[] argv = SplitCommand(expanded);
                    Assert.Equal(executable, argv[0]);
                    Assert.Equal(action, ExplorerActivation.Parse(argv[1..])!.Action.ToString().ToLowerInvariant());
                    Assert.Equal(root, Assert.Single(ExplorerActivation.Parse(argv[1..])!.Paths));
                }
            }
            ExplorerMenuRegistration.Install(classes, executable, ExplorerMenuItems.Search, (_, en) => en);
            using (var menu = classes.OpenSubKey(@"Drive\shell\FileKite")!)
                Assert.Equal("FileKite", menu.GetValue("MUIVerb"));
            using (var verb = classes.OpenSubKey(@"FileKite.Menu.Drive\shell\00-search")!)
                Assert.Equal("Search here", verb.GetValue("MUIVerb"));
            ExplorerMenuRegistration.Install(classes, executable, ExplorerMenuItems.Search | ExplorerMenuItems.Unlock);
            using (var file = classes.OpenSubKey(@"FileKite.Menu.File\shell")!)
                Assert.Equal(["00-unlock"], file.GetSubKeyNames());
            using (var directory = classes.OpenSubKey(@"FileKite.Menu.Directory\shell\00-search")!)
                Assert.Equal(0x40, directory.GetValue("CommandFlags"));
            ExplorerMenuRegistration.Install(classes, executable, ExplorerMenuItems.Unlock);
            Assert.Null(classes.OpenSubKey(@"Drive\shell\FileKite"));
            ExplorerMenuRegistration.Install(classes, executable, ExplorerMenuItems.None);
            Assert.Equal(["*"], classes.GetSubKeyNames());
            ExplorerMenuRegistration.Remove(classes); ExplorerMenuRegistration.Remove(classes);
            Assert.Equal(["*"], classes.GetSubKeyNames());
            using var shell = classes.OpenSubKey(@"*\shell")!;
            Assert.Equal(["OtherApp"], shell.GetSubKeyNames());
            using var neighbor = shell.OpenSubKey("OtherApp")!;
            Assert.Equal("keep", neighbor.GetValue("label"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(sandbox, false); }
    }

    [Fact]
    public async Task ConcurrentSingleInstanceMessagesAggregatePerVerbWithoutLosingPaths()
    {
        var pipe = new InstanceActivation("FileKite-Wave1-" + Guid.NewGuid().ToString("N"));
        var queue = new ExplorerActivationQueue();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var results = new List<ExplorerActivation>();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listening = pipe.ListenAsync(queue.Post, error => received.TrySetException(error), stop.Token);
        var consuming = queue.RunAsync(request =>
        {
            results.Add(request); if (results.Count == 2) received.TrySetResult(); return Task.CompletedTask;
        }, stop.Token);
        try
        {
            var paths = Enumerable.Range(0, 12).Select(i => Path.Join(root, $"图 {i}.png")).ToArray();
            await Task.WhenAll(paths.Append(paths[0]).Select(p => pipe.SendAsync(["--filekite","stage",p], stop.Token))
                .Append(pipe.SendAsync(["--filekite","rename",paths[0]], stop.Token)));
            await received.Task.WaitAsync(stop.Token);
            Assert.Equal(paths.Order(), results.Single(r => r.Action == ExplorerAction.Stage).Paths.Order());
            Assert.Single(results.Single(r => r.Action == ExplorerAction.Rename).Paths);
        }
        finally { stop.Cancel(); await Task.WhenAll(listening, consuming); }
    }

    private sealed class InlineProgress(Action<DuplicateProgress> report) : IProgress<DuplicateProgress>
    { public void Report(DuplicateProgress value) => report(value); }

    private static string[] SplitCommand(string command)
    {
        nint pointer = CommandLineToArgvW(command, out int count);
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(pointer); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint memory);
    public void Dispose() => Directory.Delete(root, true);
}
