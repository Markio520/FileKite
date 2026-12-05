using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.Data.Sqlite;

namespace FileAssistant.Indexing;

public sealed record IndexedSpaceCategory(string Kind, long Bytes, long Count, long UnknownCount);

public sealed partial class IndexStore
{
    public static string BrowseCategory(SpaceKind kind) => kind switch
    {
        SpaceKind.Folder => "folders",
        SpaceKind.Video or SpaceKind.Image or SpaceKind.Audio => "media",
        SpaceKind.Document => "documents",
        _ => "files"
    };

    private static string BrowseCategoryPredicate(string kind) => kind switch
    {
        "folders" => $"kind={(int)SpaceKind.Folder}",
        "media" => $"kind IN ({(int)SpaceKind.Video},{(int)SpaceKind.Image},{(int)SpaceKind.Audio})",
        "documents" => $"kind={(int)SpaceKind.Document}",
        "files" => $"kind IN ({(int)SpaceKind.Archive},{(int)SpaceKind.Program},{(int)SpaceKind.Other})",
        _ => throw new ArgumentException("Unknown space category.", nameof(kind))
    };

    public IReadOnlyList<IndexedSpaceCategory> ReadRootCategories(IndexInfo info, CancellationToken token) =>
        Read(info, token, (db, tx) => BrowseCategories(db, tx, 0, false, "counted", token));

    private static IReadOnlyList<IndexedSpaceCategory> BrowseCategories(SqliteConnection db, SqliteTransaction tx,
        long folder, bool omitMissing, string counted, CancellationToken token)
    {
        var scope = omitMissing ? "parent=$p0 AND id NOT IN missing_rows" : "parent=$p0";
        using var command = Command(db, tx, $"""
            SELECT kind, sum({counted}), count(*),
                sum(allocated<0 OR (kind={(int)SpaceKind.Folder} AND {counted}=0 AND (flags&{(int)SpaceEntryFlags.Partial})<>0))
            FROM entries WHERE {scope} GROUP BY kind
            """, folder);
        using var reader = command.ExecuteReader();
        var categories = new Dictionary<string, IndexedSpaceCategory>(StringComparer.Ordinal);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var kind = BrowseCategory((SpaceKind)reader.GetInt32(0));
            categories.TryGetValue(kind, out var subtotal);
            categories[kind] = new(kind, (subtotal?.Bytes ?? 0) + reader.GetInt64(1),
                (subtotal?.Count ?? 0) + reader.GetInt64(2), (subtotal?.UnknownCount ?? 0) + reader.GetInt64(3));
        }
        return categories.Values.OrderBy(category => category.Kind, StringComparer.Ordinal).ToArray();
    }
}
