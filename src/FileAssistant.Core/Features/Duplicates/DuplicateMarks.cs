using System.Collections;

namespace FileAssistant.Core.Features.Duplicates;

public sealed class DuplicateMarks(IReadOnlyList<DuplicateGroup> groups)
{
    private readonly int[] offsets = MakeOffsets(groups);
    private BitArray? bits;
    private static int[] MakeOffsets(IReadOnlyList<DuplicateGroup> items)
    {
        var offsets = new int[items.Count + 1];
        for (int i=0;i<items.Count;i++) offsets[i+1]=checked(offsets[i]+items[i].Files.Count);
        return offsets;
    }
    private readonly int[] counts = new int[groups.Count];
    private int allMarkedGroups;
    public int Count { get; private set; }
    public long Bytes { get; private set; }
    public bool AllCopiesMarked => allMarkedGroups != 0;
    public bool IsMarked(int group, int file) => bits?[offsets[group]+file] == true;

    public void Set(int group, int file, bool value)
    {
        if (IsMarked(group,file)==value) return;
        var items=groups[group].Files;
        bits ??= new BitArray(offsets[^1]);
        if (counts[group]==items.Count) allMarkedGroups--;
        int change=value ? 1 : -1;
        bits[offsets[group]+file]=value;
        counts[group]+=change;
        if (counts[group]==items.Count) allMarkedGroups++;
        Count+=change;
        Bytes+=change*Math.Max(0,items[file].Allocated);
        if (Count==0) bits=null;
    }

    public void Apply(KeepRule rule, IReadOnlyList<string> directories, CancellationToken token)
    {
        for (int g=0;g<groups.Count;g++)
        {
            token.ThrowIfCancellationRequested();
            var group=groups[g];
            var keeper=DuplicateSelection.Keep(group,rule,directories);
            for (int i=0;i<group.Files.Count;i++)
            {
                if ((i & 255)==0) token.ThrowIfCancellationRequested();
                Set(g,i,group.Files[i]!=keeper);
            }
        }
    }

    public IEnumerable<string> Paths()
    {
        for (int g=0;g<groups.Count;g++)
            if (counts[g]>0)
                for (int i=0;i<groups[g].Files.Count;i++)
                    if (IsMarked(g,i)) yield return groups[g].Files[i].Path;
    }
}
