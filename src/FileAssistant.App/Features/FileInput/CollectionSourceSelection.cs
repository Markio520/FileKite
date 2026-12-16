using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.FileCollections;

namespace FileAssistant.App.Features.FileInput;

/// <summary>A dialog-local selection that survives browsing into another folder.</summary>
public sealed class CollectionSourceSelection
{
    private readonly FileCollection collection;
    private readonly HashSet<Guid> folderIds = [];
    private readonly HashSet<Guid> entryIds = [];
    public CollectionSourceSelection(FileCollectionSnapshot snapshot) => collection = FileCollection.Restore(snapshot);
    public int Count => folderIds.Count + entryIds.Count;
    public FileCollectionBundle Bundle => collection.Export(Guid.Empty, folderIds, entryIds);
    private readonly HashSet<Guid> coveredFolders = [];

    public bool Contains(WorkspaceFile item) => item.FolderId is { } folder
        ? coveredFolders.Contains(folder)
        : item.EntryId is { } entry && (entryIds.Contains(entry) || coveredFolders.Contains(item.OwnerFolderId));

    public void UpdateVisible(IEnumerable<WorkspaceFile> visible, IEnumerable<WorkspaceFile> selected)
    {
        var checkedRows = selected.ToHashSet();
        foreach (var item in visible)
        {
            if (checkedRows.Contains(item) || !Contains(item)) continue;
            // Expand only when an included child is explicitly excluded. Browsing alone
            // must retain the selected root and its folder structure in the export.
            var owner = item.FolderId is { } id ? collection.Parent(id) : item.OwnerFolderId;
            if (coveredFolders.Contains(owner))
            {
                foreach (var ancestor in collection.Ancestors(owner))
                {
                    if (!folderIds.Remove(ancestor)) continue;
                    folderIds.UnionWith(collection.Folders.Where(f => f.ParentId == ancestor).Select(f => f.Id));
                    entryIds.UnionWith(collection.Entries.Where(e => e.FolderId == ancestor).Select(e => e.Id));
                }
            }
            if (item.FolderId is { } folder) folderIds.Remove(folder);
            if (item.EntryId is { } entry) entryIds.Remove(entry);
        }
        coveredFolders.Clear();
        foreach (var folder in folderIds) coveredFolders.UnionWith(collection.Descendants(folder));
        foreach (var item in checkedRows)
        {
            if (item.FolderId is not { } folder || coveredFolders.Contains(folder) || !collection.HasFolder(folder)) continue;
            var scope = collection.Descendants(folder);
            folderIds.ExceptWith(scope);
            folderIds.Add(folder);
            coveredFolders.UnionWith(scope);
        }
        foreach (var item in checkedRows)
            if (item.EntryId is { } entry && !coveredFolders.Contains(item.OwnerFolderId)) entryIds.Add(entry);
        if (entryIds.Count > 0 && coveredFolders.Count > 0)
            entryIds.ExceptWith(collection.Entries.Where(e => coveredFolders.Contains(e.FolderId)).Select(e => e.Id));
    }

    public bool BrowseInto(Guid folder) => coveredFolders.Contains(folder);

    public bool HasSelectionUnder(Guid folderId)
    {
        if (folderId == Guid.Empty) return Count > 0;
        if (coveredFolders.Contains(folderId)) return true;
        if (!collection.HasFolder(folderId)) return false;
        var scope = collection.Descendants(folderId);
        return folderIds.Any(scope.Contains)
            || collection.Entries.Any(entry => entryIds.Contains(entry.Id) && scope.Contains(entry.FolderId));
    }
    public void Clear() { folderIds.Clear(); entryIds.Clear(); coveredFolders.Clear(); }
}
