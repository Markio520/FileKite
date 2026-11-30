using System.ComponentModel;
using System.Runtime.InteropServices;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.Infrastructure.Duplicates;

public sealed record DuplicateRecycleResult(IReadOnlyList<string> Removed, IReadOnlyList<string> Errors);

public static class DuplicateRecycler
{
    public static Task<DuplicateRecycleResult> RecycleAsync(IReadOnlyList<DuplicateGroup> groups, IEnumerable<string> selected,
        nint owner, CancellationToken token)
    {
        var paths = selected.ToHashSet(StringComparer.Ordinal);
        if (groups.Any(g => g.Files.All(f => paths.Contains(f.Path))))
            throw new InvalidOperationException("每组至少保留一项。");
        return RunAsync(groups, paths, owner, token);
    }

    public static Task<DuplicateRecycleResult> RecycleWholeGroupsAsync(IReadOnlyList<DuplicateGroup> groups,
        nint owner, CancellationToken token)
    {
        if (groups.Any(group => group.Files.Count < 2))
            throw new ArgumentException("只可回收已核对的重复组。", nameof(groups));
        return RunAsync(groups, null, owner, token);
    }

    private static Task<DuplicateRecycleResult> RunAsync(IReadOnlyList<DuplicateGroup> groups, HashSet<string>? selected,
        nint owner, CancellationToken token)
    {
        var done = new TaskCompletionSource<DuplicateRecycleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(Run(groups, selected, owner, token)); }
            catch (Exception error) { done.SetException(error); }
        }) { IsBackground = true, Name = "FileKite duplicate recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static DuplicateRecycleResult Run(IReadOnlyList<DuplicateGroup> groups, HashSet<string>? selected, nint owner, CancellationToken token)
    {
        var removed = new List<string>();
        var errors = new List<string>();
        var protection = DuplicatePathPolicy.Capture();
        var checkedVolumes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            if (token.IsCancellationRequested) break;
            IReadOnlyList<DuplicateFile> targets = selected is null ? group.Files : group.Files.Where(f => selected.Contains(f.Path)).ToArray();
            if (targets.Count == 0) continue;
            var keep = selected is null ? null : group.Files.First(f => !selected.Contains(f.Path));
            try
            {
                if (keep is not null) SpaceScanner.CheckAncestors(keep.Path);
                using var survivor = keep is null ? null : File.Open(keep.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (keep is not null && survivor is not null)
                    Verify(keep, SpaceFileMetadata.Read(survivor.SafeFileHandle));
                // Preflight every member before recycling an entire group. One protected or changed
                // member must prevent the operation from starting for that group.
                if (keep is null && targets.Any(file => !CheckReady(file))) continue;
                foreach (var file in targets)
                {
                    if (token.IsCancellationRequested) break;
                    if (keep is not null && !CheckReady(file)) continue;
                    try
                    {
                        ShellRecycleOperation.Recycle(file.Path, owner, path =>
                        {
                            token.ThrowIfCancellationRequested();
                            if (keep is not null) Verify(keep, SpaceFileMetadata.Read(keep.Path));
                            CheckTarget(file, path, protection);
                        });
                        removed.Add(file.Path);
                    }
                    catch (Exception error) when (Unavailable(error))
                    {
                        errors.Add(file.Path + " · " + error.Message);
                        if (keep is null) break;
                    }
                }
            }
            catch (Exception error) when (Unavailable(error)) { errors.Add((keep ?? targets[0]).Path + " · " + error.Message); }
        }
        return new(removed, errors);

        bool CheckReady(DuplicateFile file)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var root = WindowsSpaceRecycler.CheckLocation(file.Path);
                CheckTarget(file, file.Path, protection);
                if (!checkedVolumes.Contains(root))
                {
                    ShellRecycleOperation.CheckAvailability(root);
                    checkedVolumes.Add(root);
                }
                return true;
            }
            catch (Exception error) when (Unavailable(error))
            {
                errors.Add(file.Path + " · " + error.Message);
                return false;
            }
        }
    }

    private static void CheckTarget(DuplicateFile file, string path, DuplicatePathPolicy protection)
    {
        SpaceScanner.CheckAncestors(path);
        using var handle = SpaceFileMetadata.Open(path);
        protection.CheckRecycle(path, handle);
        Verify(file, SpaceFileMetadata.Read(handle));
    }

    private static void Verify(DuplicateFile file, SpaceFileMetadata.Metadata actual)
    {
        if (actual.Cloud || !file.Stamp.Identity.IsKnown || actual.Stamp.IsDirectory || actual.Stamp.IsReparsePoint ||
            (actual.Stamp.Attributes & DuplicatePathPolicy.ExcludedAttributes) != 0 ||
            actual.Stamp.Links != 1 || actual.Stamp != file.Stamp || actual.Length != file.Size)
            throw new IOException("文件身份或内容已变化，请重新查重。");
    }

    private static bool Unavailable(Exception error) => error is IOException or UnauthorizedAccessException
        or Win32Exception or COMException or OperationCanceledException;
}
