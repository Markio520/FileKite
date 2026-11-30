using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.FileSystem;

namespace FileAssistant.Indexing.Windows;

public sealed partial class SharedIndexEngine
{
    public Task<List<DuplicateFile>> FindDuplicateCandidatesAsync(string? directory, DuplicateMode mode,
        string? reference, CancellationToken cancellationToken) =>
        FindDuplicateCandidatesAsync(directory, mode, reference, cancellationToken, 0);

    public Task<List<DuplicateFile>> FindDuplicateCandidatesAsync(string? directory, DuplicateMode mode,
        string? reference, CancellationToken cancellationToken, long minimumSize) =>
        FindDuplicateCandidatesAsync(directory, mode, reference, cancellationToken, minimumSize, null);

    public async Task<List<DuplicateFile>> FindDuplicateCandidatesAsync(string? directory, DuplicateMode mode,
        string? reference, CancellationToken cancellationToken, long minimumSize, DuplicatePathPolicy? policy)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown);
        var token = stop.Token;
        return await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var protection = policy ?? DuplicatePathPolicy.Capture();
            if (directory is not null && protection.IsProtected(directory) ||
                reference is not null && protection.IsProtected(reference)) return new List<DuplicateFile>();
            long? size = reference is null ? null : new FileInfo(reference).Length;
            string[] scopes;
            if (directory is not null) scopes = [Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))];
            else
            {
                if (reference is null) throw new ArgumentException("请选择查重目录。");
                await EnsureReadyAsync(null, token).ConfigureAwait(false);
                lock (sync) scopes = online.Where(IsSelected).ToArray();
                if (!scopes.Any(root => IndexStore.Within(reference, root)))
                    scopes = [.. scopes, Path.GetDirectoryName(reference)!];
            }

            List<DuplicateFile>? candidates = null;
            foreach (string root in scopes)
            {
                token.ThrowIfCancellationRequested();
                var exclusions = protection.ScanExclusions(root);
                var location = ScopeFor(root);
                if (directory is not null && !location.IsInitialized && !string.Equals(location.Root,root,StringComparison.OrdinalIgnoreCase))
                {
                    // A folder scan must not bootstrap its entire volume. Reuse a resumable live volume or build this subtree.
                    lock (sync)
                        location = locations.Values.Where(l => l.IsInitialized && IndexStore.Within(root,l.Root) && IsSelected(l.Root))
                            .OrderByDescending(l => l.Root.Length).FirstOrDefault() ?? location;
                    if (!location.IsInitialized && !(location.Store.GetLiveState() is { Cursor: { } cursor } saved &&
                        IndexEntryReader.Read(location.Root)?.Stamp.Identity == saved.Identity && journal.Head(location.Root) is { } head && head.Contains(cursor)))
                        location = Location(root);
                }
                await location.UpdateAsync(ordinary, null, token, refreshWithoutJournal: !IsSelected(location.Root)).ConfigureAwait(false);
                List<DuplicateFile> batch;
                try
                {
                    batch = location.Store.DuplicateCandidates(root, mode, size, token, minimumSize, exclusions,
                        DuplicatePathPolicy.FileKiteBundleNames);
                }
                catch (DirectoryNotFoundException) when (!string.Equals(location.Root, root, StringComparison.OrdinalIgnoreCase))
                {
                    var exact = Location(root);
                    await exact.UpdateAsync(ordinary, null, token, force: true).ConfigureAwait(false);
                    batch = exact.Store.DuplicateCandidates(root, mode, size, token, minimumSize, exclusions,
                        DuplicatePathPolicy.FileKiteBundleNames);
                }
                if (candidates is null) candidates = batch; else candidates.AddRange(batch);
            }
            candidates ??= [];
            if (reference is not null && IndexEntryReader.Read(reference) is { IsDirectory: false } file &&
                (file.Stamp.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
            {
                candidates.RemoveAll(f => f.Path.Equals(reference, StringComparison.Ordinal));
                candidates.Insert(0, new(reference, file.LogicalBytes, file.AllocatedBytes, file.Stamp));
            }
            return candidates;
        }, token).ConfigureAwait(false);
    }
}
