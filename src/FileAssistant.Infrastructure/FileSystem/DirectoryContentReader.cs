using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.Infrastructure.FileSystem;

public sealed class DirectoryContentReader : IDirectoryContentReader
{
    public IReadOnlyList<SearchFile> GetRoots() => Directory.GetLogicalDrives()
        .Select(path => new SearchFile(path, true, null, null)).ToArray();

    public Task<IReadOnlyList<SearchFile>> ReadFoldersAsync(string path, CancellationToken token) => Task.Run<IReadOnlyList<SearchFile>>(() =>
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("请提供完整的文件夹路径。");
        var folders = new List<SearchFile>();
        foreach (var entry in new DirectoryInfo(path).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            folders.Add(SearchFile.FromAttributes(entry.FullName, entry.Attributes, null, entry.LastWriteTimeUtc));
        }
        token.ThrowIfCancellationRequested();
        return folders.OrderBy(item => item.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }, token);

    public Task<IReadOnlyList<SearchFile>> ReadAsync(string path, CancellationToken token) => Task.Run<IReadOnlyList<SearchFile>>(() =>
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("请提供完整的文件夹路径。");
        var items = new List<SearchFile>();
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            items.Add(SearchFile.FromAttributes(entry.FullName, entry.Attributes,
                entry is FileInfo file ? file.Length : null, entry.LastWriteTimeUtc));
        }
        token.ThrowIfCancellationRequested();
        return items.OrderByDescending(x => x.IsFolder).ThenBy(x => x.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }, token);
}
