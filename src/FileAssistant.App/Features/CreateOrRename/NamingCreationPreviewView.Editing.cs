using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.CreateOrRename;

public sealed partial class NamingCreationPreviewView
{
    private void HandleRowKeyDown(OutlineRowItem item, KeyRoutedEventArgs e)
    {
        var idx = rows.IndexOf(item);
        if (idx < 0) return;

        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            var nextIndent = item.Indent;
            var insertAt = item.IsCollapsed ? FindVisibleSubtreeEnd(idx) : idx + 1;
            AddRowVisual(nextIndent, "", null, insertAt: insertAt, focus: true);
            RefreshAllRowAppearances();
            UpdateOutlineSummary();
            ScheduleSync();
        }
        else if (e.Key == VirtualKey.Tab)
        {
            e.Handled = true;
            if (shift) OutdentRow(item);
            else IndentRow(item);
        }
        else if (e.Key == VirtualKey.Back && item.Input.Text.Length == 0)
        {
            if (item.Indent > 0)
            {
                e.Handled = true;
                OutdentRow(item);
            }
            else if (rows.Count > 1)
            {
                e.Handled = true;
                var prev = idx > 0 ? rows[idx - 1] : rows[idx + 1];
                RemoveRow(item);
                DispatcherQueue.TryEnqueue(() =>
                {
                    prev.Input.Focus(FocusState.Programmatic);
                    prev.Input.SelectionStart = prev.Input.Text.Length;
                });
            }
        }
        else if (e.Key == VirtualKey.Up && idx > 0)
        {
            e.Handled = true;
            for (var p = idx - 1; p >= 0; p--)
            {
                if (rows[p].Root.Visibility == Visibility.Visible)
                {
                    rows[p].Input.Focus(FocusState.Programmatic);
                    rows[p].Input.SelectionStart = rows[p].Input.Text.Length;
                    break;
                }
            }
        }
        else if (e.Key == VirtualKey.Down && idx + 1 < rows.Count)
        {
            e.Handled = true;
            for (var n = idx + 1; n < rows.Count; n++)
            {
                if (rows[n].Root.Visibility == Visibility.Visible)
                {
                    rows[n].Input.Focus(FocusState.Programmatic);
                    rows[n].Input.SelectionStart = rows[n].Input.Text.Length;
                    break;
                }
            }
        }
    }

    private void HandleMultiLinePasteIntoRow(OutlineRowItem targetRow, string rawText)
    {
        var parsed = NamingViewModel.ParseOutlineText(rawText, targetRow.Indent);
        if (parsed.Count == 0) return;

        var idx = rows.IndexOf(targetRow);
        if (idx < 0) return;

        suppressSync = true;
        try
        {
            var first = parsed[0];
            targetRow.Indent = first.Indent;
            targetRow.Text = first.Name;
            targetRow.ManualIsFile = first.ForceIsFile;
            targetRow.Input.Text = first.Name;

            var insertIdx = idx + 1;
            OutlineRowItem lastAdded = targetRow;
            for (var i = 1; i < parsed.Count; i++)
            {
                if (rows.Count >= MaxRenderedOutlineRows)
                {
                    overflowLines.Add(parsed[i]);
                    continue;
                }
                lastAdded = AddRowVisual(parsed[i].Indent, parsed[i].Name, parsed[i].ForceIsFile, insertAt: insertIdx++, focus: false);
            }

            RefreshAllRowAppearances();
            UpdateOutlineSummary();
            DispatcherQueue.TryEnqueue(() =>
            {
                lastAdded.Input.Focus(FocusState.Programmatic);
                lastAdded.Input.SelectionStart = lastAdded.Input.Text.Length;
            });
        }
        finally
        {
            suppressSync = false;
        }
        FlushOutlineToViewModel();
    }

    private void IndentRow(OutlineRowItem item)
    {
        var idx = rows.IndexOf(item);
        if (idx <= 0) return;
        var prev = rows[idx - 1];
        if (string.IsNullOrWhiteSpace(prev.Text)) return;
        var maxIndent = prev.Indent + 1;
        if (item.Indent >= maxIndent) return;
        item.Indent++;
        if (prev.ManualIsFile == true) prev.ManualIsFile = false;
        prev.IsCollapsed = false;
        RefreshAllRowAppearances();
        ScheduleSync();
    }

    private void OutdentRow(OutlineRowItem item)
    {
        if (item.Indent <= 0) return;
        item.Indent--;
        RefreshAllRowAppearances();
        ScheduleSync();
    }

    private void RemoveRow(OutlineRowItem item)
    {
        var idx = rows.IndexOf(item);
        if (idx < 0) return;
        if (idx + 1 < rows.Count ? rows[idx + 1].Indent > item.Indent
            : overflowLines.Count > 0 && overflowLines[0].Indent > item.Indent)
        {
            selectedRows.Clear();
            selectedRows.Add(item);
            DeleteSelectedRows();
            return;
        }
        selectedRows.Remove(item);
        if (rows.Count == 1)
        {
            suppressSync = true;
            item.Indent = 0;
            item.Text = "";
            item.ManualIsFile = null;
            item.IsCollapsed = false;
            item.Input.Text = "";
            suppressSync = false;
        }
        else
        {
            rows.RemoveAt(idx);
            OutlineRowsHost.Children.RemoveAt(idx);
            RecycleRowVisual(item);
            if (ReferenceEquals(activeRow, item)) activeRow = rows[Math.Max(0, idx - 1)];
        }
        RefreshAllRowAppearances();
        UpdateSelectionVisuals();
        UpdateOutlineSummary();
        ScheduleSync();
    }
}
