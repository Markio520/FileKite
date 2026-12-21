using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Core.Models;
using FileAssistant.Core.Settings;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.FloatingShelf;

internal sealed partial class FloatingShelfWindow
{
    private const string IslandBrush = "WorkspaceIslandBrush";
    private const string IslandBorder = "WorkspaceIslandBorderBrush";
    private const string IslandText = "WorkspaceIslandTextBrush";
    private const string Chip = "WorkspaceIslandChipBrush";
    private const string ChipHover = "WorkspaceIslandChipHoverBrush";
    private const string Accent = "WorkspaceAccentBrush";
    private const string Secondary = "WorkspaceSecondaryBrush";
    private static readonly GridLength StretchLength = new(1, GridUnitType.Star);
    private bool rebuildAfterDrag;
    private readonly List<(Button Button, TextBlock Label, string Name)> sendButtons = [];
    private StackPanel? clearConfirmation;
    private Action? confirmClear;

    private void BuildView(bool preserveScroll)
    {
        if (dragging)
        {
            rebuildAfterDrag = true;
            return;
        }
        double previousScroll = preserveScroll ? scroll?.VerticalOffset ?? 0 : 0;
        rebuildAfterDrag = false;
        scroll = null;
        rows.Clear();
        sendButtons.Clear();
        clearConfirmation = null;
        confirmClear = null;
        orderedPaths.Clear();
        scopeLabel = null;
        refreshViewport = null;
        statusText = null;
        statusBanner = null;
        UpdateFrameCorners();
        frame.Child = surface switch
        {
            FloatingShelfSurface.Hand => CreateHand(),
            FloatingShelfSurface.Expanded => CreatePanel(),
            FloatingShelfSurface.Indicator => CreateIndicator(),
            _ => CreateDock()
        };
        if (surface == FloatingShelfSurface.Indicator) UpdateIndicator();
        if (scroll is { } currentScroll && previousScroll > 0)
            currentScroll.Loaded += (_, _) => currentScroll.ChangeView(null, previousScroll, null, disableAnimation: true);
        UpdateFrameBrushes();
        UpdateStatus();
    }

    private void UpdateFrameCorners()
    {
        int radius = surface == FloatingShelfSurface.Indicator ? FloatingShelfIndicator.Radius : 14;
        frame.CornerRadius = surface == FloatingShelfSurface.Hand ? new(radius) :
            left ? new(0, radius, radius, 0) : new(radius, 0, 0, radius);
        frame.BorderThickness = surface == FloatingShelfSurface.Hand ? new(1) :
            left ? new(0, 1, 1, 1) : new(1, 1, 0, 1);
    }

    private void UpdateFrameBrushes()
    {
        bool indicator = surface == FloatingShelfSurface.Indicator;
        frame.Background = Brush(indicator && IndicatorDropping ? "WorkspaceAccentSubtleBrush" :
            hoveringDrop ? Chip : IslandBrush);
        frame.BorderBrush = Brush(hoveringDrop || indicator && (dragNear || pointerInside) ? Accent : IslandBorder);
    }

    private FrameworkElement CreateHand()
    {
        var layout = new Grid { Margin = new Thickness(8, 0, 5, 0), ColumnSpacing = 4 };
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(40) });
        layout.ColumnDefinitions.Add(new() { Width = StretchLength });
        var stack = new Canvas { Width = 40, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < 3; i++)
        {
            var thumbnail = Thumbnail(entries.ElementAtOrDefault(i), 22, 21);
            thumbnail.RenderTransformOrigin = new(0.5, 0.5);
            thumbnail.RenderTransform = new RotateTransform { Angle = (i - 1) * 8 };
            Canvas.SetLeft(thumbnail, i * 8);
            Canvas.SetTop(thumbnail, 3);
            stack.Children.Add(thumbnail);
        }
        layout.Children.Add(stack);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Label(T("拖到这里", "Drop here"), 12);
        title.FontWeight = FontWeights.SemiBold;
        labels.Children.Add(title);
        labels.Children.Add(Label(T("松手加入 · 只记录引用", "Release · references only"), 9, Secondary));
        Grid.SetColumn(labels, 1);
        layout.Children.Add(labels);
        AutomationProperties.SetName(layout, T("手边岛。松手加入，只记录引用，不改动原件。", "Hand island. Drop to add references. Originals stay in place."));
        return layout;
    }

    private FrameworkElement CreateIndicator()
    {
        // Keep this hit surface alive while the pointer is captured, including on a side switch.
        var layout = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        EnablePositioning(layout);
        layout.Tapped += (_, _) => { if (!fixedEdge || !moved) RequestAction(FloatingShelfAction.Expand); };
        return layout;
    }

    private void UpdateIndicator()
    {
        if (frame.Child is not Grid layout) return;
        var state = FloatingShelfIndicator.Resolve(entries.Count, showCount, pointerInside, IndicatorDropping);
        bool contrast = appearance?.HighContrast == true;
        string accent = contrast && IndicatorDropping ? "WorkspaceOnAccentBrush" : Accent;
        layout.Children.Clear();
        AutomationProperties.SetName(layout, IndicatorDropping
            ? T("松手加入文件筐，只记录引用", "Release to add references to the shelf")
            : state.ShowDot
                ? T($"展开悬浮文件筐，{state.Label} 项", $"Expand Floating File Shelf, {state.Label} items")
                : T("展开悬浮文件筐", "Expand Floating File Shelf"));
        if (state.Label is null)
        {
            layout.Children.Add(new Border
            {
                Width = 2.5, Height = pointerInside ? 22 : 18, CornerRadius = new(2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = Brush(pointerInside ? Accent : Secondary),
                Opacity = contrast ? 1 : pointerInside ? .9 : .45
            });
            return;
        }
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Spacing = 4
        };
        if (state.ShowDot)
            stack.Children.Add(new Border { Width = 5, Height = 5, CornerRadius = new(2.5), Background = Brush(accent) });
        var label = Label(state.Label, state.ShowDot ? 11 : 15,
            !state.ShowDot || contrast && IndicatorDropping ? accent : IslandText);
        label.FontWeight = FontWeights.Bold;
        label.TextTrimming = TextTrimming.None;
        label.HorizontalAlignment = HorizontalAlignment.Center;
        Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        stack.Children.Add(new Viewbox { Child = label, StretchDirection = StretchDirection.DownOnly });
        layout.Children.Add(stack);
    }

    private string CloseHint => fixedEdge || entries.Count != 0
        ? T("收起为细条，保留引用", "Collapse to strip and keep references")
        : T("关闭空文件筐", "Close empty shelf");

    private string ClearHint => synchronized
        ? T("清筐并移除主暂存区对应引用", "Clear shelf and matching staging references")
        : T("清筐 · 只移除引用", "Clear shelf · remove references only");

    private FrameworkElement CreateDock()
    {
        var layout = new Grid { Padding = new Thickness(5, 6, 5, 6), RowSpacing = 3 };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = StretchLength });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        if (surface == FloatingShelfSurface.Dock) layout.Tapped += (_, _) => RequestAction(FloatingShelfAction.Expand);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        var pin = ActionButton(pinned ? "\uE77A" : "\uE718", pinned ? T("取消置顶", "Unpin") : T("置顶停靠条", "Pin shelf"), FloatingShelfAction.Pin);
        if (pinned) pin.Foreground = Brush(Accent);
        header.Children.Add(pin);
        header.Children.Add(ActionButton("\uE711", CloseHint, FloatingShelfAction.Close));
        layout.Children.Add(header);

        var tiles = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        if (entries.Count == 0)
        {
            var empty = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Spacing = 5 };
            empty.Children.Add(Icon("\uE896", 19, Secondary));
            empty.Children.Add(Label(T("拖到这里", "Drop here"), 10, Secondary));
            ToolTipService.SetToolTip(empty, T("只记录引用，不改动原件", "Stores references only. Originals stay in place."));
            tiles.Children.Add(empty);
        }
        foreach (var entry in entries.Take(6))
        {
            var tile = Thumbnail(entry, 44, 44);
            ToolTipService.SetToolTip(tile, Description(entry));
            AutomationProperties.SetName(tile, Description(entry));
            WireDragSource(tile, entry.Path, useSelection: true);
            tiles.Children.Add(tile);
        }
        if (entries.Count > 0)
        {
            var count = Label(selection.Count > 0 ? $"{selection.Count}/{entries.Count}" : entries.Count.ToString(), 11, Secondary);
            Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
            count.HorizontalAlignment = HorizontalAlignment.Center;
            tiles.Children.Add(new Border { Width = 44, Height = 26, CornerRadius = new(7), Background = Brush(Chip), Child = count });
        }
        var tileScroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled, Content = tiles };
        Grid.SetRow(tileScroller, 1);
        layout.Children.Add(tileScroller);

        var footer = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        var store = ActionButton("\uE896", T($"存入主暂存区（{SendCount}）", $"Store in main staging ({SendCount})"), FloatingShelfAction.Store, 44);
        var clear = ActionButton("\uE74D", ClearHint, FloatingShelfAction.Clear, 44);
        store.IsEnabled = clear.IsEnabled = entries.Count != 0;
        footer.Children.Add(store);
        footer.Children.Add(clear);
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);

        if (surface == FloatingShelfSurface.Dock)
        {
            var status = StatusBanner();
            status.VerticalAlignment = VerticalAlignment.Bottom;
            status.Margin = new Thickness(0, 0, 0, 3);
            Grid.SetRow(status, 1);
            layout.Children.Add(status);
        }
        return layout;
    }

    private FrameworkElement CreatePanel()
    {
        var layout = new Grid { Padding = new Thickness(8, 6, 8, 8), RowSpacing = 4 };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = StretchLength });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var titleBar = new Grid { ColumnSpacing = 5, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        titleBar.ColumnDefinitions.Add(new() { Width = StretchLength });
        titleBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var title = Label(T("悬浮文件筐", "Floating File Shelf"), 14);
        title.FontWeight = FontWeights.SemiBold;
        EnablePositioning(titleBar);
        titleBar.Children.Add(title);
        var count = scopeLabel = Label("", 11, Secondary);
        count.Tapped += (_, _) => { if (moved) return; selection.Clear(); selectionAnchor = null; UpdateSelection(); };
        ToolTipService.SetToolTip(count, T("点击取消选择", "Click to clear selection"));
        UpdateSelection();
        Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
        Grid.SetColumn(count, 1);
        titleBar.Children.Add(count);
        var pin = ActionButton(pinned ? "\uE77A" : "\uE718", pinned ? T("取消置顶", "Unpin") : T("置顶文件筐", "Pin shelf"), FloatingShelfAction.Pin);
        Grid.SetColumn(pin, 2);
        titleBar.Children.Add(pin);
        if (!fixedEdge)
        {
            var collapse = ActionButton(left ? "\uE76B" : "\uE76C", T("收起为停靠条", "Collapse to dock"), FloatingShelfAction.Collapse);
            Grid.SetColumn(collapse, 3);
            titleBar.Children.Add(collapse);
        }
        var close = ActionButton("\uE711", CloseHint, FloatingShelfAction.Close);
        Grid.SetColumn(close, 4);
        titleBar.Children.Add(close);
        layout.Children.Add(titleBar);

        scroll = CreateVirtualList();
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);

        var footer = new StackPanel { Spacing = 4 };
        if (synchronized)
        {
            var warning = Label(T("同步中 · 移出或清筐也会移除主暂存区的对应引用", "Removing or clearing also removes matching staging references."), 10, Secondary);
            warning.TextWrapping = TextWrapping.Wrap;
            footer.Children.Add(warning);
        }
        footer.Children.Add(StatusBanner());
        clearConfirmation = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        var question = Label(synchronized
            ? T($"清空 {entries.Count} 项引用？主暂存区的对应引用也会移出，原件保留。", $"Clear {entries.Count} references from the shelf and staging? Originals stay in place.")
            : T($"清空 {entries.Count} 项引用？原件保留。", $"Clear {entries.Count} references? Originals stay in place."), 11);
        question.TextWrapping = TextWrapping.Wrap;
        clearConfirmation.Children.Add(question);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var cancel = new Button { Content = T("取消", "Cancel"), Style = (Style)Application.Current.Resources["WorkspaceIslandActionStyle"] };
        var confirm = new Button { Content = T("确认清筐", "Confirm clear"), Style = (Style)Application.Current.Resources["WorkspaceIslandActionStyle"] };
        cancel.Click += (_, _) => FinishClear(false);
        confirm.Click += (_, _) => FinishClear(true);
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        clearConfirmation.Children.Add(actions);
        footer.Children.Add(clearConfirmation);
        var quick = new Grid { ColumnSpacing = 4 };
        for (int i = 0; i < 3; i++) quick.ColumnDefinitions.Add(new() { Width = StretchLength });
        quick.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var rename = LabeledButton(T("批量改名", "Rename"), "\uE8AC", FloatingShelfAction.Rename);
        var convert = LabeledButton(T("格式转换", "Convert"), "\uE8AB", FloatingShelfAction.Convert);
        var copy = LabeledButton(T("复制整理", "Copy"), "\uE8C8", FloatingShelfAction.Copy);
        var clear = ActionButton("\uE74D", ClearHint, FloatingShelfAction.Clear, 28);
        Button[] commands = [rename, convert, copy, clear];
        for (int i = 0; i < commands.Length; i++)
        {
            commands[i].IsEnabled = entries.Count != 0;
            Grid.SetColumn(commands[i], i);
            quick.Children.Add(commands[i]);
        }
        footer.Children.Add(quick);
        var staging = LabeledButton(T("存入主暂存区", "Add to staging"), "\uE896", FloatingShelfAction.Store, primary: true);
        staging.IsEnabled = entries.Count != 0;
        var preset = LabeledButton(T("应用预设", "Apply preset"), "\uE8F1", FloatingShelfAction.Preset);
        preset.IsEnabled = entries.Count != 0;
        var bottom = new Grid { ColumnSpacing = 4 };
        bottom.ColumnDefinitions.Add(new() { Width = StretchLength });
        bottom.ColumnDefinitions.Add(new() { Width = StretchLength });
        Grid.SetColumn(staging, 1);
        bottom.Children.Add(preset);
        bottom.Children.Add(staging);
        footer.Children.Add(bottom);
        UpdateSelection();
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        return layout;
    }

    public void ShowClearConfirmation(Action confirm)
    {
        if (clearConfirmation is null || disposed) return;
        confirmClear = confirm;
        clearConfirmation.Visibility = Visibility.Visible;
    }

    private void FinishClear(bool accepted)
    {
        var callback = confirmClear;
        confirmClear = null;
        if (clearConfirmation is not null) clearConfirmation.Visibility = Visibility.Collapsed;
        if (accepted && callback is not null)
            frame.DispatcherQueue.TryEnqueue(() => { if (!disposed) callback(); });
    }

    private FrameworkElement CreateRow(FloatingShelfEntry entry)
    {
        var content = new Grid { ColumnSpacing = 6, Padding = new Thickness(4, 0, 3, 0) };
        content.ColumnDefinitions.Add(new() { Width = new GridLength(28) });
        content.ColumnDefinitions.Add(new() { Width = StretchLength });
        content.Children.Add(Thumbnail(entry, 28, 28));
        var details = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Opacity = entry.State == FloatingShelfEntryState.Available ? 1 : 0.65 };
        details.Children.Add(Label(Name(entry), 12));
        var meta = new Grid { ColumnSpacing = 4 };
        meta.ColumnDefinitions.Add(new() { Width = StretchLength });
        meta.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        meta.Children.Add(Label(DirectoryLabel(entry), 10, Secondary));
        var size = Label(SizeOrState(entry), 10, Secondary);
        Typography.SetNumeralAlignment(size, FontNumeralAlignment.Tabular);
        Grid.SetColumn(size, 1);
        meta.Children.Add(size);
        details.Children.Add(meta);
        Grid.SetColumn(details, 1);
        content.Children.Add(details);
        ToolTipService.SetToolTip(content, $"{Name(entry)}\n{Description(entry)}");
        AutomationProperties.SetName(content, $"{Name(entry)}，{Description(entry)}");
        content.Tapped += (_, _) => SelectRow(entry.Path);
        WireDragSource(content, entry.Path, useSelection: true);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var folder = ActionButton("\uE8A7", T("打开所在文件夹", "Open containing folder"), FloatingShelfAction.OpenFolder, path: entry.Path);
        var remove = ActionButton("\uE711", synchronized
            ? T("同时移出主暂存区对应引用", "Also remove matching staging reference") : T("移出 · 只移除引用", "Remove reference"), FloatingShelfAction.Remove, path: entry.Path);
        actions.Children.Add(folder);
        actions.Children.Add(remove);
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new() { Width = StretchLength });
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.Children.Add(content);
        Grid.SetColumn(actions, 1);
        layout.Children.Add(actions);
        var row = new Border { Child = layout, Height = 40, CornerRadius = new(7), Background = Brush(selection.Contains(entry.Path) ? Chip : "WorkspaceSplitterRestBrush") };
        row.PointerEntered += (_, _) => { actions.Visibility = Visibility.Visible; row.Background = Brush(ChipHover); };
        row.PointerExited += (_, _) => { actions.Visibility = Visibility.Collapsed; PaintSelection(entry.Path, row); };
        rows.Add((entry.Path, row));
        return row;
    }

    private void SelectRow(string path)
    {
        interact();
        bool control = KeyDown(VirtualKey.Control);
        int from = KeyDown(VirtualKey.Shift) ? orderedPaths.FindIndex(item => PathEquals(item, selectionAnchor)) : -1;
        if (from >= 0)
        {
            if (!control) selection.Clear();
            int to = orderedPaths.FindIndex(item => PathEquals(item, path));
            for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++) selection.Add(orderedPaths[i]);
        }
        else
        {
            FloatingShelfModel.ToggleSelection(selection, path, control);
            selectionAnchor = path;
        }
        UpdateSelection();
    }

    private int SendCount => selection.Count > 0 ? selection.Count : entries.Count;

    private void UpdateSelection()
    {
        if (scopeLabel is not null)
            scopeLabel.Text = selection.Count > 0
                ? T($"已选 {selection.Count} / {entries.Count}", $"{selection.Count} of {entries.Count} selected")
                : T($"全部 {entries.Count} 项", $"All {entries.Count} items");
        foreach (var (button, label, name) in sendButtons)
        {
            label.Text = $"{name} ({SendCount})";
            AutomationProperties.SetName(button, label.Text);
            ToolTipService.SetToolTip(button, label.Text);
        }
        foreach (var row in rows) PaintSelection(row.Path, row.Row);
    }

    private void PaintSelection(string path, Border row) => row.Background = Brush(selection.Contains(path) ? Chip : "WorkspaceSplitterRestBrush");
    private static bool KeyDown(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private TextBlock Label(string text, double fontSize, string brush = IslandText) => new()
    {
        Text = text, FontSize = fontSize, Foreground = Brush(brush), TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    private FontIcon Icon(string glyph, double size, string? brush = IslandText)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size };
        if (brush is not null) icon.Foreground = Brush(brush);
        return icon;
    }

    private Button ActionButton(string glyph, string label, FloatingShelfAction command, double width = 24, string? path = null)
    {
        var button = CreateButton(label, command, path);
        button.Width = width;
        button.Padding = new Thickness(0);
        button.Content = Icon(glyph, 12, brush: null);
        return button;
    }

    private Button LabeledButton(string label, string glyph, FloatingShelfAction command, bool primary = false)
    {
        var button = CreateButton(label, command, path: null, primary);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(4, 0, 4, 0);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        content.Children.Add(Icon(glyph, 11, primary ? "WorkspaceOnAccentBrush" : IslandText));
        var caption = Label(label, 11, primary ? "WorkspaceOnAccentBrush" : IslandText);
        content.Children.Add(caption);
        sendButtons.Add((button, caption, label));
        button.Content = content;
        return button;
    }

    private static string Name(FloatingShelfEntry entry)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Path));
        return string.IsNullOrEmpty(name) ? entry.Path : FileDisplay.Name(name, entry.IsFolder);
    }

    private static string DirectoryLabel(FloatingShelfEntry entry) => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.Path)) ?? entry.Path;

    private static string Description(FloatingShelfEntry entry) => $"{DirectoryLabel(entry)} · {SizeOrState(entry)}";

    private static string SizeOrState(FloatingShelfEntry entry) => entry.State switch
    {
        FloatingShelfEntryState.Moved => T("已移动", "Moved"),
        FloatingShelfEntryState.Unavailable => T("无法访问", "Unavailable"),
        _ when entry.Size is long bytes => FileDisplay.Size(bytes),
        _ when entry.IsFolder => T("文件夹", "Folder"),
        _ => T("大小未知", "Size unknown")
    };

    private Button CreateButton(string label, FloatingShelfAction command, string? path, bool primary = false)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources[primary ? "WorkspaceToolbarAccentStyle" : "WorkspaceIslandActionStyle"],
            MinWidth = 0, MinHeight = 0, Height = 26, CornerRadius = new(7),
            Foreground = Brush(primary ? "WorkspaceOnAccentBrush" : pinned && command == FloatingShelfAction.Pin ? Accent : IslandText),
            Background = Brush(primary ? Accent : Chip)
        };
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => RequestAction(command, path);
        return button;
    }

    private Border StatusBanner()
    {
        statusText = Label("", 10);
        statusText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetLiveSetting(statusText, AutomationLiveSetting.Polite);
        return statusBanner = new Border
        {
            Padding = new Thickness(3), CornerRadius = new(6), Background = Brush(Chip), Child = statusText, IsHitTestVisible = false
        };
    }

    private void UpdateStatus()
    {
        if (statusText is null || statusBanner is null) return;
        statusText.Text = feedback ?? string.Empty;
        statusBanner.Visibility = string.IsNullOrEmpty(feedback) ? Visibility.Collapsed : Visibility.Visible;
    }

    private Border Thumbnail(FloatingShelfEntry? entry, int width, int height)
    {
        FileCategoryCatalog.ByExtension.TryGetValue(entry is null ? "" : Path.GetExtension(entry.Path).TrimStart('.'), out var type);
        var (glyph, brush) = (entry is { IsFolder: true } ? 1 : type.IconTone) switch
        {
            1 => ("\uE8B7", "WorkspaceCategoryFolderBrush"),
            2 => (type.IconGlyph, "WorkspaceCategoryImageBrush"),
            3 => (type.IconGlyph, "WorkspaceCategoryDocumentBrush"),
            4 => (type.IconGlyph, "WorkspaceCategoryMediaBrush"),
            5 => (type.IconGlyph, "WorkspaceCategoryArchiveBrush"),
            _ => ("\uE8A5", Secondary)
        };
        var icon = Icon(glyph, height > 28 ? 20 : 12, brush);
        var content = new Border { Child = icon, CornerRadius = new(6), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        var tile = new Border
        {
            Width = width, Height = height, CornerRadius = new(7), BorderThickness = new(1),
            Background = Brush(Chip), BorderBrush = Brush(IslandBorder), Child = content,
            Opacity = entry is { State: not FloatingShelfEntryState.Available } ? 0.53 : 1
        };
        if (appearance?.HighContrast != true && brush != Secondary && Brush(brush) is SolidColorBrush tone)
        {
            tile.Background = new SolidColorBrush(tone.Color) { Opacity = 0.16 };
        }
        if (entry is { State: FloatingShelfEntryState.Available } source && thumbnails.CanLoad(source))
        {
            tile.Loaded += async (_, _) =>
            {
                var image = await thumbnails.LoadAsync(source);
                if (image is not null && tile.IsLoaded)
                    content.Background = new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill };
                icon.Visibility = content.Background is null ? Visibility.Visible : Visibility.Collapsed;
            };
        }
        return tile;
    }
}
