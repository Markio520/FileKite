namespace FileAssistant.Core.Features.Search;

public enum SearchScope { Everything, Folder, Batch }
public enum SearchKind { All, Images, Documents, Archives, Video, Audio, Folders, Files, Executables, Applications, Media }
public enum SearchSort { Name, Path, Size, Modified }

public readonly record struct SearchDirectoryUsage(long? Bytes, bool Partial = false, bool Volume = false);

public sealed record SearchFile(string FullPath, bool IsFolder, long? Size, DateTimeOffset? Modified)
{
    public bool IsReparsePoint { get; init; }
    public bool IsHiddenOrSystem { get; init; }
    public SearchDirectoryUsage? DirectoryUsage { get; init; }
    public static SearchFile FromAttributes(string path, FileAttributes attributes, long? size, DateTimeOffset? modified)
    {
        bool folder = (attributes & FileAttributes.Directory) != 0;
        return new(path, folder, folder ? null : size, modified)
        {
            IsHiddenOrSystem = (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0,
            IsReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0
        };
    }

    internal ReadOnlySpan<char> NameSpan => IsFolder && FullPath.Length == 3 && FullPath[1] == ':' && Path.EndsInDirectorySeparator(FullPath)
        ? FullPath.AsSpan() : Path.GetFileName(FullPath.AsSpan().TrimEnd("\\/"));
    internal ReadOnlySpan<char> DirectorySpan
    {
        get
        {
            var trimmed = FullPath.AsSpan().TrimEnd("\\/");
            var dir = Path.GetDirectoryName(trimmed);
            return dir.IsEmpty ? FullPath.AsSpan() : dir;
        }
    }
    public string Name => NameSpan.ToString();
    public int CompareNameTo(SearchFile other) => NameSpan.CompareTo(other.NameSpan, StringComparison.OrdinalIgnoreCase);
    public int CompareDirectoryTo(SearchFile other) => DirectorySpan.CompareTo(other.DirectorySpan, StringComparison.OrdinalIgnoreCase);
    public string Directory => Path.GetDirectoryName(FullPath.TrimEnd('\\', '/')) ?? FullPath;
    public string Extension => IsFolder ? string.Empty : Path.GetExtension(NameSpan).TrimStart('.').ToString().ToLowerInvariant();
}

public sealed record SearchRequest
{
    public string Text { get; init; } = string.Empty;
    public SearchScope Scope { get; init; }
    public string Folder { get; init; } = string.Empty;
    public bool IncludeSubfolders { get; init; } = true;
    public bool MatchPath { get; init; }
    public SearchKind Kind { get; init; }
    public long? MinimumSize { get; init; }
    public long? MaximumSize { get; init; }
    public DateTimeOffset? ModifiedFrom { get; init; }
    public DateTimeOffset? ModifiedBefore { get; init; }
    public SearchSort Sort { get; init; }
    public bool Descending { get; init; }
    public int Offset { get; init; }
    public int PageSize { get; init; } = 200;
    public bool AllowPartialIndex { get; init; }
    public bool IncludeDirectoryUsage { get; init; }
    public bool PinyinSearch { get; init; }
    public bool ShowHidden { get; init; } = true;
    public IReadOnlyList<string> ExcludedDirectories { get; init; } = [];
    // Null is a provider without local text search. Zero is an explicitly unlimited file size.
    public int? ContentLimitMB { get; init; }
    /// <summary>When true, plain keyword terms match either filename or supported document/file body text.</summary>
    public bool SearchContent { get; init; }
}

public sealed record SearchPage(IReadOnlyList<SearchFile> Items, long Total, string Source, int Skipped = 0)
{
    public string? IndexGeneration { get; init; }
    public bool IsPartialIndex { get; init; }
    public long IndexedItems { get; init; }
    public bool HasMore(int loaded) => loaded < Total;
}

public sealed record SearchProgress(int Examined, string Location, string? Message = null)
{
    public int? ContentMatchesFound { get; init; }
    public IReadOnlyList<SearchFile>? ContentPreview { get; init; }
}

/// <summary>A directory exclusion may be a component at any depth or an absolute subtree.</summary>
public sealed class SearchDirectoryFilter(IEnumerable<string> rules)
{
    private readonly HashSet<string> directories = rules.Select(rule => rule.Replace('/', '\\').TrimEnd('\\'))
        .Where(rule => rule.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public bool Excludes(string path)
    {
        if (directories.Count == 0) return false;
        var names = directories.GetAlternateLookup<ReadOnlySpan<char>>();
        var part = path.Replace('/', '\\').AsSpan().TrimEnd('\\');
        while (!part.IsEmpty)
        {
            int split = part.LastIndexOf('\\');
            if (names.Contains(part) || names.Contains(part[(split + 1)..])) return true;
            if (split < 0) break;
            part = part[..split];
        }
        return false;
    }
}

public sealed class SearchException(string message) : Exception(message);
