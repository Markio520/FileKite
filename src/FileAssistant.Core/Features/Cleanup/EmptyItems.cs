using FileAssistant.Core.Features.SpaceAnalysis;

namespace FileAssistant.Core.Features.Cleanup;

public enum EmptyKind { Folder, ZeroBytes, BrokenShortcut }

public sealed record EmptyItem(string Path, EmptyKind Kind, SpaceStamp Stamp, SpaceIdentity Parent, string? Target = null);
public sealed record EmptyScan(string Root, IReadOnlyList<EmptyItem> Items, int Skipped);
public sealed record EmptySkip(string Path, string Reason);
public sealed record EmptyReceipt(IReadOnlyList<string> Recycled, IReadOnlyList<EmptySkip> Skipped, bool Cancelled);

public interface IEmptyItemService
{
    Task<EmptyScan> ScanAsync(string directory, IProgress<int>? progress, CancellationToken token);
    Task<EmptyReceipt> RecycleAsync(EmptyScan scan, IReadOnlyCollection<EmptyItem> selection, nint owner, CancellationToken token);
}
