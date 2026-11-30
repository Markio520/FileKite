using FileAssistant.Core.Features.Search;

namespace FileAssistant.Core.Features.Duplicates;

public enum CleanupKind { Videos, Photos, Archives, LargeFiles, Documents, Other }
public enum OriginalRule { Smart, Latest, Earliest, Shortest, DirectoryPriority }

public sealed class CleanupGroup
{
    public DuplicateGroup Group { get; }
    public DuplicateFile Original { get; private set; }
    public bool KeepsOriginal { get; private set; } = true;
    public int RemoveCount => Group.Files.Count - (KeepsOriginal ? 1 : 0);
    public CleanupKind Kind { get; }
    private readonly long total;
    public long Bytes => KeepsOriginal ? total - Math.Max(0, Original.Allocated) : total;
    public CleanupGroup(DuplicateGroup group, OriginalRule rule, IReadOnlyList<string> priorities)
    {
        Group=group;
        Kind=CleanupReview.KindOf(group);
        total=group.Files.Sum(f=>Math.Max(0,f.Allocated));
        Original=group.Files[0];
        Apply(rule,priorities);
    }
    public void Choose(DuplicateFile file)
    {
        if (!Group.Files.Contains(file)) throw new ArgumentException("文件不在此组。",nameof(file));
        Original=file;
        KeepsOriginal = true;
    }
    public void ClearKeeper() => KeepsOriginal = false;

    public void Apply(OriginalRule rule,IReadOnlyList<string> directories)
    {
        KeepsOriginal = true;
        if(rule==OriginalRule.Smart && Group.ImageSizes is { } sizes)
            Original=Group.Files.OrderByDescending(f=>sizes.TryGetValue(f.Path,out var s) ? (long)s.Width*s.Height : 0)
                .ThenByDescending(f=>f.Size).ThenBy(f=>f.Path,StringComparer.Ordinal).First();
        else if(rule==OriginalRule.Smart)
            Original=Group.Files.OrderByDescending(f=>f.Stamp.Modified)
                .ThenByDescending(f=>Path.GetDirectoryName(f.Path)?.Contains("成片",StringComparison.Ordinal)==true)
                .ThenBy(f=>f.Path,StringComparer.Ordinal).First();
        else Original=DuplicateSelection.Keep(Group,rule switch { OriginalRule.Earliest=>KeepRule.EarliestCreated,
            OriginalRule.Shortest=>KeepRule.ShortestPath,OriginalRule.DirectoryPriority=>KeepRule.DirectoryPriority,_=>KeepRule.LatestModified },directories);
    }
}

public static class CleanupReview
{
    public const long SmallLimit=100*1024;
    public const long LargeFileLimit=64L*1024*1024;
    private static HashSet<string> Extensions(SearchKind kind) => SearchRules.Extensions(kind).Split(';').ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Pictures=Extensions(SearchKind.Images), Videos=Extensions(SearchKind.Video),
        Documents=Extensions(SearchKind.Documents), Packages=new(StringComparer.OrdinalIgnoreCase)
        {"zip","7z","rar","tar","gz","bz2","xz","iso","cab","msi","msix","msixbundle","appx","appxbundle","exe","apk","dmg"};
    public static bool IsPhoto(string path)=>Pictures.Contains(Path.GetExtension(path).TrimStart('.'));
    internal static CleanupKind KindOf(DuplicateGroup g)
    {
        var path=g.Files[0].Path;
        var ext=Path.GetExtension(path).TrimStart('.');
        if(g.ImageSizes!=null || IsPhoto(path)) return CleanupKind.Photos;
        if(Videos.Contains(ext)) return CleanupKind.Videos;
        if(Packages.Contains(ext)) return CleanupKind.Archives;
        if(Documents.Contains(ext)) return CleanupKind.Documents;
        return g.Files[0].Size>=LargeFileLimit ? CleanupKind.LargeFiles : CleanupKind.Other;
    }
    public static CleanupGroup[] Prepare(IReadOnlyList<DuplicateGroup> groups,bool small,OriginalRule rule,IReadOnlyList<string> priorities,CancellationToken token)
    {
        var visible=new List<CleanupGroup>(groups.Count);
        foreach(var group in groups)
        {
            token.ThrowIfCancellationRequested();
            var filtered=group;
            if(!small)
            {
                if(group.Files.All(f=>f.Size<SmallLimit)) continue;
                if(group.Files.Any(f=>f.Size<SmallLimit)) filtered=group with {Files=group.Files.Where(f=>f.Size>=SmallLimit).ToArray()};
            }
            if(filtered.Files.Count>=2) visible.Add(new(filtered,rule,priorities));
        }
        return visible.OrderByDescending(g=>g.Bytes).ToArray();
    }
}
