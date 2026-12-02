using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace FileAssistant.App.Features.CreateOrRename;

public sealed partial class NamingCreationPreviewView
{
    private DirectoryDraft? ResolveOutlineRowDirectory(OutlineRowItem targetRow)
    {
        if (string.IsNullOrWhiteSpace(targetRow.Text) || ResolveIsFile(targetRow)) return null;
        var targetIdx = rows.IndexOf(targetRow);
        if (targetIdx < 0) return null;

        var stack = new List<DirectoryDraft> { ViewModel.CurrentCreationDirectory };
        for (var i = 0; i <= targetIdx; i++)
        {
            var r = rows[i];
            if (string.IsNullOrWhiteSpace(r.Text)) continue;
            var indent = Math.Clamp(r.Indent, 0, stack.Count - 1);
            while (stack.Count > indent + 1) stack.RemoveAt(stack.Count - 1);
            if (ResolveIsFile(r))
            {
                if (i == targetIdx) return null;
                continue;
            }
            var parent = stack[^1];
            var found = parent.FolderChildren.FirstOrDefault(x => x.Name.Equals(r.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (found is null) return null;
            if (i == targetIdx) return found;
            stack.Add(found);
        }
        return null;
    }

    private void Row_DragStarting(OutlineRowItem item, DragStartingEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(item.Text))
        {
            args.Cancel = true;
            return;
        }

        var rowIdx = rows.IndexOf(item);
        if (rowIdx < 0)
        {
            args.Cancel = true;
            return;
        }

        draggingIndices = selectedRows.Contains(item)
            ? selectedRows.Select(r => rows.IndexOf(r)).Where(i => i >= 0).OrderBy(i => i).ToArray()
            : [rowIdx];
        if (draggingIndices.Length == 0)
        {
            args.Cancel = true;
            return;
        }

        // Prepare external payload so user can ALSO drop onto Left Directory Tree folders!
        var lines = SnapshotCurrentLines();
        var covered = new HashSet<int>();
        var dragged = new List<OutlineDraftLine>();
        foreach (var idx in draggingIndices)
        {
            if (covered.Contains(idx)) continue;
            var end = NamingViewModel.FindSubtreeEndExclusive(lines, idx);
            var baseIndent = lines[idx].Indent;
            for (var k = idx; k < end; k++)
            {
                covered.Add(k);
                dragged.Add(lines[k] with { Indent = Math.Max(0, lines[k].Indent - baseIndent) });
            }
        }
        var remaining = lines.Where((_, i) => !covered.Contains(i)).ToList();
        ActiveExternalDrag = new(dragged, remaining);

        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.Data.SetText(draggingIndices.Length == 1
            ? item.Text
            : T($"{draggingIndices.Length} 个大纲项", $"{draggingIndices.Length} outline items"));
    }

    private void Row_DragOver(OutlineRowItem targetRow, DragEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(targetRow.Text))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        // Support dragging a folder from the Left Directory Tree onto a Center Outline folder row
        if ((draggingIndices is null || draggingIndices.Length == 0) && NamingDirectoryTreeView.ActiveTreeDrag is { } treeDraft)
        {
            var targetDraft = ResolveOutlineRowDirectory(targetRow);
            if (targetDraft is not null && ViewModel.CanMoveCreationDraft(treeDraft, targetDraft))
            {
                e.AcceptedOperation = DataPackageOperation.Move;
                e.DragUIOverride.Caption = T($"放入「{targetDraft.Name}」", $"Move into \"{targetDraft.Name}\"");
                e.DragUIOverride.IsCaptionVisible = true;
                e.DragUIOverride.IsGlyphVisible = false;
                SetDropTargetHighlight(targetRow, true);
                return;
            }
            e.AcceptedOperation = DataPackageOperation.None;
            SetDropTargetHighlight(targetRow, false);
            return;
        }

        if (draggingIndices is null || draggingIndices.Length == 0)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        var targetIdx = rows.IndexOf(targetRow);
        var lines = SnapshotCurrentLines();
        var dropIntoFolder = !ResolveIsFile(targetRow);
        var preview = NamingViewModel.MoveOutlineSelection(lines, draggingIndices, targetIdx, dropIntoFolder);
        if (preview is null)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            SetDropTargetHighlight(targetRow, false);
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = dropIntoFolder
            ? T($"放入「{targetRow.Text.Trim()}」（{draggingIndices.Length} 项）", $"Move into \"{targetRow.Text.Trim()}\" ({draggingIndices.Length})")
            : T($"移动到「{targetRow.Text.Trim()}」下方", $"Move below \"{targetRow.Text.Trim()}\"");
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = false;
        SetDropTargetHighlight(targetRow, true);
    }

    private void Row_Drop(OutlineRowItem targetRow, DragEventArgs e)
    {
        SetDropTargetHighlight(targetRow, false);

        if ((draggingIndices is null || draggingIndices.Length == 0) && NamingDirectoryTreeView.ActiveTreeDrag is { } treeDraft)
        {
            NamingDirectoryTreeView.ActiveTreeDrag = null;
            var targetDraft = ResolveOutlineRowDirectory(targetRow);
            if (targetDraft is not null)
            {
                targetRow.IsCollapsed = false;
                ViewModel.MoveCreationDraft(treeDraft, targetDraft);
            }
            return;
        }

        var indices = draggingIndices;
        ClearDragState();
        if (indices is null || indices.Length == 0) return;

        var targetIdx = rows.IndexOf(targetRow);
        var lines = SnapshotCurrentLines();
        var dropIntoFolder = !ResolveIsFile(targetRow);
        var updated = NamingViewModel.MoveOutlineSelection(lines, indices, targetIdx, dropIntoFolder);
        if (updated is null) return;

        // Expand target folder if user dropped items into it so they see the result immediately
        if (dropIntoFolder) targetRow.IsCollapsed = false;
        ApplyReorderedLines(updated);
    }

    private void RootDropZone_DragOver(object sender, DragEventArgs e)
    {
        if ((draggingIndices is null || draggingIndices.Length == 0)
            && NamingDirectoryTreeView.ActiveTreeDrag is { } treeDraft
            && ViewModel.CanMoveCreationDraft(treeDraft, ViewModel.CurrentCreationDirectory))
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            e.DragUIOverride.Caption = T("移动到当前目录", "Move to current folder");
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = false;
            SetRootDropZoneHighlight(sender, true);
            return;
        }

        if (draggingIndices is null || draggingIndices.Length == 0)
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = T($"移出到顶层（{draggingIndices.Length} 项）", $"Move to top level ({draggingIndices.Length})");
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = false;
        SetRootDropZoneHighlight(sender, true);
    }

    private void RootDropZone_DragLeave(object sender, DragEventArgs e) => SetRootDropZoneHighlight(sender, false);

    private void RootDropZone_Drop(object sender, DragEventArgs e)
    {
        SetRootDropZoneHighlight(sender, false);

        if ((draggingIndices is null || draggingIndices.Length == 0) && NamingDirectoryTreeView.ActiveTreeDrag is { } treeDraft)
        {
            NamingDirectoryTreeView.ActiveTreeDrag = null;
            ViewModel.MoveCreationDraft(treeDraft, ViewModel.CurrentCreationDirectory);
            return;
        }

        var indices = draggingIndices;
        ClearDragState();
        if (indices is null || indices.Length == 0) return;

        var lines = SnapshotCurrentLines();
        var appendToEnd = ReferenceEquals(sender, AppendLineGhostButton);
        var updated = NamingViewModel.MoveOutlineSelectionToRoot(lines, indices, appendToEnd);
        if (updated is not null) ApplyReorderedLines(updated);
    }

    private void SetRootDropZoneHighlight(object sender, bool active)
    {
        if (sender is Control control)
        {
            control.Background = active ? ThemeBrush("WorkspaceAccentSubtleBrush") : new SolidColorBrush(Colors.Transparent);
            control.BorderBrush = active ? ThemeBrush("WorkspaceSuccessBrush") : ThemeBrush("WorkspaceBorderBrush");
        }
    }

    private void ClearDragState()
    {
        draggingIndices = null;
        ActiveExternalDrag = null;
    }

    private void SetDropTargetHighlight(OutlineRowItem row, bool active)
    {
        if (active)
        {
            row.Root.Background = ThemeBrush("WorkspaceAccentSubtleBrush");
            row.Root.BorderBrush = ThemeBrush("WorkspaceSuccessBrush");
        }
        else
        {
            var isSelected = selectedRows.Contains(row);
            row.Root.Background = isSelected ? ThemeBrush("WorkspaceAccentSubtleBrush") : new SolidColorBrush(Colors.Transparent);
            row.Root.BorderBrush = isSelected ? ThemeBrush("WorkspaceBorderBrush") : new SolidColorBrush(Colors.Transparent);
        }
    }

    private List<OutlineDraftLine> SnapshotCurrentLines()
    {
        var list = new List<OutlineDraftLine>(rows.Count + overflowLines.Count);
        foreach (var row in rows)
            list.Add(new(row.Indent, row.Text.Trim(), ResolveIsFile(row)));
        list.AddRange(overflowLines);
        return list;
    }

    private void ApplyReorderedLines(IReadOnlyList<OutlineDraftLine> updated)
    {
        var nonEmpty = updated.Where(x => !string.IsNullOrWhiteSpace(x.Name)).ToList();
        var error = ViewModel.SyncOutlineDrafts(nonEmpty);
        OutlineErrorBanner.Text = error;
        OutlineErrorBanner.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        ReloadOutlineFromModel();
    }
}
