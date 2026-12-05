using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.App.Controls;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Features.Search;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.FloatingSearch;

public sealed record LauncherRow(
    LauncherItem Item,
    bool Pinned,
    string Prefix,
    string Difference,
    string Suffix,
    string Number,
    bool SearchHit,
    LauncherQuickKind QuickKind = LauncherQuickKind.None,
    string? ActionValue = null) : System.ComponentModel.INotifyPropertyChanged
{
    private string slotNumber = Number;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public Visibility Indicator { get; private set; } = Visibility.Collapsed;
    public Visibility NumberVisibility => slotNumber.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Gold => Pinned ? Visibility.Visible : Visibility.Collapsed;
    public bool IsCalculator => QuickKind == LauncherQuickKind.Calculator;
    public bool IsQuickPath => QuickKind == LauncherQuickKind.QuickPath;
    public Visibility StarVisibility => IsCalculator ? Visibility.Collapsed : Visibility.Visible;
    public string BadgeText => Settings.InterfaceText.Get("常用", "Pinned");
    internal void MarkSelected(bool value)
    {
        Indicator = value ? Visibility.Visible : Visibility.Collapsed;
        PropertyChanged?.Invoke(this, new(nameof(Indicator)));
    }
    internal void UpdateSlot(int index)
    {
        var next = index is >= 0 and < 9 ? $"Alt+{index + 1}" : "";
        if (string.Equals(slotNumber, next, StringComparison.Ordinal)) return;
        slotNumber = next;
        PropertyChanged?.Invoke(this, new(nameof(SlotDigit)));
        PropertyChanged?.Invoke(this, new(nameof(SlotDigitVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(NumberVisibility)));
    }
    public string Name => Item.Name;
    public string ShortName => StripProgramExtension(Item.Name);
    public string SlotDigit => slotNumber.StartsWith("Alt+", StringComparison.Ordinal) ? slotNumber[4..] : "";
    public Visibility SlotDigitVisibility => SlotDigit.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string RelativeTime => FormatRelativeTime(Item.File.Modified);
    public string Detail => IsCalculator ? (ActionValue ?? Item.Name) : (Item.Target is null ? Item.Path : Item.Path + "\n" + Item.Target);
    public string Glyph => IsCalculator ? "\uE8EF" : Item.File.IsFolder ? "\uE8B7" : "\uE8A5";
    public string Star => Pinned ? "\uE735" : "\uE734";
    public string StarName => Settings.InterfaceText.Get(Pinned ? "取消收藏" : "收藏", Pinned ? "Unpin" : "Pin");
    public Visibility Badge => !IsCalculator && Pinned && SearchHit ? Visibility.Visible : Visibility.Collapsed;

    private static string StripProgramExtension(string name)
    {
        var ext = Path.GetExtension(name);
        return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".msi", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(name)
            : name;
    }

    private static string FormatRelativeTime(DateTimeOffset? value)
    {
        if (value is not { } modified) return "";
        var local = modified.ToLocalTime();
        var now = DateTimeOffset.Now;
        var span = now - local;
        if (span.TotalMinutes < 1) return Settings.InterfaceText.Get("刚刚", "Just now");
        if (span.TotalMinutes < 60) return Settings.InterfaceText.Get($"{(int)span.TotalMinutes} 分钟前", $"{(int)span.TotalMinutes}m ago");
        if (local.Date == now.Date) return Settings.InterfaceText.Get($"今天 {local:HH:mm}", $"Today {local:HH:mm}");
        if (local.Date == now.Date.AddDays(-1)) return Settings.InterfaceText.Get($"昨天 {local:HH:mm}", $"Yesterday {local:HH:mm}");
        return local.Year == now.Year ? local.ToString("MM-dd") : local.ToString("yyyy-MM-dd");
    }
}

public sealed class LauncherSection(string title, LauncherRow[] items, bool favorites)
{
    public string Title => title;
    public IReadOnlyList<LauncherRow> Items => items;
    public string EmptyHint => items.Length != 0 ? "" : favorites ? "可直接拖入程序或快捷方式" : "暂无记录";
    public Visibility AddVisibility => favorites ? Visibility.Visible : Visibility.Collapsed;
}

public sealed partial class LauncherWindow : Window
{
    private static readonly LauncherFilter[] Filters = Enum.GetValues<LauncherFilter>();
    private readonly LauncherSearch search;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, WriteableBitmap> icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<WriteableBitmap?>> iconLoads = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task loaded;
    private Task<LauncherItem[]>? shortcuts;
    private CancellationTokenSource? query, retention;
    private LauncherFilter filter;
    private LauncherRow? selected;
    private LauncherRow[] favorites = [], recentRows = [], currentRows = [];
    private ObservableCollection<LauncherRow> favoriteCollection = [];
    private LauncherRow? draggedFavorite;
    private SoftwareBitmap? emptyDragPreview;
    private const string FavoriteDragFormat = "FileKite.PinnedReorder";
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer footerToastTimer;
    private int gridColumns = 8;
    private bool home;
    private bool visible, previewing, released, picking, selecting;
    private Flyout ScopeFlyout => (Flyout)FilterButton.Flyout;
    internal static string FilterLabel(LauncherFilter value) => value switch
    {
        LauncherFilter.Applications => Settings.InterfaceText.Get("应用与可执行", "Apps & executables"),
        LauncherFilter.All => Settings.InterfaceText.Get("全部", "All"),
        LauncherFilter.Documents => Settings.InterfaceText.Get("文档", "Documents"),
        LauncherFilter.Images => Settings.InterfaceText.Get("图片", "Images"),
        LauncherFilter.Media => Settings.InterfaceText.Get("音视频", "Audio & video"),
        LauncherFilter.Archives => Settings.InterfaceText.Get("压缩包", "Archives"),
        _ => Settings.InterfaceText.Get("文件夹", "Folders")
    };

    internal LauncherWindow(LauncherSearch search)
    {
        this.search = search;
        InitializeComponent();
        footerToastTimer = DispatcherQueue.CreateTimer();
        footerToastTimer.Interval = TimeSpan.FromMilliseconds(1850);
        footerToastTimer.IsRepeating = false;
        footerToastTimer.Tick += (_, _) => ClearFooterFeedback();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ConfigureFrame(hwnd);
        ConfigureScopeMenu();
        for (int i = 0; i < 9; i++)
        {
            int slot = i;
            var accelerator = new KeyboardAccelerator { Key = (VirtualKey)((int)VirtualKey.Number1 + i), Modifiers = VirtualKeyModifiers.Menu };
            accelerator.Invoked += async (_, e) =>
            {
                if (!home || ScopeFlyout.IsOpen || slot >= favorites.Length) return;
                e.Handled = true;
                await ActAsync(favorites[slot], "open");
            };
            Surface.KeyboardAccelerators.Add(accelerator);
        }
        Surface.AddHandler(UIElement.DragOverEvent, new DragEventHandler(DragPrograms), true);
        Surface.AddHandler(UIElement.DropEvent, new DragEventHandler(DropPrograms), true);
        loaded = search.LoadAsync();
        App.Preferences.Changed += ThemeChanged;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged += MainThemeChanged;
        Activated += Deactivated;
        AppWindow.Closing += (_, e) => { if (!released) { e.Cancel = true; HideSearch(); } };
    }

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    private void ThemeChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyTheme);
    private void MainThemeChanged(FrameworkElement sender, object args) => ApplyTheme();
    private void ApplyTheme()
    {
        if (released) return;
        Surface.RequestedTheme = WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        Title = T("纸鸢 · 悬浮搜索", "FileKite · Quick Search");
        Query.PlaceholderText = T("搜索文件、文件夹、应用，或输入路径/算式...", "Search files, apps, paths, or math...");
        ToolTipService.SetToolTip(SearchDragIcon, T("拖动顶栏可移动窗口", "Drag top bar to move window"));
        FavoritesHeading.Text = T("常用软件", "Pinned apps");
        FavShortcutHint.Text = T("Alt + 1~9 启动 · 拖动排序", "Alt + 1~9 · Drag to reorder");
        AddProgramBtn.Content = T("+ 添加程序", "+ Add app");
        FavoritesEmpty.Text = T("可直接拖入程序或快捷方式，或点击右上角「+ 添加程序」", "Drop apps or shortcuts here, or click \"+ Add app\"");
        RecentHeading.Text = T("最近启动", "Recent launches");
        RecentEmpty.Text = T("暂无最近启动记录", "No recent launches yet");
        UpdateFooterActionLabels();
        FooterPreviewLabel.Text = T("预览", "Preview");
        FooterMoreLabel.Text = T("更多", "More");
        FilterName.Text = FilterLabel(filter);
        FilterButton.ItemsSource = Filters.Select(value => new SelectionOption((int)value, FilterLabel(value))).ToArray();
        Settings.AppIconAssets.SetImage(Brand, App.Preferences.Current.AppIcon);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        int dark = Surface.RequestedTheme == ElementTheme.Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    private MenuFlyout? activeMenu;
    private bool menuOpen;

    private async void Deactivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
    {
        if (!visible || picking || menuOpen || draggedFavorite != null || e.WindowActivationState != WindowActivationState.Deactivated) return;
        // Allow a drag initiated in Explorer to reach the target before retiring it on focus loss.
        while (visible && !released && GetAsyncKeyState(1) < 0) await Task.Delay(100);
        if (visible && !picking && !menuOpen && draggedFavorite == null && GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(this)) HideSearch();
    }

    internal void ShowSearch()
    {
        retention?.Cancel();
        visible = true;
        ApplyFilter(App.Preferences.Current.LauncherDefault);
        ApplyTheme();
        Query.Text = "";
        FitWindow();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.Show();
        Activate();
        SetForegroundWindow(hwnd);
        Query.Focus(FocusState.Programmatic);
        StartQuery();
    }

    private void FavoritesGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        int cols = Math.Max(4, (int)Math.Floor(e.NewSize.Width / 78d));
        gridColumns = cols;
        if (FavoritesGrid.ItemsPanelRoot is ItemsWrapGrid wrap)
            wrap.ItemWidth = Math.Floor((e.NewSize.Width - 2) / cols);
    }

    private void PathLabel_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSelectedPath();

    internal event Action? Released;
    internal void HideSearch()
    {
        if (!visible) return;
        visible = false;
        EndFavoriteDrag();
        ClearFooterFeedback();
        if (ScopeFlyout.IsOpen) ScopeFlyout.Hide();
        CloseActions();
        query?.Cancel();
        if (previewing && Surface.XamlRoot is { } root)
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                if (popup.Child is ContentDialog dialog) dialog.Hide(); else popup.IsOpen = false;
        Results.ItemsSource = null;
        FavoritesGrid.ItemsSource = null;
        RecentList.ItemsSource = null;
        favoriteCollection = [];
        favorites = recentRows = currentRows = [];
        selected = null;
        shortcuts = null;
        icons.Clear();
        AppWindow.Hide();
        _ = Task.Run(() => App.Index?.ReleaseIdleMemory());
        _ = RetireAsync();
    }

    private async Task RetireAsync()
    {
        using var delay = new CancellationTokenSource();
        retention = delay;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1800), delay.Token);
            if (!visible && !released) Release();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested) { }
        finally { if (retention == delay) retention = null; }
    }

    internal void Release()
    {
        if (released) return;
        released = true;
        visible = false;
        EndFavoriteDrag();
        footerToastTimer.Stop();
        if (ScopeFlyout.IsOpen) ScopeFlyout.Hide();
        retention?.Cancel();
        query?.Cancel();
        lifetime.Cancel();
        emptyDragPreview?.Dispose();
        App.Preferences.Changed -= ThemeChanged;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged -= MainThemeChanged;
        Results.ItemsSource = null;
        FavoritesGrid.ItemsSource = null;
        RecentList.ItemsSource = null;
        favoriteCollection = [];
        favorites = recentRows = currentRows = [];
        selected = null;
        shortcuts = null;
        CloseActions();
        activeMenu = null;
        icons.Clear();
        Content = null;
        Close();
        Released?.Invoke();
    }

    private void QueryChanged(object sender, TextChangedEventArgs e) { if (visible) StartQuery(); }
    private void StartQuery()
    {
        EndFavoriteDrag();
        query?.Cancel();
        CloseActions();
        ClearFooterFeedback();
        Select(null);
        Results.ItemsSource = null;
        FavoritesGrid.ItemsSource = null;
        RecentList.ItemsSource = null;
        favoriteCollection = [];
        favorites = recentRows = currentRows = [];
        home = string.IsNullOrWhiteSpace(Query.Text);
        HomePanel.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        ResultsHost.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = "";
        Refresh();
    }

    private async void Refresh()
    {
        query?.Cancel();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        query = cancel;
        try
        {
            await loaded.WaitAsync(cancel.Token);
            if (home)
            {
                var history = await search.HomeAsync(cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                favorites = Rows(history.Favorites, true, false);
                recentRows = Rows(history.Recent, false, false);
                var prior = selected?.Item.Path;
                currentRows = [.. favorites, .. recentRows];
                favoriteCollection = new ObservableCollection<LauncherRow>(favorites);
                FavoritesGrid.ItemsSource = favoriteCollection;
                RecentList.ItemsSource = recentRows;
                FavCountText.Text = favorites.Length.ToString();
                FavCountBadge.Visibility = favorites.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                FavShortcutHint.Visibility = favorites.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                FavoritesGrid.Visibility = favorites.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                FavoritesEmpty.Visibility = favorites.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RecentList.Visibility = recentRows.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                RecentEmpty.Visibility = recentRows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                HomePanel.Visibility = Visibility.Visible;
                ResultsHost.Visibility = Visibility.Collapsed;
                FitWindow();
                Choose(currentRows.FirstOrDefault(r => string.Equals(r.Item.Path, prior, StringComparison.OrdinalIgnoreCase)) ?? currentRows.FirstOrDefault());
                return;
            }
            var text = Query.Text;
            var quick = LauncherQuickInput.TryEvaluate(text);
            var quickRow = BuildQuickRow(quick);
            if (quickRow is not null)
            {
                Show([], quickRow);
                if (quick!.Kind == LauncherQuickKind.Calculator) return;
            }
            await Task.Delay(70, cancel.Token);
            shortcuts ??= Task.Run(() => LauncherShortcuts.Discover(lifetime.Token), lifetime.Token);
            var links = await shortcuts.WaitAsync(cancel.Token);
            var result = await search.QueryAsync(text, filter, links, App.Preferences.Current, provisional =>
            {
                // History alone can omit a just-unpinned file while its index lookup is in flight.
                if (selected is null || selected == quickRow || provisional.Any(i => string.Equals(i.Path, selected.Item.Path, StringComparison.OrdinalIgnoreCase)))
                    Show(provisional, quickRow);
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Show(result.Items, quickRow);
            if (result.Partial) { await Task.Delay(1200, cancel.Token); Refresh(); }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) { if (visible && !cancel.IsCancellationRequested) Status.Text = error.Message; }
        finally { if (query == cancel) query = null; }

        void Show(LauncherItem[] items, LauncherRow? leading)
        {
            if (cancel.IsCancellationRequested) return;
            var path = selected?.Item.Path;
            var filtered = leading is { IsQuickPath: true }
                ? items.Where(i => !string.Equals(i.Path, leading.Item.Path, StringComparison.OrdinalIgnoreCase)).ToArray()
                : items;
            var body = Rows(filtered, false, true);
            var rows = leading is null ? body : [leading, .. body];
            HomePanel.Visibility = Visibility.Collapsed;
            ResultsHost.Visibility = Visibility.Visible;
            Results.ItemsSource = currentRows = rows;
            FitWindow();
            Choose(rows.FirstOrDefault(r => string.Equals(r.Item.Path, path, StringComparison.OrdinalIgnoreCase)) ?? rows.FirstOrDefault());
            Status.Text = rows.Length == 0 ? T("没有匹配的项目", "No matching items") : "";
        }
    }

    private LauncherRow? BuildQuickRow(LauncherQuickResult? quick)
    {
        if (quick is null) return null;
        if (quick.Kind == LauncherQuickKind.Calculator)
        {
            var fakeFile = new SearchFile($"= {quick.Value}", false, null, null);
            var item = new LauncherItem(fakeFile);
            return new LauncherRow(
                item,
                Pinned: false,
                Prefix: $"{quick.ExpressionOrPath}  ·  ",
                Difference: T("回车复制结果", "Enter to copy"),
                Suffix: "",
                Number: "",
                SearchHit: true,
                QuickKind: LauncherQuickKind.Calculator,
                ActionValue: quick.Value);
        }
        var path = quick.Value;
        var file = new SearchFile(path, quick.IsFolder, null, null);
        var displayName = Path.GetFileName(path.TrimEnd('\\'));
        if (string.IsNullOrEmpty(displayName)) displayName = path;
        var parent = Path.GetDirectoryName(path.TrimEnd('\\')) ?? path;
        return new LauncherRow(
            new LauncherItem(file),
            Pinned: search.IsPinned(path),
            Prefix: quick.IsFolder ? T("快速打开目录 · ", "Open folder · ") : T("快速打开文件 · ", "Open file · "),
            Difference: displayName,
            Suffix: parent.Length > 0 && !string.Equals(parent, displayName, StringComparison.OrdinalIgnoreCase) ? $"  ({parent})" : "",
            Number: "",
            SearchHit: true,
            QuickKind: LauncherQuickKind.QuickPath,
            ActionValue: path);
    }

    private void FavoritesGrid_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        draggedFavorite = e.Items.FirstOrDefault() as LauncherRow;
        if (draggedFavorite == null) { e.Cancel = true; return; }
        e.Data.SetData(FavoriteDragFormat, "1");
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void Favorite_DragStarting(UIElement sender, DragStartingEventArgs e)
    {
        // Replace the native tile snapshot at the source, including before the first DragOver
        // and while the pointer crosses an area that does not accept drops.
        emptyDragPreview ??= new SoftwareBitmap(BitmapPixelFormat.Bgra8, 1, 1, BitmapAlphaMode.Premultiplied);
        e.AllowedOperations = DataPackageOperation.Move;
        e.DragUI.SetContentFromSoftwareBitmap(emptyDragPreview);
    }

    private void FavoritesGrid_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => EndFavoriteDrag();

    private void EndFavoriteDrag()
    {
        draggedFavorite = null;
        FavoriteInsertionLine.Visibility = Visibility.Collapsed;
    }

    private void Favorites_DragLeave(object sender, DragEventArgs e) => FavoriteInsertionLine.Visibility = Visibility.Collapsed;

    // Use realized tile bounds so wrapped rows, scrolling and window resizing share the same drop geometry.
    private int UpdateFavoriteInsertion(Windows.Foundation.Point point)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= FavoritesGrid.ActualWidth || point.Y >= FavoritesGrid.ActualHeight ||
            FavoritesGrid.ItemsPanelRoot is not ItemsWrapGrid wrap)
        {
            FavoriteInsertionLine.Visibility = Visibility.Collapsed;
            return -1;
        }
        int slot = -1;
        double lineX = 0, top = 0, bottom = 0;
        for (int i = Math.Max(0, wrap.FirstVisibleIndex); i <= wrap.LastVisibleIndex; i++)
        {
            if (FavoritesGrid.ContainerFromIndex(i) is not GridViewItem tile) continue;
            var bounds = tile.TransformToVisual(FavoriteDropHost).TransformBounds(new(0, 0, tile.ActualWidth, tile.ActualHeight));
            if (point.Y < bounds.Top - tile.Margin.Top || point.Y >= bounds.Bottom + tile.Margin.Bottom) continue;
            bool before = point.X < bounds.Left + bounds.Width / 2;
            slot = before ? i : i + 1;
            lineX = before ? bounds.Left - 2 : bounds.Right + 2;
            top = Math.Max(0, bounds.Top + 5);
            bottom = Math.Min(FavoritesGrid.ActualHeight, bounds.Bottom - 5);
            if (before || point.X < bounds.Right + tile.Margin.Right) break;
        }
        if (slot >= 0 && bottom > top)
        {
            Canvas.SetLeft(FavoriteInsertionLine, Math.Clamp(lineX - 1.5, 0, Math.Max(0, FavoritesGrid.ActualWidth - 3)));
            Canvas.SetTop(FavoriteInsertionLine, top);
            FavoriteInsertionLine.Height = bottom - top;
            FavoriteInsertionLine.Visibility = Visibility.Visible;
            return slot;
        }
        FavoriteInsertionLine.Visibility = Visibility.Collapsed;
        return -1;
    }

    private async Task MoveFavoriteAsync(LauncherRow row, int slot)
    {
        int from = favoriteCollection.IndexOf(row);
        int to = slot > from ? slot - 1 : slot;
        if (from < 0 || slot < 0 || to == from || to >= favoriteCollection.Count) return;
        favoriteCollection.Move(from, to);
        var ordered = favoriteCollection.ToArray();
        for (int i = 0; i < ordered.Length; i++)
            ordered[i].UpdateSlot(i);
        favorites = ordered;
        currentRows = [.. favorites, .. recentRows];
        var paths = ordered.Select(r => r.Item.Path).ToArray();
        try
        {
            await search.ReorderPinnedAsync(paths);
            if (visible) FlashFooterFeedback(T("已更新常用排序 ✓", "Pinned order updated ✓"));
        }
        catch (Exception error)
        {
            if (visible) { StartQuery(); Status.Text = error.Message; }
        }
    }

    private LauncherRow[] Rows(LauncherItem[] items, bool favorites, bool hits)
    {
        var labels = LauncherCatalog.ParentLabels(items);
        var peers = items.GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        return items.Select((item, i) =>
        {
            var label = labels[i];
            var part = peers[item.Name].Length > 1 ? item.Parent.Split('\\', StringSplitOptions.RemoveEmptyEntries).Reverse()
                .FirstOrDefault(p => label.Contains(p, StringComparison.OrdinalIgnoreCase) && peers[item.Name].Any(other =>
                    !other.Parent.Split('\\').Contains(p, StringComparer.OrdinalIgnoreCase))) : null;
            int at = part is null ? -1 : label.LastIndexOf(part, StringComparison.OrdinalIgnoreCase);
            return new LauncherRow(item, search.IsPinned(item.Path), at < 0 ? label : label[..at], part ?? "",
                at < 0 ? "" : label[(at + part!.Length)..], favorites && i < 9 ? $"Alt+{i + 1}" : "", hits);
        }).ToArray();
    }

    internal static string CompactPath(string path, int budget)
    {
        if (path.Length <= budget) return path;
        var root = Path.GetPathRoot(path) ?? "";
        var tail = path[(path.Length - Math.Max(12, budget - root.Length - 2))..];
        int split = tail.IndexOf('\\');
        if (split >= 0 && tail.Length - split > 12) tail = tail[(split + 1)..];
        return root + @"…\" + tail;
    }

    private void Select(LauncherRow? row)
    {
        selected?.MarkSelected(false);
        selected = row;
        row?.MarkSelected(true);
        UpdateSelectedPath();
        UpdateFooterActionLabels();
    }

    private void UpdateSelectedPath()
    {
        if (selected is { IsCalculator: true })
        {
            PathLabel.Text = T("按 Enter 复制计算结果 · Esc 关闭", "Press Enter to copy result · Esc to close");
            ToolTipService.SetToolTip(PathLabel, selected.ActionValue);
            return;
        }
        PathLabel.Text = CompactPath(selected?.Item.Path ?? "", (int)Math.Max(18, PathLabel.ActualWidth / 6));
        ToolTipService.SetToolTip(PathLabel, selected?.Item.Path);
    }

    private void UpdateFooterActionLabels()
    {
        FooterOpenLabel.Text = selected switch
        {
            { IsCalculator: true } => T("复制", "Copy"),
            { IsQuickPath: true, Item.File.IsFolder: true } => T("打开目录", "Open folder"),
            _ => T("打开", "Open")
        };
        bool fileRow = selected is not null && !selected.IsCalculator;
        FooterPreviewButton.IsEnabled = fileRow;
        MoreButton.IsEnabled = fileRow;
    }

    private void FlashFooterFeedback(string message, string? accessibilityText = null)
    {
        AutomationProperties.SetHelpText(PathLabel, accessibilityText ?? message);
        FooterToastText.Text = message;
        PathLabel.Visibility = Visibility.Collapsed;
        FooterToast.Visibility = Visibility.Visible;
        WorkspaceMotion.PlayPopBounce(FooterToast, 1.06f);
        footerToastTimer.Stop();
        footerToastTimer.Start();
    }

    private void ClearFooterFeedback()
    {
        footerToastTimer.Stop();
        if (FooterToast is not null) FooterToast.Visibility = Visibility.Collapsed;
        if (PathLabel is not null) PathLabel.Visibility = Visibility.Visible;
    }
    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && e.AddedItems.FirstOrDefault() is LauncherRow row) Choose(row);
    }
    private void FavoriteSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && e.AddedItems.FirstOrDefault() is LauncherRow row) Choose(row);
    }
    private void RecentSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && e.AddedItems.FirstOrDefault() is LauncherRow row) Choose(row);
    }
    private void Choose(LauncherRow? row)
    {
        selecting = true;
        if (home)
        {
            bool inFav = row is not null && Array.IndexOf(favorites, row) >= 0;
            bool inRecent = !inFav && row is not null && Array.IndexOf(recentRows, row) >= 0;
            FavoritesGrid.SelectedItem = inFav ? row : null;
            RecentList.SelectedItem = inRecent ? row : null;
            if (inFav) FavoritesGrid.ScrollIntoView(row);
            else if (inRecent) RecentList.ScrollIntoView(row);
        }
        else
        {
            Results.SelectedItem = row;
            if (row is not null) Results.ScrollIntoView(row);
        }
        Select(row);
        selecting = false;
        UpdateGlideHighlight(row);
    }

    private void UpdateGlideHighlight(LauncherRow? row)
    {
        if (home)
        {
            ResultsGlidePill.Visibility = Visibility.Collapsed;
            SyncGlidePill(RecentList, RecentHost, RecentGlidePill, RecentGlideTransform, row is not null && Array.IndexOf(recentRows, row) >= 0 ? row : null);
        }
        else
        {
            RecentGlidePill.Visibility = Visibility.Collapsed;
            SyncGlidePill(Results, ResultsHost, ResultsGlidePill, ResultsGlideTransform, row);
        }
    }

    private void SyncGlidePill(ListView list, FrameworkElement host, Border pill, TranslateTransform transform, LauncherRow? row)
    {
        if (row is null || host.Visibility != Visibility.Visible)
        {
            pill.Visibility = Visibility.Collapsed;
            return;
        }
        void MoveToRow()
        {
            if (list.ContainerFromItem(row) is not FrameworkElement container || container.ActualHeight <= 0)
            {
                pill.Visibility = Visibility.Collapsed;
                return;
            }
            try
            {
                var pt = container.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(0, 0));
                if (pt.Y < -2 || pt.Y > host.ActualHeight)
                {
                    pill.Visibility = Visibility.Collapsed;
                    return;
                }
                bool firstShow = pill.Visibility != Visibility.Visible;
                pill.Visibility = Visibility.Visible;
                if (firstShow || !Controls.WorkspaceMotion.Enabled)
                {
                    transform.Y = pt.Y;
                }
                else
                {
                    var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                    var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                    {
                        To = pt.Y,
                        Duration = TimeSpan.FromMilliseconds(165),
                        EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                    };
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, transform);
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Y");
                    sb.Children.Add(anim);
                    sb.Begin();
                }
            }
            catch (Exception) { }
        }
        if (list.ContainerFromItem(row) is FrameworkElement) MoveToRow();
        else DispatcherQueue.TryEnqueue(MoveToRow);
    }

    private void LoadIcon(object sender, RoutedEventArgs e) => SetIcon((Image)sender);
    private void IconRowChanged(FrameworkElement sender, DataContextChangedEventArgs e) => SetIcon((Image)sender);
    private async void SetIcon(Image image)
    {
        if (!visible || image.DataContext is not LauncherRow row || row.IsCalculator) { image.Source = null; return; }
        var path = row.Item.Path;
        try
        {
            if (!icons.TryGetValue(path, out var source))
            {
                image.Source = null;
                if (!iconLoads.TryGetValue(path, out var pending)) iconLoads[path] = pending = ReadIconAsync(path);
                try { source = await pending; }
                finally
                {
                    if (iconLoads.TryGetValue(path, out var current) && current == pending) iconLoads.Remove(path);
                }
                if (source == null || !visible || !ReferenceEquals(image.DataContext, row)) return;
            }
            image.Source = source;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is COMException or IOException) { App.LogWarning("Launcher.Icon", error); }
    }

    private async Task<WriteableBitmap?> ReadIconAsync(string path)
    {
        var data = await Task.Run(() => ShellFileIcon.Read(path), lifetime.Token);
        if (data == null || !visible) return null;
        var bitmap = new WriteableBitmap(data.Width, data.Height);
        using (var bytes = bitmap.PixelBuffer.AsStream()) bytes.Write(data.Bgra);
        bitmap.Invalidate();
        if (icons.Count >= 128) icons.Clear();
        icons[path] = bitmap;
        return bitmap;
    }

    private void ConfigureScopeMenu()
    {
        FilterButton.ItemsSource = Filters.Select(value => new SelectionOption((int)value, FilterLabel(value))).ToArray();
        var menu = ScopeFlyout;
        var optionStyle = (Style)Surface.Resources["ScopeChoice"];
        menu.ShouldConstrainToRootBounds = false;
        menu.Opening += (_, _) =>
        {
            var choices = (ListView)menu.Content;
            choices.ItemContainerStyle = optionStyle;
            var work = ScreenWorkArea(DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest));
            var bottom = FilterButton.TransformToVisual(Surface).TransformPoint(new Windows.Foundation.Point(0, FilterButton.ActualHeight)).Y;
            double available = (work.Y + work.Height - AppWindow.Position.Y) / Surface.XamlRoot.RasterizationScale - bottom;
            // Leave room for the presenter padding and shadow at the bottom of the display.
            choices.MaxHeight = Math.Max(0, available - 24);
        };
        menu.Closed += (_, _) => { if (visible && !released) Query.Focus(FocusState.Programmatic); };
        FilterButton.SelectionCommitted += (_, _) => SetFilter((LauncherFilter)FilterButton.SelectedValue);
    }

    private void ApplyFilter(LauncherFilter value)
    {
        filter = value;
        FilterButton.SelectedValue = (int)value;
        FilterName.Text = FilterLabel(value);
    }

    private void SetFilter(LauncherFilter value)
    {
        ApplyFilter(value);
        Query.Focus(FocusState.Programmatic);
        StartQuery();
    }
    private async void PickPrograms(object sender, RoutedEventArgs e)
    {
        picking = true;
        try
        {
            var picker = new FileOpenPicker();
            foreach (var ext in LauncherSearch.ProgramExtensions) picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) await AddPrograms(files.Select(f => f.Path));
        }
        catch (Exception error) { if (!released) Status.Text = error.Message; }
        finally { picking = false; if (visible) { Activate(); Query.Focus(FocusState.Programmatic); } }
    }
    internal async Task AddPrograms(IEnumerable<string> paths)
    {
        await loaded;
        await search.AddProgramsAsync(paths);
        if (visible) { Query.Text = ""; StartQuery(); }
    }
    private void DragPrograms(object sender, DragEventArgs e)
    {
        if (draggedFavorite != null && e.DataView.Contains(FavoriteDragFormat))
        {
            int slot = UpdateFavoriteInsertion(e.GetPosition(FavoriteDropHost));
            e.DragUIOverride.IsContentVisible = false;
            e.DragUIOverride.IsCaptionVisible = false;
            e.DragUIOverride.IsGlyphVisible = false;
            e.AcceptedOperation = slot >= 0 ? DataPackageOperation.Move : DataPackageOperation.None;
            e.Handled = true;
            return;
        }
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        { e.AcceptedOperation = DataPackageOperation.Copy; e.DragUIOverride.Caption = T("添加到常用收藏", "Add to pinned apps"); e.Handled = true; }
    }
    private async void DropPrograms(object sender, DragEventArgs e)
    {
        if (draggedFavorite is { } row && e.DataView.Contains(FavoriteDragFormat))
        {
            int slot = UpdateFavoriteInsertion(e.GetPosition(FavoriteDropHost));
            e.Handled = true;
            e.AcceptedOperation = slot >= 0 ? DataPackageOperation.Move : DataPackageOperation.None;
            FavoriteInsertionLine.Visibility = Visibility.Collapsed;
            var pending = e.GetDeferral();
            try { await MoveFavoriteAsync(row, slot); }
            finally { pending.Complete(); }
            return;
        }
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try { e.Handled = true; await AddPrograms((await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().Select(f => f.Path)); }
        catch (Exception error) { if (visible) Status.Text = error.Message; }
        finally { deferral.Complete(); }
    }

    private async void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (previewing || picking || ScopeFlyout.IsOpen) return;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Escape)
        { e.Handled = true; if (menuOpen) CloseActions(); else HideSearch(); return; }
        if (ctrl && e.Key == VirtualKey.K) { e.Handled = true; ToggleActions(); return; }
        if (menuOpen) return;
        if (e.Key == VirtualKey.Tab)
        {
            e.Handled = true;
            int direction = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down) ? -1 : 1;
            SetFilter(Filters[((int)filter + Filters.Length + direction) % Filters.Length]);
            return;
        }
        if (e.Key is VirtualKey.Left or VirtualKey.Right && home && string.IsNullOrEmpty(Query.Text) && favorites.Length > 0)
        {
            int favIdx = selected is null ? -1 : Array.IndexOf(favorites, selected);
            if (favIdx >= 0)
            {
                int step = e.Key == VirtualKey.Right ? 1 : -1;
                e.Handled = true;
                Choose(favorites[Math.Clamp(favIdx + step, 0, favorites.Length - 1)]);
                return;
            }
        }
        if (e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            int step = e.Key == VirtualKey.Down ? 1 : -1;
            if (home)
            {
                if (currentRows.Length == 0) return;
                e.Handled = true;
                int favIdx = selected is null ? -1 : Array.IndexOf(favorites, selected);
                if (favIdx >= 0)
                {
                    int target = favIdx + step * Math.Max(1, gridColumns);
                    if (target >= 0 && target < favorites.Length) Choose(favorites[target]);
                    else if (step > 0 && recentRows.Length > 0) Choose(recentRows[0]);
                    else if (step > 0 && favIdx < favorites.Length - 1) Choose(favorites[^1]);
                }
                else
                {
                    int recIdx = selected is null ? -1 : Array.IndexOf(recentRows, selected);
                    if (recIdx < 0) Choose(currentRows[0]);
                    else if (recIdx + step >= 0 && recIdx + step < recentRows.Length) Choose(recentRows[recIdx + step]);
                    else if (step < 0 && favorites.Length > 0) Choose(favorites[^1]);
                }
                return;
            }
            var rows = currentRows;
            if (rows.Length == 0) return;
            e.Handled = true;
            Choose(rows[Math.Clamp(Array.IndexOf(rows, selected!) + step, 0, rows.Length - 1)]);
            return;
        }
        if (selected is null) return;
        if (!ctrl && (menuOpen ? e.Key == VirtualKey.Enter : e.OriginalSource is Button)) return;
        var action = e.Key switch
        {
            VirtualKey.Enter => ctrl ? "reveal" : "open",
            VirtualKey.Space when !selected.IsCalculator => "preview",
            VirtualKey.P when ctrl => "pin",
            VirtualKey.S when ctrl => "stage",
            VirtualKey.C when ctrl => "copy",
            _ => null
        };
        if (action is not null)
        {
            e.Handled = true;
            if (menuOpen) CloseActions();
            await ActAsync(selected, action);
        }
    }
    private void CloseActions()
    {
        menuOpen = false;
        if (activeMenu is { } menu)
        {
            activeMenu = null;
            menu.Hide();
        }
        if (visible && !released && GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this))
            Query.Focus(FocusState.Programmatic);
    }

    private void ToggleActions(FrameworkElement? anchor = null, Windows.Foundation.Point? cursorPoint = null)
    {
        if (cursorPoint is null && menuOpen) { CloseActions(); return; }
        if (selected is not { IsCalculator: false } row) return;
        if (activeMenu is { } existing)
        {
            activeMenu = null;
            menuOpen = false;
            existing.Hide();
        }

        var flyout = new MenuFlyout
        {
            ShouldConstrainToRootBounds = false,
            MenuFlyoutPresenterStyle = (Style)Surface.Resources["LauncherMenuPresenterStyle"]
        };
        var itemStyle = (Style)Surface.Resources["LauncherMenuItemStyle"];

        foreach (var (label, key, action) in new[] {
            (T("打开 / 启动", "Open / Launch"), "↵", "open"),
            (row.StarName, "Ctrl+P", "pin"),
            (T("快速预览", "Quick Look"), "Space", "preview"),
            (T("在资源管理器中定位", "Show in Explorer"), "Ctrl+↵", "reveal"),
            (T("加入纸鸢暂存区", "Add to Staging"), "Ctrl+S", "stage"),
            (T("复制完整路径", "Copy full path"), "Ctrl+C", "copy") })
        {
            var item = new MenuFlyoutItem
            {
                Text = label,
                KeyboardAcceleratorTextOverride = key,
                Style = itemStyle
            };
            AutomationProperties.SetName(item, label);
            string captured = action;
            item.Click += async (_, _) => await ActAsync(row, captured);
            flyout.Items.Add(item);
        }

        flyout.Opening += (_, _) => menuOpen = true;
        flyout.Closed += (_, _) =>
        {
            if (activeMenu == flyout)
            {
                activeMenu = null;
                menuOpen = false;
            }
            if (visible && !released && GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this))
                Query.Focus(FocusState.Programmatic);
        };

        activeMenu = flyout;
        menuOpen = true;

        var target = anchor ?? MoreButton;
        var options = new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            ShowMode = Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowMode.Standard,
            Placement = cursorPoint is not null
                ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft
                : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight
        };
        if (cursorPoint is { } pt) options.Position = pt;
        flyout.ShowAt(target, options);
    }

    private void ShowMenu(UIElement sender, ContextRequestedEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element != sender && element is not ListViewItem && element is not GridViewItem) element = VisualTreeHelper.GetParent(element);
        if (element is Microsoft.UI.Xaml.Controls.Primitives.SelectorItem { Content: LauncherRow row }) Choose(row);
        if (selected is not null)
        {
            var anchor = sender as FrameworkElement ?? WindowBody;
            Windows.Foundation.Point? pt = e.TryGetPosition(anchor, out var pos) ? pos : null;
            ToggleActions(anchor, pt);
            e.Handled = true;
        }
    }
    private async void FooterClicked(object sender, RoutedEventArgs e)
    {
        string action = (string)((Button)sender).Tag;
        if (action == "more") ToggleActions(); else if (selected is { } row) await ActAsync(row, action);
    }
    private async void OpenSelected(object sender, DoubleTappedRoutedEventArgs e)
    { if (selected is { } row) await ActAsync(row, "open"); }
    private async void StarClicked(object sender, RoutedEventArgs e)
    { if (((Button)sender).DataContext is LauncherRow row) await ActAsync(row, "pin"); }

    private async Task ActAsync(LauncherRow row, string action)
    {
        try
        {
            if (row.IsCalculator)
            {
                if (action is "open" or "copy")
                {
                    var value = row.ActionValue ?? row.Name;
                    var calcData = new DataPackage();
                    calcData.SetText(value);
                    Clipboard.SetContent(calcData);
                    if (visible) FlashFooterFeedback(T($"已复制结果：{value} ✓", $"Copied {value} ✓"));
                }
                return;
            }
            switch (action)
            {
                case "pin":
                    await search.ChangeAsync(row.Item.Path, true);
                    if (visible)
                    {
                        Refresh();
                        FlashFooterFeedback(row.Pinned ? T("已取消固定", "Unpinned") : T("已固定到常用 ✓", "Pinned ✓"));
                    }
                    break;
                case "copy":
                    var data = new DataPackage(); data.SetText(row.Item.Path); Clipboard.SetContent(data);
                    if (visible) FlashFooterFeedback(T("已复制路径 ✓", "Path copied ✓"));
                    break;
                case "stage":
                    string summary = await App.StageFromLauncherAsync(row.Item.Path);
                    if (visible) FlashFooterFeedback(T("已加入暂存区 ✓", "Added to Staging ✓"), summary);
                    break;
                case "preview":
                    previewing = true;
                    try { await Preview.QuickLookDialog.ShowAsync(Surface, [row.Item.File]); }
                    finally { previewing = false; }
                    break;
                case "reveal": new WindowsFileInteraction().Reveal(row.Item.File); HideSearch(); break;
                default:
                    new WindowsFileInteraction().Open(row.Item.File);
                    HideSearch();
                    await search.ChangeAsync(row.Item.Path, false);
                    break;
            }
        }
        catch (Exception error) { if (visible) Status.Text = error.Message; else App.ReportFailure(error); }
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("gdi32.dll")] private static extern nint CreateRoundRectRgn(int x1, int y1, int x2, int y2, int w, int h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
