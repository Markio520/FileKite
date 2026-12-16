using FileAssistant.App.Features.Duplicates;
using FileAssistant.Core.Features.Duplicates;

namespace FileAssistant.App.Tests;

public sealed class DuplicateScopeTests
{
    private static CleanupGroup Group(long size, int number = 0) => new(new DuplicateGroup([
        new($@"D:\demo\a{number}.txt", size, size, default),
        new($@"D:\demo\b{number}.txt", size, size, default)
    ]), OriginalRule.Smart, []);

    [Fact]
    public void Editing_reference_as_folder_exits_reference_mode()
    {
        Assert.True(DuplicateScope.MatchesReference(@"D:\TEST\a.txt", " \"d:\\test\\a.txt\" "));
        Assert.False(DuplicateScope.MatchesReference(@"D:\TEST\a.txt", @"D:\TEST"));
        Assert.False(DuplicateScope.MatchesReference(@"D:\TEST\a.txt", ""));
    }

    [Fact]
    public void Small_filter_reuses_existing_groups_and_preserves_manual_keeper_decisions()
    {
        var small = Group(CleanupReview.SmallLimit - 1);
        var large = Group(CleanupReview.SmallLimit);
        CleanupGroup[] groups = [small, large];
        small.ClearKeeper();
        Assert.Same(large, Assert.Single(DuplicateScope.Visible(groups, false)));
        Assert.Same(groups, DuplicateScope.Visible(groups, true));
        Assert.Equal(1, DuplicateScope.WholeGroupCount(groups));
        Assert.Equal(0, DuplicateScope.WholeGroupCount(DuplicateScope.Visible(groups, false)));
    }

    [Fact]
    public void Keeper_selection_does_not_allow_partial_recycling_or_expand_to_other_groups()
    {
        Assert.True(DuplicateScope.BlocksSelection(1, 3, true));
        Assert.True(DuplicateScope.BlocksSelection(2, 3, true));
        Assert.False(DuplicateScope.BlocksSelection(3, 3, true));
        Assert.False(DuplicateScope.BlocksSelection(1, 3, false));
    }

    [Fact]
    public void Remaining_group_is_located_by_identity_after_sorting_across_a_page_boundary()
    {
        var survivor = Group(10);
        var sorted = Enumerable.Range(1, 60).Select(i => Group(100, i)).Append(survivor).ToArray();
        Assert.Equal(1, DuplicateScope.PageOf(sorted, survivor, 60));
        Assert.Equal(-1, DuplicateScope.PageOf(sorted[..60], survivor, 60));
    }
}
