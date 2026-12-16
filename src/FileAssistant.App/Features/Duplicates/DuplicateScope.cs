using FileAssistant.Core.Features.Duplicates;

namespace FileAssistant.App.Features.Duplicates;

internal static class DuplicateScope
{
    internal static bool MatchesReference(string? reference, string text) =>
        reference != null && string.Equals(reference, text.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);

    internal static CleanupGroup[] Visible(CleanupGroup[] review, bool includeSmall) =>
        includeSmall ? review : review.Where(group => group.Group.Files.All(file => file.Size >= CleanupReview.SmallLimit)).ToArray();

    internal static int PageOf(CleanupGroup[] sorted, CleanupGroup? inspected, int pageSize)
    {
        int index = inspected == null ? -1 : Array.IndexOf(sorted, inspected);
        return index < 0 ? -1 : index / pageSize;
    }

    internal static bool BlocksSelection(int selected, int total, bool includesKeeper) =>
        selected < total && includesKeeper;

    internal static int WholeGroupCount(IEnumerable<CleanupGroup> scope) =>
        scope.Count(group => !group.KeepsOriginal);
}
