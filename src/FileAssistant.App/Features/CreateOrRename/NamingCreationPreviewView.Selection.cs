using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.CreateOrRename;

public sealed partial class NamingCreationPreviewView
{
    private void HandleRowModifierClick(OutlineRowItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Text)) return;
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);

        if (shift && selectionAnchor is not null && rows.Contains(selectionAnchor))
        {
            var a = rows.IndexOf(selectionAnchor);
            var b = rows.IndexOf(item);
            if (!ctrl) selectedRows.Clear();
            var lo = Math.Min(a, b);
            var hi = Math.Max(a, b);
            for (var i = lo; i <= hi; i++)
            {
                if (rows[i].Root.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(rows[i].Text))
                    selectedRows.Add(rows[i]);
            }
            UpdateSelectionVisuals();
        }
        else if (ctrl)
        {
            if (!selectedRows.Add(item)) selectedRows.Remove(item);
            selectionAnchor = item;
            UpdateSelectionVisuals();
        }
    }

    private void ShowOutlineRowMenu(OutlineRowItem item, FrameworkElement anchor, ContextRequestedEventArgs e)
    {
        if (!ViewModel.CanEdit || string.IsNullOrWhiteSpace(item.Text)) return;
        e.Handled = true;

        var resources = Application.Current.Resources;
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)resources["ActionDropDownPresenterStyle"] };
        MenuFlyoutItem MakeItem(string label, Action action, bool enabled = true)
        {
            var mi = new MenuFlyoutItem { Text = label, IsEnabled = enabled, Style = (Style)resources["ActionDropDownItemStyle"] };
            mi.Click += (_, _) => action();
            return mi;
        }

        var idx = rows.IndexOf(item);
        if (!RowHasChild(idx))
        {
            var currentlyFile = ResolveIsFile(item);
            menu.Items.Add(MakeItem(currentlyFile ? T("设为文件夹", "Treat as folder") : T("设为文件", "Treat as file"), () =>
            {
                item.ManualIsFile = !currentlyFile;
                RefreshAllRowAppearances();
                UpdateOutlineSummary();
                ScheduleSync();
            }));
        }
        if (item.Indent > 0)
        {
            menu.Items.Add(MakeItem(T("移至顶层", "Move to top level"), () =>
            {
                var lines = SnapshotCurrentLines();
                int[] targetIndices = selectedRows.Contains(item)
                    ? selectedRows.Select(r => rows.IndexOf(r)).Where(i => i >= 0).ToArray()
                    : [idx];
                var moved = NamingViewModel.MoveOutlineSelectionToRoot(lines, targetIndices, appendToEnd: true);
                if (moved is not null) ApplyReorderedLines(moved);
            }));
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(MakeItem(T("移出列表", "Remove from list"), () =>
        {
            if (selectedRows.Contains(item)) DeleteSelectedRows();
            else RemoveRow(item);
        }));

        if (e.TryGetPosition(anchor, out var pos)) menu.ShowAt(anchor, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = pos });
        else menu.ShowAt(anchor);
    }

    private void Canvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(OutlineCanvasGrid).Properties.IsLeftButtonPressed) return;
        // Do not hijack clicks inside TextBox, Button, or draggable handles
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject)) return;

        marqueeStart = e.GetCurrentPoint(OutlineCanvasGrid).Position;
        marqueeArmed = true;
        marqueeActive = false;
        marqueePointerId = e.Pointer.PointerId;
        OutlineCanvasGrid.CapturePointer(e.Pointer);
    }

    private void Canvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!marqueeArmed || e.Pointer.PointerId != marqueePointerId) return;
        var current = e.GetCurrentPoint(OutlineCanvasGrid).Position;
        var dx = Math.Abs(current.X - marqueeStart.X);
        var dy = Math.Abs(current.Y - marqueeStart.Y);

        if (!marqueeActive)
        {
            if (dx < 5 && dy < 5) return;
            marqueeActive = true;
            MarqueeRect.Visibility = Visibility.Visible;
        }

        var left = Math.Min(marqueeStart.X, current.X);
        var top = Math.Min(marqueeStart.Y, current.Y);
        var width = Math.Max(1, Math.Abs(current.X - marqueeStart.X));
        var height = Math.Max(1, Math.Abs(current.Y - marqueeStart.Y));

        Canvas.SetLeft(MarqueeRect, left);
        Canvas.SetTop(MarqueeRect, top);
        MarqueeRect.Width = width;
        MarqueeRect.Height = height;

        var selectionRect = new Rect(left, top, width, height);
        UpdateMarqueeSelection(selectionRect);
    }

    private void Canvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!marqueeArmed || e.Pointer.PointerId != marqueePointerId) return;
        var wasDragging = marqueeActive;
        EndMarquee(e.Pointer);
        if (!wasDragging && selectedRows.Count > 0)
        {
            selectedRows.Clear();
            UpdateSelectionVisuals();
        }
    }

    private void Canvas_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (marqueeArmed) EndMarquee(null);
    }

    private void EndMarquee(Pointer? pointer)
    {
        marqueeArmed = false;
        marqueeActive = false;
        MarqueeRect.Visibility = Visibility.Collapsed;
        if (pointer is not null) OutlineCanvasGrid.ReleasePointerCapture(pointer);
    }

    private void UpdateMarqueeSelection(Rect rect)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (!ctrl) selectedRows.Clear();

        foreach (var row in rows)
        {
            if (row.Root.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(row.Text)) continue;
            try
            {
                var transform = row.Root.TransformToVisual(OutlineCanvasGrid);
                var topLeft = transform.TransformPoint(new Point(0, 0));
                var bounds = new Rect(topLeft.X, topLeft.Y, row.Root.ActualWidth, row.Root.ActualHeight);
                var intersects = rect.Left < bounds.Right && rect.Right > bounds.Left
                    && rect.Top < bounds.Bottom && rect.Bottom > bounds.Top;
                if (intersects) selectedRows.Add(row);
            }
            catch { }
        }
        selectionAnchor = selectedRows.FirstOrDefault();
        UpdateSelectionVisuals();
    }

    private static bool IsInsideInteractiveControl(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is TextBox or Button or CheckBox) return true;
            if (current is UIElement { CanDrag: true }) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void UpdateSelectionVisuals()
    {
        var accentBrush = ThemeBrush("WorkspaceAccentSubtleBrush");
        var borderBrush = ThemeBrush("WorkspaceBorderBrush");
        foreach (var row in rows)
        {
            var isSelected = selectedRows.Contains(row);
            row.Root.Background = isSelected ? accentBrush : TransparentBrush;
            row.Root.BorderBrush = isSelected ? borderBrush : TransparentBrush;
        }
        UpdateOutlineSummary();
    }

    private void Canvas_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        if (e.Key == VirtualKey.Delete && selectedRows.Count > 0)
        {
            e.Handled = true;
            DeleteSelectedRows();
        }
        else if (e.Key == VirtualKey.Escape && selectedRows.Count > 0)
        {
            e.Handled = true;
            selectedRows.Clear();
            UpdateSelectionVisuals();
        }
    }

    private void DeleteSelectedRows_Click(object sender, RoutedEventArgs e) => DeleteSelectedRows();

    private void DeleteSelectedRows()
    {
        if (selectedRows.Count == 0) return;
        var lines = SnapshotCurrentLines();
        var indices = selectedRows.Select(r => rows.IndexOf(r)).Where(i => i >= 0).OrderBy(i => i).ToArray();
        var toRemove = new HashSet<int>();
        foreach (var idx in indices)
        {
            var end = NamingViewModel.FindSubtreeEndExclusive(lines, idx);
            for (var k = idx; k < end; k++) toRemove.Add(k);
        }
        var remaining = lines.Where((_, i) => !toRemove.Contains(i)).ToList();
        ApplyReorderedLines(remaining);
    }

    private void PromoteSelectedToRoot_Click(object sender, RoutedEventArgs e)
    {
        var indices = selectedRows.Select(r => rows.IndexOf(r)).Where(i => i >= 0).ToArray();
        if (indices.Length == 0) return;
        var lines = SnapshotCurrentLines();
        var moved = NamingViewModel.MoveOutlineSelectionToRoot(lines, indices, appendToEnd: true);
        if (moved is not null) ApplyReorderedLines(moved);
    }
}
