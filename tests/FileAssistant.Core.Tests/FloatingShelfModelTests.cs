using FileAssistant.Core.Features.FileInput;
using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.Core.Tests;

public class FloatingShelfModelTests
{
    [Fact]
    public void Clicking_the_only_selection_again_restores_send_all_and_clear_never_targets_late_additions()
    {
        var model = new FloatingShelfModel();
        model.Add(new([Ready(@"C:\a"), Ready(@"C:\b")]));
        HashSet<string> selection = new(StringComparer.OrdinalIgnoreCase);
        FloatingShelfModel.ToggleSelection(selection, @"C:\a", false);
        Assert.Equal(@"C:\a", Assert.Single(FloatingShelfModel.SendPaths(model.Entries, selection)));
        FloatingShelfModel.ToggleSelection(selection, @"C:\A", false);
        Assert.Empty(selection);
        var snapshot = FloatingShelfModel.SendPaths(model.Entries, selection);
        Assert.Equal(2, snapshot.Length);
        Assert.True(model.MatchesClearRequest(snapshot));
        model.Add(new([Ready(@"C:\later")]));
        Assert.False(model.MatchesClearRequest(snapshot));
        Assert.Equal(3, model.Entries.Count);
    }

    [Fact]
    public void SendAllOnlyWhenNothingSelectedEvenWithOffscreenRows()
    {
        var model = new FloatingShelfModel();
        model.Add(new(Enumerable.Range(0, 200).Select(i => Ready($@"C:\item{i}")).ToArray()));
        HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase) { @"C:\ITEM199", @"C:\item0" };
        Assert.Equal([@"C:\item0", @"C:\item199"], FloatingShelfModel.SendPaths(model.Entries, selected));
        Assert.Equal(200, FloatingShelfModel.SendPaths(model.Entries, new HashSet<string>()).Length);
        Assert.Empty(FloatingShelfModel.SendPaths(model.Entries, new HashSet<string> { "missing" }));
    }

    [Fact]
    public void AddsUniqueReferencesAndReportsEveryOtherInput()
    {
        var model = new FloatingShelfModel();
        model.Add(new([Ready(@"C:\Pictures\one.png")]));
        var report = model.Add(new([
            Ready(@"c:\PICTURES\ONE.PNG"), Ready(@"C:\Other\one.png"), Ready(@"C:\Pictures", folder: true),
            new(@"C:\Pictures", FileImportStatus.Duplicate, ""), new(@"C:\missing", FileImportStatus.Unavailable, ""),
            new("https://example.test/image", FileImportStatus.Unsupported, "")]));

        Assert.Equal(new(2, 2, 1, 1, 0), report);
        Assert.Equal(3, model.Entries.Count);
        Assert.True(model.Entries[2].IsFolder);
        Assert.Null(model.Entries[2].Size);
    }

    [Fact]
    public void CapacityAndMirroredPathsAreReportedWithoutEvictingReferences()
    {
        var model = new FloatingShelfModel();
        var ready = Enumerable.Range(0, FloatingShelfModel.Capacity + 3).Select(i => Ready($@"C:\item{i}")).ToArray();
        var mirrored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"c:\ITEM0" };
        Assert.Equal(new(FloatingShelfModel.Capacity, 1, 0, 0, 2), model.Add(new(ready), mirrored));
        Assert.Equal(1, model.MergeStaging([new(@"C:\staged", false, 10, FloatingShelfEntryState.Available)]));
        Assert.Equal(1, model.Remove([@"c:\ITEM1"]));
        Assert.Equal(0, model.MergeStaging([new(@"C:\staged", false, 10, FloatingShelfEntryState.Available)]));
    }

    [Fact]
    public void RevalidationKeepsMovedAndUnreadableReferencesAndCanRecoverThem()
    {
        const string moved = @"C:\one.png", denied = @"C:\two.png";
        var model = new FloatingShelfModel();
        model.Add(new([Ready(moved), Ready(denied)]));
        var scope = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { moved, denied };
        Assert.True(model.Refresh(new([
            new(moved, FileImportStatus.Unavailable, "missing"), new(denied, FileImportStatus.Unavailable, "denied")
        ]), item => item.Reason == "missing", scope));
        Assert.Equal(FloatingShelfEntryState.Moved, model.Entries[0].State);
        Assert.Equal(FloatingShelfEntryState.Unavailable, model.Entries[1].State);
        Assert.Equal(5, model.Entries[0].Size);
        Assert.True(model.Refresh(new([Ready(moved)]), _ => false, new HashSet<string> { moved }));
        Assert.Equal(FloatingShelfEntryState.Available, model.Entries[0].State);
        Assert.Equal(FloatingShelfEntryState.Unavailable, model.Entries[1].State);
        Assert.False(model.Refresh(new([Ready(moved)]), _ => false, new HashSet<string> { moved }));
    }

    [Theory]
    [InlineData(true, false, false, 0, 7999, FloatingShelfIdleAction.None)]
    [InlineData(true, false, false, 0, 8000, FloatingShelfIdleAction.Destroy)]
    [InlineData(true, false, false, 2, 59999, FloatingShelfIdleAction.None)]
    [InlineData(true, false, false, 2, 60000, FloatingShelfIdleAction.Collapse)]
    [InlineData(false, false, false, 0, 8000, FloatingShelfIdleAction.None)]
    [InlineData(false, false, false, 2, 60000, FloatingShelfIdleAction.None)]
    [InlineData(true, true, false, 0, 8000, FloatingShelfIdleAction.None)]
    [InlineData(true, true, false, 2, 60000, FloatingShelfIdleAction.None)]
    [InlineData(true, false, true, 0, 8000, FloatingShelfIdleAction.Destroy)]
    [InlineData(true, false, true, 2, 60000, FloatingShelfIdleAction.None)]
    public void TimeoutsRespectContentInteractionPinAndExplicitAutoClose(bool enabled, bool interacting, bool pinned, int count,
        int milliseconds, FloatingShelfIdleAction expected) =>
        Assert.Equal(expected, FloatingShelfLifetime.Evaluate(enabled, interacting, pinned, count,
            TimeSpan.FromMilliseconds(milliseconds), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(60)));

    private static FileImportItem Ready(string path, bool folder = false) =>
        new(path, FileImportStatus.Ready, "", new SearchFile(path, folder, folder ? null : 5, null));
}
