using FileAssistant.Core.Features.Search;

namespace FileAssistant.Indexing;

public static partial class IndexedFileSearch
{
    private static long CountWithRoot(SearchCursor reader) => reader.Total + (reader.RootItem == null ? 0 : 1);

    private static IReadOnlyList<SearchFile> ReadRankedPage(IReadOnlyList<SearchCursor> readers,
        SearchRequest request, IComparer<SearchFile> order, CancellationToken token)
    {
        if (request.PageSize == 0 || request.Offset >= readers.Sum(CountWithRoot)) return [];
        var probes = new Dictionary<(int Reader, long Position), SearchFile>();
        SearchFile At(int reader, long position)
        {
            token.ThrowIfCancellationRequested();
            if (!probes.TryGetValue((reader, position), out var row))
                probes[(reader, position)] = row = readers[reader].ReadRanks(position, 1).Single();
            return row;
        }

        // Root rows are kept outside the name pages. Cut the child streams at the earliest
        // possible start for this page, then account for the few roots around that cut.
        int roots = readers.Count(r => r.RootItem != null);
        long childrenBefore = Math.Max(0, request.Offset - roots);
        long[] cuts = readers.Count == 1 ? [childrenBefore] : readers.Count == 2 ? CutTwoReaders() : CutReaders();
        SearchFile? boundary = null;
        for (int i = 0; i < cuts.Length; i++)
        {
            if (cuts[i] == 0) continue;
            var candidate = At(i, cuts[i] - 1);
            if (boundary == null || order.Compare(boundary, candidate) < 0) boundary = candidate;
        }

        int skip = request.Offset - checked((int)childrenBefore);
        int take = request.PageSize + skip;
        var chunks = new IReadOnlyList<SearchFile>[readers.Count];
        var heap = new PriorityQueue<(int Reader, int Row), SearchFile>(order);
        for (int i = 0; i < readers.Count; i++)
        {
            chunks[i] = readers[i].ReadRanks(cuts[i], take);
            if (chunks[i].Count > 0) heap.Enqueue((i, 0), chunks[i][0]);
            if (readers[i].RootItem is not { } root) continue;
            if (boundary != null && order.Compare(root, boundary) <= 0) skip--;
            else heap.Enqueue((i, -1), root);
        }
        var page = new List<SearchFile>(request.PageSize);
        while (page.Count < request.PageSize && heap.TryDequeue(out var cursor, out var item))
        {
            token.ThrowIfCancellationRequested();
            if (skip > 0) skip--;
            else
            {
                if (request.IncludeDirectoryUsage && item.IsFolder)
                    item = item with { DirectoryUsage = readers[cursor.Reader].Usage(item.FullPath) };
                page.Add(item);
            }
            int next = cursor.Row + 1;
            if (cursor.Row >= 0 && next < chunks[cursor.Reader].Count)
                heap.Enqueue((cursor.Reader, next), chunks[cursor.Reader][next]);
        }
        return page;

        long[] CutTwoReaders()
        {
            long leftCount = readers[0].Total, rightCount = readers[1].Total;
            long low = Math.Max(0, childrenBefore - rightCount), high = Math.Min(childrenBefore, leftCount);
            while (low <= high)
            {
                long left = low + (high - low) / 2, right = childrenBefore - left;
                if (left > 0 && right < rightCount && order.Compare(At(0, left - 1), At(1, right)) > 0)
                    high = left - 1;
                else if (right > 0 && left < leftCount && order.Compare(At(1, right - 1), At(0, left)) >= 0)
                    low = left + 1;
                else return [left, right];
            }
            throw new InvalidDataException("The indexes disagree on the name order.");
        }

        long[] CutReaders()
        {
            var lower = new long[readers.Count];
            var upper = readers.Select(r => r.Total).ToArray();
            var positions = new long[readers.Count];
            while (true)
            {
                int source = 0;
                for (int i = 1; i < readers.Count; i++)
                    if (upper[i] - lower[i] > upper[source] - lower[source]) source = i;
                if (lower[source] == upper[source]) return lower;

                long position = lower[source] + (upper[source] - lower[source]) / 2;
                var pivot = At(source, position);
                for (int i = 0; i < readers.Count; i++)
                {
                    if (i == source) { positions[i] = position; continue; }
                    long low = lower[i], high = upper[i];
                    while (low < high)
                    {
                        long middle = low + (high - low) / 2;
                        int compared = order.Compare(At(i, middle), pivot);
                        if (compared < 0 || compared == 0 && i < source) low = middle + 1;
                        else high = middle;
                    }
                    positions[i] = low;
                }
                long before = positions.Sum();
                if (before == childrenBefore) return positions;
                if (before > childrenBefore) positions.CopyTo(upper, 0);
                else
                {
                    positions.CopyTo(lower, 0);
                    lower[source]++;
                }
            }
        }
    }
}
