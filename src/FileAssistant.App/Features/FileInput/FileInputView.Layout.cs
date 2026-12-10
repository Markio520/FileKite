using FileAssistant.App.Features.Workspace;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FileAssistant.App.Features.FileInput;

public sealed partial class FileInputView
{
    private const double MinimumFoldersWidth = 176;
    private const double MaximumFoldersWidth = 360;
    private const double MinimumFilesWidth = 360;
    private const double FilePaneSpacing = Controls.ResizeHandle.PaneSpacing;
    private double? preferredFoldersWidth;
    private string? foldersWidthKey;
    private bool? wasCompact;
    private bool? lastFoldersOpen;

    private double AvailableFoldersWidth => Math.Clamp(InputSurface.ActualWidth - MinimumFilesWidth - FilePaneSpacing, MinimumFoldersWidth, MaximumFoldersWidth);
    private double DesiredFoldersWidth => Math.Clamp(preferredFoldersWidth ?? 194, MinimumFoldersWidth, MaximumFoldersWidth);
    private double CurrentFoldersWidth => Math.Min(DesiredFoldersWidth, AvailableFoldersWidth);

    private void LoadPaneWidths(WorkspaceInputPurpose purpose)
    {
        foldersWidthKey = $"{purpose}.Folders";
        preferredFoldersWidth = App.PaneWidths.GetWidth(foldersWidthKey);
        DetailsHost.WidthPreferenceKey = $"{purpose}.Details";
        UpdateFoldersWidth();
    }

    private void InputSurface_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFoldersWidth();
    private void UpdateFoldersWidth()
    {
        if (FoldersResizeHandle is null) return;
        if (!HasFolderSidebar)
        {
            Controls.WorkspaceMotion.CancelWidthAnimation(this);
            FolderSidebar.Opacity = 1;
            Controls.WorkspaceMotion.ApplyLeftSidePaneRestingGeometry(
                FoldersColumn, FoldersGapColumn, FolderSidebar, CollapsedFolders, FoldersResizeHandle, FilesContentHost,
                open: false, expandedWidth: 0, collapsedWidth: 0, showCollapsedRail: false);
            DetailsHost.MinimumContentWidth = MinimumFilesWidth;
            return;
        }

        var open = EffectiveFoldersOpen;
        foldersOpen = open;
        if (FolderDrawerToggle is not null) FolderDrawerToggle.IsChecked = open;

        var showRail = ShowAlternateContent;
        var rail = open ? DesiredFoldersWidth : (showRail ? 48d : 0d);
        DetailsHost.MinimumContentWidth = MinimumFilesWidth + (rail > 0 ? FilePaneSpacing + rail : 0);

        Controls.WorkspaceMotion.UpdateLeftSidePane(
            this,
            InputSurface.ActualWidth,
            FoldersColumn,
            FoldersGapColumn,
            FolderSidebar,
            CollapsedFolders,
            FoldersResizeHandle,
            FilesContentHost,
            open,
            ref lastFoldersOpen,
            CurrentFoldersWidth,
            collapsedWidth: 48,
            showCollapsedRail: showRail);
    }

    private void Folders_ResizeRequested(object? sender, double delta)
    {
        if (FolderSidebar.Visibility != Visibility.Visible || !double.IsFinite(delta)) return;
        var current = CurrentFoldersWidth;
        var width = Math.Clamp(current + delta, MinimumFoldersWidth, AvailableFoldersWidth);
        if (width != current) SetPreferredFoldersWidth(width);
    }

    private void Folders_ResetRequested(object? sender, EventArgs e)
    {
        SetPreferredFoldersWidth(null);
    }

    private void SetPreferredFoldersWidth(double? width)
    {
        preferredFoldersWidth = width;
        UpdateFoldersWidth();
        App.PaneWidths.SetWidth(foldersWidthKey, width);
    }

    private double? preferredListHeight;
    private double AvailableListHeight => Math.Max(0, WorkspaceLayout.ActualHeight - WorkspaceHeader.ActualHeight - WorkspaceLayout.RowSpacing - 12);
    private double ConstrainListHeight(double height) => Math.Clamp(height, Math.Min(320, AvailableListHeight), AvailableListHeight);

    private void ListHeightHost_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateListHeight();
    private void WorkspaceLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateListHeight();
        UpdateToolbarLayout();
        if (e.NewSize.Width <= 0) return;
        var compact = e.NewSize.Width < 1050;
        if (wasCompact != compact)
        {
            wasCompact = compact;
            SetFoldersOpen(!compact);
        }
    }

    private void ToolbarContent_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateToolbarLayout();

    private void UpdateToolbarLayout()
    {
        if (FilterSearchHost is null || WorkspaceLayout.ActualWidth <= 0) return;
        // Reserve a readable query field before allowing it to move below the actions.
        // The first row retains mode, import and add, including at larger text sizes.
        var wrap = !ShowAlternateContent && WorkspaceLayout.ActualWidth <
            ToolbarLeadingHost.ActualWidth + HeaderActionsHost.ActualWidth + FilterSearch.MinWidth + 48;
        Grid.SetRow(FilterSearchHost, wrap ? 1 : 0);
        Grid.SetColumn(FilterSearchHost, wrap ? 0 : 1);
        Grid.SetColumnSpan(FilterSearchHost, wrap ? 3 : 1);
        FilterSearchHost.Margin = wrap ? new Thickness(0, 8, 0, 0) : new Thickness(0, 0, 16, 0);
        // Once filters wrap, Tab follows the first row's actions before the second row.
        HeaderActionsHost.TabIndex = wrap ? 1 : 2;
        FilterSearchHost.TabIndex = wrap ? 2 : 1;
    }
    private void UpdateListHeight()
    {
        // Keep the default row flexible so a smaller window can remeasure the entire surface.
        var height = preferredListHeight is { } preferred ? ConstrainListHeight(preferred) : AvailableListHeight;
        ListHeightRow.Height = new GridLength(Math.Max(1, height), GridUnitType.Star);
        ListRemainderRow.Height = new GridLength(Math.Max(0, AvailableListHeight - height), GridUnitType.Star);
    }

    private void ListHeight_ResizeRequested(object? sender, double delta)
    {
        if (!double.IsFinite(delta)) return;
        preferredListHeight = ConstrainListHeight(ConstrainListHeight(preferredListHeight ?? AvailableListHeight) + delta);
        UpdateListHeight();
    }

    private void ListHeight_Reset(object sender, DoubleTappedRoutedEventArgs e)
    {
        preferredListHeight = null;
        UpdateListHeight();
        e.Handled = true;
    }
}
