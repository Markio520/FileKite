using System.ComponentModel;
using FileAssistant.App.Controls;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.CreateOrRename;

internal sealed record OutlineExternalDragPayload(
    IReadOnlyList<OutlineDraftLine> DraggedLines,
    IReadOnlyList<OutlineDraftLine> RemainingCurrentLines);

public sealed partial class NamingCreationPreviewView : UserControl
{
    private const int MaxRenderedOutlineRows = 160;

    internal static OutlineExternalDragPayload? ActiveExternalDrag;

    private sealed class OutlineRowItem
    {
        public int Indent;
        public string Text = "";
        public bool? ManualIsFile;
        public bool IsCollapsed;
        public Border Root = null!;
        public Border GuideBar = null!;
        public Border DragHandle = null!;
        public Button CollapseButton = null!;
        public FontIcon CollapseIcon = null!;
        public FontIcon TypeIcon = null!;
        public TextBox Input = null!;
        public Border Badge = null!;
        public TextBlock BadgeText = null!;
        public Button DeleteButton = null!;
    }

    public NamingViewModel ViewModel => App.Naming;
    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer reloadTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer syncTimer;
    private readonly List<OutlineRowItem> rows = [];
    private readonly Stack<OutlineRowItem> rowPool = new();
    private readonly HashSet<OutlineRowItem> selectedRows = [];
    private List<OutlineDraftLine> overflowLines = [];
    private OutlineRowItem? activeRow;
    private OutlineRowItem? selectionAnchor;
    private int[]? draggingIndices;
    private bool suppressSync;

    // Marquee rubber-band selection state
    private bool marqueeArmed;
    private bool marqueeActive;
    private uint marqueePointerId;
    private Point marqueeStart;

    public NamingCreationPreviewView()
    {
        InitializeComponent();
        reloadTimer = DispatcherQueue.CreateTimer();
        reloadTimer.Interval = TimeSpan.FromMilliseconds(250);
        reloadTimer.IsRepeating = false;
        reloadTimer.Tick += async (_, _) =>
        {
            if (IsLoaded && ViewModel.IsCreate) await ViewModel.ReloadCreationContentsCommand.ExecuteAsync(null);
        };

        syncTimer = DispatcherQueue.CreateTimer();
        syncTimer.Interval = TimeSpan.FromMilliseconds(180);
        syncTimer.IsRepeating = false;
        syncTimer.Tick += (_, _) => FlushOutlineToViewModel();

        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += Changed;
            ViewModel.OutlineReloadRequested += OnOutlineReloadRequested;
            ViewModel.CreationEditorRequested += OnCreationEditorRequested;
            ActualThemeChanged += OnActualThemeChanged;
            WorkspaceLocalization.LanguageChanged += OnLanguageChanged;
            ReloadOutlineFromModel();
            RequestContentsReload();
        };
        Unloaded += (_, _) =>
        {
            reloadTimer.Stop();
            syncTimer.Stop();
            ActiveExternalDrag = null;
            ViewModel.PropertyChanged -= Changed;
            ViewModel.OutlineReloadRequested -= OnOutlineReloadRequested;
            ViewModel.CreationEditorRequested -= OnCreationEditorRequested;
            ActualThemeChanged -= OnActualThemeChanged;
            WorkspaceLocalization.LanguageChanged -= OnLanguageChanged;
        };
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => RefreshAllRowAppearances();

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        foreach (var row in rows.Concat(rowPool))
            LocalizeRowTooltips(row);
        RefreshAllRowAppearances();
        UpdateOutlineSummary();
    }

    private static void LocalizeRowTooltips(OutlineRowItem row)
    {
        ToolTipService.SetToolTip(row.CollapseButton, T("折叠 / 展开子项", "Collapse / expand children"));
        ToolTipService.SetToolTip(row.DragHandle, T("拖动可调整层级或放入其他文件夹", "Drag to reorder or drop into another folder"));
        ToolTipService.SetToolTip(row.DeleteButton, T("删除此行", "Remove row"));
    }

    private void OnCreationEditorRequested(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            var target = rows.LastOrDefault(x => x.Indent == 0 && string.IsNullOrWhiteSpace(x.Text))
                ?? AddRowVisual(0, "", ViewModel.IsFileCreation, insertAt: -1, focus: false);
            target.ManualIsFile = ViewModel.IsFileCreation;
            RefreshAllRowAppearances();
            target.Input.Focus(FocusState.Programmatic);
        });
    }

    private void OnOutlineReloadRequested(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        DispatcherQueue.TryEnqueue(ReloadOutlineFromModel);
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(NamingViewModel.CurrentCreationPath) or nameof(NamingViewModel.Report) or nameof(NamingViewModel.ModeValue))
        {
            RequestContentsReload();
            if (!ViewModel.IsOutlineSyncing) ReloadOutlineFromModel();
        }
        else if (e.PropertyName == nameof(NamingViewModel.CurrentCreationDirectory) && !ViewModel.IsOutlineSyncing)
        {
            ReloadOutlineFromModel();
        }
    }

    private void RequestContentsReload()
    {
        reloadTimer.Stop();
        if (ViewModel.IsCreate) reloadTimer.Start();
    }

    private void ReloadOutlineFromModel()
    {
        syncTimer.Stop();
        suppressSync = true;
        try
        {
            // Remember collapsed folder names so collapsing persists across light edits
            var collapsedKeys = rows.Where(r => r.IsCollapsed && !string.IsNullOrWhiteSpace(r.Text))
                .Select(r => $"{r.Indent}:{r.Text.Trim()}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            OutlineRowsHost.Children.Clear();
            for (var i = rows.Count - 1; i >= 0; i--)
                RecycleRowVisual(rows[i]);
            rows.Clear();
            selectedRows.Clear();
            selectionAnchor = null;
            overflowLines.Clear();
            OutlineErrorBanner.Visibility = Visibility.Collapsed;

            var exported = ViewModel.ExportCurrentOutline();
            if (exported.Count == 0)
            {
                AddRowVisual(0, "", null, insertAt: -1, focus: false);
            }
            else
            {
                var visibleCount = Math.Min(exported.Count, MaxRenderedOutlineRows);
                for (var i = 0; i < visibleCount; i++)
                {
                    var added = AddRowVisual(exported[i].Indent, exported[i].Name, exported[i].ForceIsFile, insertAt: -1, focus: false);
                    if (collapsedKeys.Contains($"{added.Indent}:{added.Text.Trim()}")) added.IsCollapsed = true;
                }
                if (exported.Count > visibleCount)
                    overflowLines = exported.Skip(visibleCount).ToList();
            }

            RefreshAllRowAppearances();
            UpdateSelectionVisuals();
            UpdateOutlineSummary();
        }
        finally
        {
            suppressSync = false;
        }
    }

    private void RecycleRowVisual(OutlineRowItem row)
    {
        row.IsCollapsed = false;
        row.ManualIsFile = null;
        row.Root.Background = TransparentBrush;
        row.Root.BorderBrush = TransparentBrush;
        if (rowPool.Count < MaxRenderedOutlineRows)
            rowPool.Push(row);
    }

    private OutlineRowItem AddRowVisual(int indent, string text, bool? manualIsFile, int insertAt, bool focus)
    {
        if (rowPool.TryPop(out var pooled))
        {
            pooled.Indent = Math.Max(0, indent);
            pooled.Text = text;
            pooled.ManualIsFile = manualIsFile;
            pooled.IsCollapsed = false;
            var prevSuppress = suppressSync;
            suppressSync = true;
            pooled.Input.Text = text;
            suppressSync = prevSuppress;
            return MountRowVisual(pooled, insertAt, focus);
        }

        var item = new OutlineRowItem { Indent = Math.Max(0, indent), Text = text, ManualIsFile = manualIsFile };

        var outerBorder = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            BorderBrush = TransparentBrush,
            Background = TransparentBrush,
            Padding = new Thickness(2, 1, 4, 1),
            AllowDrop = true
        };

        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 0: indent guide
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 1: collapse chevron (only when has children)
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 2: draggable folder/file icon
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 3: input
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 4: badge
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // 5: delete

        var guide = new Border
        {
            Width = 2,
            CornerRadius = new CornerRadius(1),
            Background = ThemeBrush("WorkspaceBorderBrush"),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 4, 2, 4)
        };
        Grid.SetColumn(guide, 0);

        var collapseIcon = new FontIcon
        {
            Glyph = "\uE70D",
            FontSize = 9,
            Foreground = ThemeBrush("WorkspaceSecondaryBrush")
        };
        var collapseBtn = new Button
        {
            Content = collapseIcon,
            Width = 20,
            Height = 24,
            MinWidth = 20,
            MinHeight = 24,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        ToolTipService.SetToolTip(collapseBtn, T("折叠 / 展开子项", "Collapse / expand children"));
        collapseBtn.Click += (_, _) =>
        {
            item.IsCollapsed = !item.IsCollapsed;
            RefreshAllRowAppearances();
            UpdateOutlineSummary();
        };
        Grid.SetColumn(collapseBtn, 1);

        var typeIcon = new FontIcon
        {
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var dragHandle = new Border
        {
            Child = typeIcon,
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            CanDrag = true
        };
        ToolTipService.SetToolTip(dragHandle, T("拖动可调整层级或放入其他文件夹", "Drag to reorder or drop into another folder"));
        dragHandle.DragStarting += (_, args) => Row_DragStarting(item, args);
        dragHandle.DropCompleted += (_, _) => ClearDragState();
        dragHandle.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(dragHandle).Properties.IsLeftButtonPressed)
                HandleRowModifierClick(item);
        };
        dragHandle.ContextRequested += (_, args) => ShowOutlineRowMenu(item, dragHandle, args);
        Grid.SetColumn(dragHandle, 2);

        var input = new TextBox
        {
            Text = text,
            PlaceholderText = rows.Count == 0 && insertAt <= 0
                ? T("输入名称（如 客户甲，Enter 换行，Tab 缩进成子目录，说明.txt 自动建文件）", "Enter a name (Enter for new line, Tab to indent subfolder, notes.txt for file)")
                : T("输入名称…", "Enter name…"),
            FontSize = 13,
            MinHeight = 32,
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrush("OpFieldEdgeBrush"),
            Background = ThemeBrush("WorkspaceSubtleBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        input.GotFocus += (_, _) => activeRow = item;
        input.TextChanged += (_, _) =>
        {
            if (suppressSync) return;
            var current = input.Text;
            if (current.Contains('\n') || current.Contains('\r'))
            {
                HandleMultiLinePasteIntoRow(item, current);
                return;
            }
            item.Text = current;
            RefreshAllRowAppearances();
            UpdateOutlineSummary();
            ScheduleSync();
        };
        input.Paste += async (_, args) =>
        {
            try
            {
                var content = Clipboard.GetContent();
                if (!content.Contains(StandardDataFormats.Text)) return;
                var pasted = await content.GetTextAsync();
                if (string.IsNullOrEmpty(pasted) || (!pasted.Contains('\n') && !pasted.Contains('\r'))) return;
                args.Handled = true;
                HandleMultiLinePasteIntoRow(item, pasted);
            }
            catch (Exception error) { App.LogWarning("NamingOutline.Paste", error); }
        };
        input.PreviewKeyDown += (_, args) => HandleRowKeyDown(item, args);
        Grid.SetColumn(input, 3);

        var badgeText = new TextBlock
        {
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ThemeBrush("WorkspaceDiffAddedTextBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new Border
        {
            Child = badgeText,
            Background = ThemeBrush("WorkspaceDiffAddedBackgroundBrush"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            CanDrag = true
        };
        badge.DragStarting += (_, args) => Row_DragStarting(item, args);
        badge.DropCompleted += (_, _) => ClearDragState();
        badge.PointerPressed += (_, args) =>
        {
            if (args.GetCurrentPoint(badge).Properties.IsLeftButtonPressed)
                HandleRowModifierClick(item);
        };
        badge.ContextRequested += (_, args) => ShowOutlineRowMenu(item, badge, args);
        Grid.SetColumn(badge, 4);

        var deleteBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
            Width = 24,
            Height = 24,
            MinWidth = 24,
            MinHeight = 24,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(deleteBtn, T("删除此行", "Remove row"));
        deleteBtn.Click += (_, _) => RemoveRow(item);
        Grid.SetColumn(deleteBtn, 5);

        grid.Children.Add(guide);
        grid.Children.Add(collapseBtn);
        grid.Children.Add(dragHandle);
        grid.Children.Add(input);
        grid.Children.Add(badge);
        grid.Children.Add(deleteBtn);
        outerBorder.Child = grid;

        // Drop target handlers on full row width!
        outerBorder.DragOver += (_, args) => Row_DragOver(item, args);
        outerBorder.DragLeave += (_, _) => SetDropTargetHighlight(item, false);
        outerBorder.Drop += (_, args) => Row_Drop(item, args);

        item.Root = outerBorder;
        item.GuideBar = guide;
        item.DragHandle = dragHandle;
        item.CollapseButton = collapseBtn;
        item.CollapseIcon = collapseIcon;
        item.TypeIcon = typeIcon;
        item.Input = input;
        item.Badge = badge;
        item.BadgeText = badgeText;
        item.DeleteButton = deleteBtn;

        input.Loaded += (_, _) => WorkspaceMotion.AlignSingleLineInputs(input);
        return MountRowVisual(item, insertAt, focus);
    }

    private OutlineRowItem MountRowVisual(OutlineRowItem item, int insertAt, bool focus)
    {
        if (insertAt < 0 || insertAt >= rows.Count)
        {
            rows.Add(item);
            OutlineRowsHost.Children.Add(item.Root);
        }
        else
        {
            rows.Insert(insertAt, item);
            OutlineRowsHost.Children.Insert(insertAt, item.Root);
        }

        UpdateRowAppearance(item);

        if (focus)
        {
            activeRow = item;
            DispatcherQueue.TryEnqueue(() =>
            {
                item.Input.Focus(FocusState.Programmatic);
                item.Input.SelectionStart = item.Input.Text.Length;
            });
        }
        return item;
    }

    // ==================== COLLAPSE / EXPAND & VISUAL SYNC (图四) ====================
    private int FindVisibleSubtreeEnd(int startIndex)
    {
        var baseIndent = rows[startIndex].Indent;
        var end = startIndex + 1;
        while (end < rows.Count && rows[end].Indent > baseIndent) end++;
        return end;
    }

    private int CountSubtreeChildren(int index)
    {
        var baseIndent = rows[index].Indent;
        var count = 0;
        for (var i = index + 1; i < rows.Count && rows[i].Indent > baseIndent; i++)
        {
            if (!string.IsNullOrWhiteSpace(rows[i].Text)) count++;
        }
        return count;
    }

    private bool RowHasChild(int index) =>
        index >= 0 && index + 1 < rows.Count && rows[index + 1].Indent > rows[index].Indent && !string.IsNullOrWhiteSpace(rows[index + 1].Text);

    private bool ResolveIsFile(OutlineRowItem item)
    {
        var idx = rows.IndexOf(item);
        if (RowHasChild(idx)) return false;
        if (item.ManualIsFile is { } explicitFile) return explicitFile;
        return NamingViewModel.LooksLikeFileName(item.Text);
    }

    private void RefreshAllRowAppearances()
    {
        // Compute visibility based on any collapsed ancestor folder
        var collapsedDepth = -1;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (collapsedDepth >= 0 && row.Indent <= collapsedDepth)
                collapsedDepth = -1;

            var hiddenByAncestor = collapsedDepth >= 0;
            row.Root.Visibility = hiddenByAncestor ? Visibility.Collapsed : Visibility.Visible;

            var hasChildren = RowHasChild(i);
            if (!hasChildren) row.IsCollapsed = false;

            UpdateRowAppearance(row, i, hasChildren);

            if (!hiddenByAncestor && hasChildren && row.IsCollapsed)
                collapsedDepth = row.Indent;
        }
    }

    private void UpdateRowAppearance(OutlineRowItem item, int index = -1, bool? hasChildrenOverride = null)
    {
        var idx = index >= 0 ? index : rows.IndexOf(item);
        var hasChildren = hasChildrenOverride ?? RowHasChild(idx);

        var wantPlaceholder = idx == 0
            ? T("输入名称（如 客户甲，Enter 换行，Tab 缩进成子目录，说明.txt 自动建文件）", "Enter a name (Enter for new line, Tab to indent subfolder, notes.txt for file)")
            : T("输入名称…", "Enter name…");
        if (item.Input.PlaceholderText != wantPlaceholder)
            item.Input.PlaceholderText = wantPlaceholder;

        var indentPx = item.Indent * 24;
        item.Root.Margin = new Thickness(indentPx, 0, 0, 0);
        item.GuideBar.Visibility = item.Indent > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Show disclosure chevron only when row has nested children (no empty placeholder gap)
        item.CollapseButton.Visibility = hasChildren ? Visibility.Visible : Visibility.Collapsed;
        item.CollapseIcon.Glyph = item.IsCollapsed ? "\uE76C" : "\uE70D";

        var isFile = ResolveIsFile(item);
        item.TypeIcon.Glyph = isFile ? "\uE8A5" : "\uE8B7";
        item.TypeIcon.Foreground = ThemeBrush(isFile ? "WorkspaceCategoryDocumentBrush" : "WorkspaceCategoryFolderBrush");

        var hasText = !string.IsNullOrWhiteSpace(item.Text);
        item.Badge.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
        if (hasText)
        {
            if (isFile) item.BadgeText.Text = T("新建文件", "New file");
            else if (hasChildren && item.IsCollapsed)
            {
                var subCount = CountSubtreeChildren(idx);
                item.BadgeText.Text = T($"文件夹 · {subCount} 项", $"Folder · {subCount}");
            }
            else item.BadgeText.Text = item.Indent > 0 ? T("子文件夹", "Subfolder") : T("文件夹", "Folder");
        }

        item.GuideBar.Background = ThemeBrush("WorkspaceBorderBrush");
        item.Input.Background = ThemeBrush("WorkspaceSubtleBrush");
        item.Input.BorderBrush = ThemeBrush("OpFieldEdgeBrush");
        item.Badge.Background = ThemeBrush("WorkspaceDiffAddedBackgroundBrush");
        item.BadgeText.Foreground = ThemeBrush("WorkspaceDiffAddedTextBrush");
        item.DeleteButton.Foreground = ThemeBrush("WorkspaceSecondaryBrush");
    }

    private void UpdateOutlineSummary()
    {
        var nonEmptyRows = rows.Where(x => !string.IsNullOrWhiteSpace(x.Text)).ToList();
        var visibleCount = nonEmptyRows.Count(x => x.Root.Visibility == Visibility.Visible);
        var totalCount = nonEmptyRows.Count + overflowLines.Count;

        OutlineListSummary.Text = T($"{visibleCount} / {totalCount} 项", $"{visibleCount} / {totalCount} items");

        var selectedCount = selectedRows.Count;
        var summary = selectedCount == 0
            ? T($"未勾选 · 当前文件夹及子文件夹共 {totalCount:N0} 项", $"None selected · {totalCount:N0} items including subfolders")
            : T($"已选 {selectedCount:N0} 项", $"{selectedCount:N0} selected");
        OutlineSelectionSummary.Text = summary;
        ToolTipService.SetToolTip(OutlineSelectionSummary, summary);

        RemoveSelectedOutlineButton.IsEnabled = selectedCount > 0;
        PromoteSelectedOutlineButton.Visibility = selectedRows.Any(r => r.Indent > 0) ? Visibility.Visible : Visibility.Collapsed;

        OutlineOverflowHint.Visibility = overflowLines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (overflowLines.Count > 0)
            OutlineOverflowHint.Text = T(
                $"另有 {overflowLines.Count:N0} 项已同步到左侧目录树，点击「创建全部」将一并创建。",
                $"{overflowLines.Count:N0} more items synced to the tree and will be created with \"Create all\".");
    }

    private void ScheduleSync()
    {
        if (suppressSync) return;
        syncTimer.Stop();
        syncTimer.Start();
    }

    private void FlushOutlineToViewModel()
    {
        if (suppressSync || !ViewModel.IsCreate) return;
        var all = new List<OutlineDraftLine>(rows.Count + overflowLines.Count);
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Text)) continue;
            all.Add(new(row.Indent, row.Text.Trim(), ResolveIsFile(row)));
        }
        all.AddRange(overflowLines);
        var error = ViewModel.SyncOutlineDrafts(all);
        OutlineErrorBanner.Text = WorkspaceLocalization.Translate(error);
        OutlineErrorBanner.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        UpdateOutlineSummary();
    }

    private Brush ThemeBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Colors.Gray);
}
