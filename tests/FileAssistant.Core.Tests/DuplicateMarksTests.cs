using FileAssistant.Core.Features.Duplicates;

namespace FileAssistant.Core.Tests;

public class DuplicateMarksTests
{
    [Fact]
    public void StrategiesAndManualEditsSpanAllGroupsAndEnforceOneSurvivor()
    {
        var groups=Enumerable.Range(0,2000).Select(n=>new DuplicateGroup(new[]{
            new DuplicateFile($@"D:\short\{n}",4,4096,default),
            new DuplicateFile($@"D:\longer\path\{n}",4,8192,default) })).ToArray();
        var marks=new DuplicateMarks(groups);
        marks.Apply(KeepRule.ShortestPath,[],default);
        Assert.Equal(2000,marks.Count); Assert.Equal(2000L*8192,marks.Bytes);
        Assert.False(marks.AllCopiesMarked);
        marks.Set(1999,0,true); Assert.True(marks.AllCopiesMarked);
        marks.Set(1999,1,false); marks.Set(1999,1,false);
        Assert.False(marks.AllCopiesMarked); Assert.Equal(2000,marks.Count);
        Assert.Equal(1999L*8192+4096,marks.Bytes);
        Assert.Contains(groups[1999].Files[0].Path,marks.Paths());
        Assert.DoesNotContain(groups[1999].Files[1].Path,marks.Paths());
        Assert.ThrowsAny<OperationCanceledException>(()=>marks.Apply(KeepRule.LatestModified,[],new(true)));
    }
}
