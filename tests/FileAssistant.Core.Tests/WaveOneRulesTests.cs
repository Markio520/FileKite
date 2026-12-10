using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;

namespace FileAssistant.Core.Tests;

public sealed class WaveOneRulesTests
{
    [Theory]
    [InlineData(ExplorerMenuItems.None)]
    [InlineData(ExplorerMenuItems.Stage | ExplorerMenuItems.Search | ExplorerMenuItems.Unlock)]
    [InlineData(ExplorerMenuItems.All)]
    public void ExplorerItemSelectionSurvivesSavingAndReopening(ExplorerMenuItems selection)
    {
        var legacy = AppPreferences.Parse("""{"ExplorerMenu":true}""");
        Assert.Equal(ExplorerMenuItems.All, legacy.ExplorerItems);
        var saved = System.Text.Json.JsonSerializer.Serialize(legacy with { ExplorerItems = selection }, AppPreferences.JsonOptions);
        Assert.Equal(selection, AppPreferences.Parse(saved).ExplorerItems);
    }

    [Theory]
    [InlineData("\"Stage, PasteFile, Unlock\"", ExplorerMenuItems.Stage | ExplorerMenuItems.Unlock)]
    [InlineData("\"PasteFile\"", ExplorerMenuItems.None)]
    [InlineData("768", ExplorerMenuItems.Unlock)]
    [InlineData("1023", ExplorerMenuItems.All)]
    public void OldSettingsDropRetiredShortcutsAndKeepTheRemainingMenuAndWheelActions(string menuItems, ExplorerMenuItems expected)
    {
        var old = AppPreferences.Parse($$"""
            {
                "ExplorerMenu": true, "ExplorerItems": {{menuItems}},
                "ClipboardPasteToFile": true, "ClipboardPasteSilent": true,
                "DialogQuickSwitch": true, "DialogQuickSwitchHotkey": "Ctrl+G",
                "Wheel": { "ActivePage": 1, "Pages": [
                    { "Slots": [{ "Id": "fk-stage" }] },
                    { "Slots": [{ "Id": "fk-pastefile", "Label": "Paste as file" }, { "Id": "fk-rename" }, { "Id": "sys-clip" }] }
                ] }
            }
            """);

        Assert.True(old.ExplorerMenu);
        Assert.Equal(expected, old.ExplorerItems);
        Assert.Equal(1, old.Wheel.ActivePage);
        Assert.Equal("fk-stage", old.Wheel.Pages[0].Slots[0]?.Id);
        Assert.Null(old.Wheel.Pages[1].Slots[0]);
        Assert.Equal("fk-rename", old.Wheel.Pages[1].Slots[1]?.Id);
        Assert.Equal("sys-clip", old.Wheel.Pages[1].Slots[2]?.Id);
        Assert.DoesNotContain(WheelCatalog.BuiltIns, action => action.Id == "fk-pastefile");
        var saved = System.Text.Json.JsonSerializer.Serialize(old, AppPreferences.JsonOptions);
        Assert.DoesNotContain("ClipboardPaste", saved);
        Assert.DoesNotContain("DialogQuickSwitch", saved);
        Assert.DoesNotContain("PasteFile", saved);
        Assert.DoesNotContain("fk-pastefile", saved);
        Assert.Equal(expected, AppPreferences.Parse(saved).ExplorerItems);
        Assert.Null(ExplorerActivation.Parse(["--filekite", "pastefile", @"D:\Inbox"]));
    }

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
        Assert.Equal(ExplorerMenuItems.All, configured.ExplorerItems);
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
    public void ReorderPinnedMovesPreferredAppToSlotOneWithoutDroppingRecentHistory()
    {
        var now = DateTimeOffset.UtcNow;
        LauncherUse[] history =
        [
            new(@"C:\Apps\a.exe", 5, now, true),
            new(@"C:\Apps\b.exe", 3, now, true),
            new(@"C:\Apps\c.exe", 1, now, true),
            new(@"D:\Docs\report.pdf", 2, now, false)
        ];
        var reordered = LauncherCatalog.ReorderPinned(history, [@"C:\Apps\c.exe", @"C:\Apps\a.exe", @"C:\Apps\b.exe"]);
        Assert.Equal(new[] { @"C:\Apps\c.exe", @"C:\Apps\a.exe", @"C:\Apps\b.exe", @"D:\Docs\report.pdf" },
            reordered.Select(x => x.Path).ToArray());
        Assert.Equal(new[] { true, true, true, false }, reordered.Select(x => x.Pinned).ToArray());
    }

    [Fact]
    public void QuickInputEvaluatesArithmeticExpressionsAndSkipsIsoDatesAndInvalidMath()
    {
        var mult = LauncherQuickInput.TryEvaluate("1920*1080");
        Assert.NotNull(mult);
        Assert.Equal(LauncherQuickKind.Calculator, mult.Kind);
        Assert.Equal("2073600", mult.Value);

        Assert.Equal("90", LauncherQuickInput.TryEvaluate("(10 + 20) * 3")?.Value);
        Assert.Equal("0.3", LauncherQuickInput.TryEvaluate("0.1 + 0.2")?.Value);
        Assert.Equal("7", LauncherQuickInput.TryEvaluate("-5 + 12")?.Value);
        Assert.Equal("1024", LauncherQuickInput.TryEvaluate("2^10")?.Value);
        Assert.Equal("25", LauncherQuickInput.TryEvaluate("= 100 ÷ 4")?.Value);

        Assert.Null(LauncherQuickInput.TryEvaluate("10 / 0"));
        Assert.Null(LauncherQuickInput.TryEvaluate("2026-12-02"));
        Assert.Null(LauncherQuickInput.TryEvaluate("12345"));
        Assert.Null(LauncherQuickInput.TryEvaluate("hello + world"));
    }

    [Fact]
    public void QuickInputResolvesExistingDirectoriesFilesAndEnvironmentPaths()
    {
        var temp = Path.GetTempPath().TrimEnd('\\');
        var folder = LauncherQuickInput.TryEvaluate(temp);
        Assert.NotNull(folder);
        Assert.Equal(LauncherQuickKind.QuickPath, folder.Kind);
        Assert.True(folder.IsFolder);

        var envFolder = LauncherQuickInput.TryEvaluate("%TEMP%");
        Assert.NotNull(envFolder);
        Assert.Equal(LauncherQuickKind.QuickPath, envFolder.Kind);
        Assert.True(envFolder.IsFolder);

        var quoted = LauncherQuickInput.TryEvaluate($"\"{temp}\"");
        Assert.NotNull(quoted);
        Assert.Equal(LauncherQuickKind.QuickPath, quoted.Kind);

        Assert.Null(LauncherQuickInput.TryEvaluate(@"Z:\definitely-does-not-exist-987654321"));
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
