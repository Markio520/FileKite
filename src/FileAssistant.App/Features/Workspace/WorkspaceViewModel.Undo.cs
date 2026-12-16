using CommunityToolkit.Mvvm.Input;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.FileInput;

namespace FileAssistant.App.Features.Workspace;

public partial class WorkspaceViewModel
{
    private FileCollectionSnapshot? undoSnapshot;
    internal int UndoRevision { get; private set; }
    internal event Action<int, bool>? ReferencesRemoved;
    internal bool TryUndoRemoval(int revision)
    {
        if (revision != UndoRevision || !CanUndoRemoval) return false;
        Undo();
        return true;
    }

    private string undoAction = string.Empty;
    public bool HasUndo => undoSnapshot is not null;
    public bool CanUndo => HasUndo && !IsLoading;
    public string UndoMessage => HasUndo ? $"已{undoAction}" : string.Empty;
    internal IReadOnlyList<string> RecentlyRemoved { get; private set; } = [];
    internal bool CanUndoRemoval => CanUndo && undoAction is "移出列表" or "移出文件" or "清空当前文件夹";

    private void RememberChange(FileCollectionSnapshot before, string action)
    {
        if (before.Folders.SequenceEqual(collection.Folders) && before.Entries.SequenceEqual(collection.Entries)) return;
        undoSnapshot = before; undoAction = action;
        UndoRevision++;
        if (IsStaging && action is "移出列表" or "移出文件" or "清空当前文件夹")
        {
            var kept = collection.Entries.Select(entry => entry.Id).ToHashSet();
            RecentlyRemoved = before.Entries.Where(entry => !kept.Contains(entry.Id))
                .Select(entry => entry.File.FullPath).Distinct(StringComparer.OrdinalIgnoreCase).Take(512).ToArray();
        }
        NotifyUndoState();
        if (CanUndoRemoval) ReferencesRemoved?.Invoke(UndoRevision, action == "清空当前文件夹");
    }
    private void NotifyUndoState()
    {
        OnPropertyChanged(nameof(HasUndo)); OnPropertyChanged(nameof(CanUndo)); OnPropertyChanged(nameof(UndoMessage));
        OnPropertyChanged(nameof(HasFooterMessage));
        UndoCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (!CanUndo || undoSnapshot is not { } before) return;
        var action = undoAction;
        if (CanUndoRemoval) RecentlyRemoved = [];
        var restored = FileCollection.Restore(before);
        InvalidOnly = false;
        SearchText = string.Empty; FilterIndex = 0;
        collection = restored;
        CurrentFolderId = collection.HasFolder(before.CurrentFolderId) ? before.CurrentFolderId : Guid.Empty;
        undoSnapshot = null; undoAction = string.Empty;
        sampleFiles.Clear(); HasError = false;
        ImportReport = FileImportReport.Empty;
        CollectionChanged(); NotifyUndoState();
        InputFeedback = $"已撤销{action}。原文件位置不变。";
    }
}
