using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class WaveOneRulesTests
{
    [Fact]
    public void LegacyDefaultHotkeysMigrateTogetherButCustomAssignmentsSurvive()
    {
        var old = AppPreferences.Parse("""{"Shortcuts":{"ToggleWindow":"Alt+Space","GlobalSearch":"Ctrl+Shift+F"}}""");
        Assert.Equal("Alt+Space", old.Shortcuts.GlobalSearch);
        Assert.Equal("Ctrl+Shift+F", old.Shortcuts.ToggleWindow);
        var custom = AppPreferences.Parse("""{"Shortcuts":{"ToggleWindow":"Alt+Space","GlobalSearch":"Ctrl+Alt+K"}}""");
        Assert.Equal("Ctrl+Alt+K", custom.Shortcuts.GlobalSearch);
        Assert.Equal("Alt+Space", custom.Shortcuts.ToggleWindow);
        var configured = AppPreferences.Parse("""{"LauncherDefault":"Folders","Shortcuts":{"ToggleWindow":"Alt+Space","GlobalSearch":"Ctrl+Shift+F"}}""");
        Assert.Equal("Alt+Space", configured.Shortcuts.ToggleWindow);
        Assert.Equal(LauncherFilter.Folders, configured.LauncherDefault);
        Assert.False(configured.ExplorerMenu);
    }

    [Fact]
    public void StandaloneDuplicateFinderCanBeRestoredAtStartup()
    {
        var settings = AppPreferences.Parse("""{"StartupModule":"duplicates","LastModule":"duplicates"}""");
        Assert.Equal("duplicates", settings.StartupModule);
        Assert.Equal("duplicates", settings.LastModule);
    }

    [Fact]
    public void ExecutablesAndMediaUseIndexFilters()
    {
        var apps = SearchRules.Compile(LauncherCatalog.Request(LauncherFilter.Applications, ""));
        foreach (string extension in new[] { "exe", "LNK", "bat", "cmd", "msi" })
            Assert.True(apps.Matches(new(@"D:\same." + extension, false, 1, null)));
        Assert.False(apps.Matches(new(@"D:\book.pdf", false, 1, null)));
        var media = SearchRules.Compile(LauncherCatalog.Request(LauncherFilter.Media, ""));
        Assert.True(media.Matches(new(@"D:\song.mp3", false, 1, null)));
        Assert.True(media.Matches(new(@"D:\movie.mp4", false, 1, null)));
    }

    [Fact]
    public void ExactPinnedPathAndParameterizedShortcutsSurviveMergingAndRecencyDecays()
    {
        var now = DateTimeOffset.UtcNow;
        LauncherItem App(string path, string? target = null, string args = "") => new(new(path, false, null, null), target, args);
        var direct = App(@"D:\A\tool.exe");
        var link = App(@"D:\Start\tool.lnk", direct.Path);
        var profile = App(@"D:\Start\profile.lnk", direct.Path, "--profile 2");
        var second = App(@"D:\B\tool.exe");
        var stale = App(@"D:\old.exe");
        LauncherUse[] history = [new(direct.Path, 1, now, true), new(second.Path, 2, now), new(stale.Path, 50, now.AddYears(-1))];
        var rows = LauncherCatalog.Rank([second, link, direct, stale, profile], history, now, "");
        Assert.Equal(new[] { direct, second, stale, profile }, rows);
        Assert.False(LauncherCatalog.Change(history, direct.Path, true, now).Single(x => x.Path == direct.Path).Pinned);
        Assert.Equal(2, LauncherCatalog.Change(history, direct.Path, false, now).Single(x => x.Path == direct.Path).Count);
    }

    [Fact]
    public void LongPathsKeepTheDistinguishingDirectoryVisible()
    {
        var prefix = @"C:\long workspace directory\another shared directory\";
        var results = new[] { "alpha", "beta" }.Select(p => new LauncherItem(new(prefix + p + @"\build\bin\tool.exe", false, null, null))).ToArray();
        var labels = LauncherCatalog.ParentLabels(results);
        Assert.Contains("alpha", labels[0]); Assert.Contains("beta", labels[1]);
        Assert.All(labels, p => Assert.EndsWith("bin", p));
    }

    [Fact]
    public void AllKeepRulesUseStableTieBreakAndDirectoryBoundaries()
    {
        DuplicateFile F(string p, long modified, int day) => new(p, 8, 4096, new(default, modified, 0, 0, 1), new(2026, 1, day));
        var files = new[] { F(@"D:\a", 2, 3), F(@"D:\work\preferred.txt", 1, 2), F(@"D:\work-copy\b", 3, 1) };
        var group = new DuplicateGroup(files);
        Assert.Equal(files[2], DuplicateSelection.Keep(group, KeepRule.LatestModified, []));
        Assert.Equal(files[2], DuplicateSelection.Keep(group, KeepRule.EarliestCreated, []));
        Assert.Equal(files[0], DuplicateSelection.Keep(group, KeepRule.ShortestPath, []));
        Assert.Equal(files[1], DuplicateSelection.Keep(group, KeepRule.DirectoryPriority, [@"d:\WORK", @"D:\"]));
        Assert.Equal(8192, group.Reclaimable);
    }

    [Fact]
    public void ExplorerArgumentsAreLiteralAndValidateVerbsAndDriveRoots()
    {
        string file = @"D:\测试 & 资料\a (1).txt";
        var parsed = ExplorerActivation.Parse(["--filekite", "stage", file, file.ToUpperInvariant(), "relative"])!;
        Assert.Equal(ExplorerAction.Stage, parsed.Action);
        Assert.Equal(file, Assert.Single(parsed.Paths));
        Assert.Equal(@"D:\", Assert.Single(ExplorerActivation.Parse(["--filekite","analyze", @"D:\\."])!.Paths));
        Assert.Null(ExplorerActivation.Parse(["--filekite", "erase", file]));
        Assert.Null(ExplorerActivation.Parse(["--filekite", "convert"]));
        Assert.Equal(ExplorerAction.Default, ExplorerActivation.Parse([file])!.Action);
    }
}
