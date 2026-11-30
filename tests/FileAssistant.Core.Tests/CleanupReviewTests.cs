using FileAssistant.Core.Features.Duplicates;

namespace FileAssistant.Core.Tests;

public sealed class CleanupReviewTests
{
    private static DuplicateFile FileAt(string path,long size,long modified=1)=>new(path,size,size,new(default,modified,1,0,1));
    [Fact]
    public void DefaultFilterKeepsBoundaryAndSingleOriginal()
    {
        var a=FileAt(@"D:\成片\old.mp4",102400);var b=FileAt(@"D:\export\new.mp4",102400,2);
        var small=new DuplicateGroup([FileAt("a",102399),FileAt("b",102399)]);
        var group=new DuplicateGroup([a,b]);
        var review=Assert.Single(CleanupReview.Prepare([small,group],false,OriginalRule.Smart,[],default));
        Assert.Equal(b,review.Original);Assert.Equal(102400,review.Bytes);review.Choose(a);Assert.Equal(a,review.Original);
        Assert.Throws<ArgumentException>(()=>review.Choose(small.Files[0]));
        Assert.Equal(2,CleanupReview.Prepare([small,group],true,OriginalRule.Smart,[],default).Length);
    }
    [Fact]
    public void KeepingACopyCanBeCancelledOrTransferred()
    {
        var first = FileAt("a.bin", 102400);
        var second = FileAt("b.bin", 102400);
        var group = new CleanupGroup(new DuplicateGroup([first, second]), OriginalRule.Smart, []);
        group.Choose(first);
        Assert.True(group.KeepsOriginal);
        Assert.Equal(1, group.RemoveCount);

        group.ClearKeeper();
        Assert.False(group.KeepsOriginal);
        Assert.Equal(2, group.RemoveCount);
        Assert.Equal(204800, group.Bytes);

        group.Choose(second);
        Assert.True(group.KeepsOriginal);
        Assert.Same(second, group.Original);
        Assert.Equal(1, group.RemoveCount);
        Assert.Equal(102400, group.Bytes);
    }

    [Fact]
    public void HighestResolutionWinsEvenWhenNewerCopyUsesMoreBytes()
    {
        var a=FileAt("master.jpg",200000);var b=FileAt("export.jpg",700000,3);
        var group=new DuplicateGroup([a,b]){Similarity=96,ImageSizes=new Dictionary<string,(uint,uint)>{{a.Path,(1800,1200)},{b.Path,(900,600)}}};
        var review=Assert.Single(CleanupReview.Prepare([group],false,OriginalRule.Smart,[],default));
        Assert.Equal(a,review.Original);Assert.Equal(700000,review.Bytes);Assert.Equal(CleanupKind.Photos,review.Kind);
        review.Apply(OriginalRule.Latest,[]);Assert.Equal(b,review.Original);Assert.Equal(200000,review.Bytes);
    }

    [Theory]
    [InlineData("clip.MP4", CleanupReview.LargeFileLimit, CleanupKind.Videos)]
    [InlineData("photo.PNG", CleanupReview.LargeFileLimit, CleanupKind.Photos)]
    [InlineData("installer.MSIXBUNDLE", CleanupReview.LargeFileLimit, CleanupKind.Archives)]
    [InlineData("large.bin", CleanupReview.LargeFileLimit, CleanupKind.LargeFiles)]
    [InlineData("document.PDF", CleanupReview.LargeFileLimit, CleanupKind.Documents)]
    [InlineData("audio.FLAC", CleanupReview.LargeFileLimit - 1, CleanupKind.Other)]
    public void DuplicateGroupsUseTheSixOrderedFileCategories(string name, long size, CleanupKind kind)
    {
        var group = new DuplicateGroup([FileAt(Path.Join("a", name), size), FileAt(Path.Join("b", name), size)]);
        var review = new CleanupGroup(group, OriginalRule.Smart, []);
        Assert.Equal(kind, review.Kind);
    }
}
