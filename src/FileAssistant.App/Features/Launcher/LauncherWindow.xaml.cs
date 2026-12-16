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
        if ((Indicator == Visibility.Visible) == value) return;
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
    public string SlotBadgeText => slotNumber;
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
    private bool visible, previewing, released, picking, selecting, renaming;
    private bool previewSelection, composingQuery;
    private int activation, queryRevision;
    private int? pendingEnter;
    private bool waitingForRows;
    private const int ContentScope = -1;
    private static SelectionOption[] ScopeOptions() =>
        [.. Filters.Select(value => new SelectionOption((int)value, FilterLabel(value))),
            new SelectionOption(ContentScope, T("正文 (:c)", "Contents (:c)"))];
    private bool pathsDirty;
    private LauncherRow? renameTarget;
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
        footerToastTimer.Tick += ToastExpired;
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
            var altAccel = new KeyboardAccelerator { Key = (VirtualKey)((int)VirtualKey.Number1 + i), Modifiers = VirtualKeyModifiers.Menu };
            altAccel.Invoked += async (_, e) =>
            {
                if (!home || renaming || ScopeFlyout.IsOpen || slot >= favorites.Length) return;
                e.Handled = true;
                await ActAsync(favorites[slot], "open");
            };
            Surface.KeyboardAccelerators.Add(altAccel);

            var ctrlAccel = new KeyboardAccelerator { Key = (VirtualKey)((int)VirtualKey.Number1 + i), Modifiers = VirtualKeyModifiers.Control };
            ctrlAccel.Invoked += async (_, e) =>
            {
                if (home || waitingForRows || renaming || ScopeFlyout.IsOpen || slot >= currentRows.Length) return;
                e.Handled = true;
                await ActAsync(currentRows[slot], "open");
            };
            Surface.KeyboardAccelerators.Add(ctrlAccel);
        }
        Surface.AddHandler(UIElement.DragOverEvent, new DragEventHandler(DragPrograms), true);
        Surface.AddHandler(UIElement.DropEvent, new DragEventHandler(DropPrograms), true);
        Query.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => previewSelection = false), true);
        Query.GotFocus += (_, _) => previewSelection = false;
        Query.TextCompositionStarted += (_, _) =>
        {
            composingQuery = true;
            previewSelection = false;
            query?.Cancel();
        };
        Query.TextCompositionEnded += (_, _) =>
        {
            composingQuery = false;
            if (visible) StartQuery();
        };
        foreach (var list in new ListViewBase[] { Results, FavoritesGrid, RecentList })
        {
            list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SelectPressedRow), true);
            list.CharacterReceived += (_, e) =>
            {
                if (renaming || previewing || picking || menuOpen || ScopeFlyout.IsOpen || composingQuery) return;
                var ch = (char)e.Character;
                if (char.IsControl(ch) || ch == ' ' && previewSelection && selected is { IsCalculator: false }) return;
                e.Handled = true;
                Query.Focus(FocusState.Programmatic);
                Query.SelectedText = ch.ToString();
            };
        }
        loaded = search.LoadAsync();
        App.Preferences.Changed += ThemeChanged;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged += MainThemeChanged;
        Activated += Deactivated;
        AppWindow.Closing += OnLauncherClosing;
    }

    private void OnLauncherClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (released) return;
        args.Cancel = true;
        HideSearch();
    }

    private void ToastExpired(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => ClearFooterFeedback();

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    private void ThemeChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyTheme);
    private void MainThemeChanged(FrameworkElement sender, object args) => ApplyTheme();
    private void ApplyTheme()
    {
        if (released) return;
        Surface.RequestedTheme = WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        Title = T("纸鸢 · 悬浮搜索", "FileKite · Quick Search");
        Query.PlaceholderText = T("搜索文件、文件夹、应用，或输入路径/算式...", "Search files, apps, paths, or math...");
        AutomationProperties.SetName(Query, T("悬浮搜索", "Quick Search"));
        AutomationProperties.SetName(Brand, T("纸鸢", "FileKite"));
        AutomationProperties.SetName(FilterButton, T("搜索范围，Tab 切换", "Search scope. Press Tab to switch."));
        ToolTipService.SetToolTip(FilterButton, T("按 Tab 切换搜索范围", "Press Tab to switch search scope"));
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
        if (renaming) TranslateRename();
        FilterName.Text = FilterLabel(filter);
        FilterButton.ItemsSource = ScopeOptions();
        Settings.AppIconAssets.SetImage(Brand, App.Preferences.Current.AppIcon);
        NativeWindowChrome.SetDwmDarkMode(WinRT.Interop.WindowNative.GetWindowHandle(this), Surface.RequestedTheme == ElementTheme.Dark);
    }

    private MenuFlyout? activeMenu;
    private bool menuOpen;

    private async void Deactivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
    {
        var visit = activation;
        if (!visible || picking || menuOpen || draggedFavorite != null || e.WindowActivationState != WindowActivationState.Deactivated) return;
        // Allow a drag initiated in Explorer to reach the target before retiring it on focus loss.
        while (visible && !released && NativeWindowChrome.IsPrimaryMouseButtonDown()) await Task.Delay(100);
        if (visit == activation && visible && !picking && !menuOpen && draggedFavorite == null && NativeWindowChrome.GetForeground() != WinRT.Interop.WindowNative.GetWindowHandle(this)) HideSearch();
    }

    internal void ShowSearch()
    {
        activation++;
        retention?.Cancel();
        Query.Text = "";
        visible = true;
        ApplyFilter(App.Preferences.Current.LauncherDefault);
        ApplyTheme();
        FitWindow(onShow: true);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.Show();
        Activate();
        NativeWindowChrome.SetForeground(hwnd);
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
        CancelInlineRename(refocusQuery: false);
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
        previewSelection = composingQuery = false;
        AppWindow.Hide();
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
        CancelInlineRename(refocusQuery: false);
        EndFavoriteDrag();
        footerToastTimer.Stop();
        footerToastTimer.Tick -= ToastExpired;
        Activated -= Deactivated;
        AppWindow.Closing -= OnLauncherClosing;
        AppWindow.Changed -= FrameChanged;
        if (ScopeFlyout.IsOpen) ScopeFlyout.Hide();
        retention?.Cancel();
        query?.Cancel();
        lifetime.Cancel();
        lifetime.Dispose();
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
        Content = null;
        Close();
        Released?.Invoke();
    }

    internal void InvalidatePaths()
    {
        shortcuts = null;
        query?.Cancel();
        if (visible && !renaming) CloseActions();
    }

    internal void RefreshPaths()
    {
        pathsDirty = true;
        if (visible && !renaming && !previewing && !composingQuery && !released) Refresh();
    }

    private void QueryChanged(object sender, TextChangedEventArgs e) { if (visible && !composingQuery) StartQuery(); }
    private void StartQuery()
    {
        queryRevision++;
        pendingEnter = null;
        CancelInlineRename(refocusQuery: false);
        EndFavoriteDrag();
        query?.Cancel();
        CloseActions();
        SetContentProgress("");
        ClearFooterFeedback();
        previewSelection = false;
        bool wasHome = home;
        home = string.IsNullOrWhiteSpace(Query.Text);
        var parsedPrefix = LauncherCatalog.ParsePrefixedQuery(filter, Query.Text);
        bool contentSearch = parsedPrefix.PrefixTag == LauncherCatalog.ContentPrefix || SearchRules.MayContainContentFilter(parsedPrefix.Text);
        waitingForRows = !home && !(contentSearch && parsedPrefix.Text.Length == 0);
        if (wasHome || !waitingForRows)
        {
            Select(null);
            Results.ItemsSource = FavoritesGrid.ItemsSource = RecentList.ItemsSource = null;
            favoriteCollection = [];
            favorites = recentRows = currentRows = [];
        }
        FilterButton.SelectedValue = parsedPrefix.PrefixTag == LauncherCatalog.ContentPrefix ? ContentScope : (int)parsedPrefix.Filter;
        FilterName.Text = contentSearch
            ? T("正文", "Contents")
            : parsedPrefix.PrefixTag is not null
            ? $"{FilterLabel(parsedPrefix.Filter)} ({parsedPrefix.PrefixTag})"
            : FilterLabel(filter);
        HomePanel.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        ResultsHost.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        if (contentSearch && parsedPrefix.Text.Length == 0)
        {
            Status.Text = T("输入要查找的正文关键词", "Enter text to find inside files");
            FitWindow();
            return;
        }
        Status.Text = contentSearch && currentRows.Length == 0 ? T("正在查找文档正文…", "Searching file contents…") : "";
        if (contentSearch) FitWindow();
        Refresh();
    }

    private async void Refresh(bool retry = false)
    {
        pathsDirty = false;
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
            var parsed = LauncherCatalog.ParsePrefixedQuery(filter, text);
            bool contentSearch = parsed.PrefixTag == LauncherCatalog.ContentPrefix || SearchRules.MayContainContentFilter(parsed.Text);
            var quick = LauncherQuickInput.TryEvaluate(text);
            var quickRow = BuildQuickRow(quick);
            // A partial-index retry already has a ranked page. Never replace it with
            // just the pinned, shortcut, calculator or content-preview subset.
            bool provisional = !retry && waitingForRows;
            if (quickRow is not null)
            {
                bool exclusive = quick!.IsExclusive(text);
                if (provisional || exclusive) Show([], quickRow);
                if (exclusive || cancel.IsCancellationRequested) return;
            }
            await Task.Delay(contentSearch ? 180 : 45, cancel.Token);
            LauncherItem[] links = [];
            Task<LauncherItem[]>? discovery = null;
            if (!contentSearch)
            {
                var stop = lifetime.Token;
                shortcuts ??= Task.Run(() => LauncherShortcuts.Discover(stop), stop);
                if (shortcuts.IsCompletedSuccessfully) links = shortcuts.Result;
                else discovery = shortcuts;
            }
            bool acceptingProgress = true;
            var progress = contentSearch && !retry ? new Progress<SearchProgress>(update =>
            {
                if (!acceptingProgress || query != cancel || cancel.IsCancellationRequested || update.ContentMatchesFound is not { } found) return;
                if (update.ContentPreview is { Count: > 0 } hits)
                    Show(hits.Select(file => new LauncherItem(file)).ToArray(), quickRow);
                SetContentProgress(string.Format(T("正文 · 扫描 {0:N0} · 命中 {1:N0}", "Contents · {0:N0} checked · {1:N0} found"), update.Examined, found));
            }) : null;
            var result = await search.QueryAsync(text, filter, links, App.Preferences.Current,
                provisional ? items => Show(items, quickRow) : null, cancel.Token, progress, discovery);
            cancel.Token.ThrowIfCancellationRequested();
            acceptingProgress = false;
            SetContentProgress("");
            Show(result.Items, quickRow);
            if (cancel.IsCancellationRequested) return;
            if (contentSearch && result.Items.Length == 0)
                Status.Text = result.Partial ? T("部分位置还在建索引…", "Some locations are still being indexed…")
                    : T("已索引的文件正文中没有找到匹配项", "No matches in indexed file contents");
            if (result.Partial)
            {
                await Task.Delay(1200, cancel.Token);
                if (visible && query == cancel && !cancel.IsCancellationRequested) Refresh(retry: true);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (visible && !cancel.IsCancellationRequested)
            {
                if (waitingForRows) Show([], null);
                ShowLauncherError(error.Message);
            }
        }
        finally
        {
            if (query == cancel)
            {
                query = null;
                SetContentProgress("");
            }
        }

        void Show(LauncherItem[] items, LauncherRow? leading)
        {
            if (!visible || query != cancel || cancel.IsCancellationRequested) return;
            bool first = waitingForRows;
            var path = first ? null : selected?.Item.Path;
            var openFirst = pendingEnter == queryRevision;
            waitingForRows = false;
            pendingEnter = null;
            var filtered = leading is { IsQuickPath: true }
                ? items.Where(i => !string.Equals(i.Path, leading.Item.Path, StringComparison.OrdinalIgnoreCase)).ToArray()
                : items;
            int offset = leading is null ? 0 : 1;
            if (!first && currentRows.Length == filtered.Length + offset &&
                (leading is null || currentRows[0].QuickKind == leading.QuickKind && currentRows[0].Item == leading.Item &&
                    currentRows[0].ActionValue == leading.ActionValue && currentRows[0].Prefix == leading.Prefix) &&
                currentRows.Skip(offset).Select(row => row.Item).SequenceEqual(filtered) &&
                currentRows.Skip(offset).All(row => row.Pinned == search.IsPinned(row.Item.Path))) return;
            var body = Rows(filtered, false, true, afterQuickRow: leading is not null);
            var rows = leading is null ? body : [leading, .. body];
            HomePanel.Visibility = Visibility.Collapsed;
            ResultsHost.Visibility = Visibility.Visible;
            Results.ItemsSource = currentRows = rows;
            FitWindow();
            Choose(rows.FirstOrDefault(r => string.Equals(r.Item.Path, path, StringComparison.OrdinalIgnoreCase)) ?? rows.FirstOrDefault());
            Status.Text = rows.Length == 0 ? T("没有匹配的项目", "No matching items") : "";
            if (openFirst && rows.Length > 0) _ = ActAsync(rows[0], "open");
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
                Number: LauncherSearch.SlotLabel(0),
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
            Number: LauncherSearch.SlotLabel(0),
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

    private LauncherRow[] Rows(LauncherItem[] items, bool favorites, bool hits, bool afterQuickRow = false)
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
            var slotLabel = favorites || hits ? LauncherSearch.SlotLabel(i, favorites, afterQuickRow) : "";
            return new LauncherRow(item, search.IsPinned(item.Path), at < 0 ? label : label[..at], part ?? "",
                at < 0 ? "" : label[(at + part!.Length)..], slotLabel, hits);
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
        if (ReferenceEquals(selected, row)) return;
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

    private void FlashFooterFeedback(string message, string? accessibilityText = null, bool isError = false)
    {
        var theme = Surface.ActualTheme;
        FooterToast.Background = WorkspaceMaterials.ThemeBrush(theme, isError ? "WorkspaceSubtleBrush" : "OpSuccessSoftBrush");
        FooterToastText.Foreground = WorkspaceMaterials.ThemeBrush(theme, isError ? "WorkspaceTextBrush" : "WorkspaceSuccessBrush");
        AutomationProperties.SetHelpText(PathLabel, accessibilityText ?? message);
        FooterToastText.Text = message;
        FooterToast.Visibility = Visibility.Visible;
        UpdateFooterContents();
        WorkspaceMotion.PlayPopBounce(FooterToast, 1.06f);
        footerToastTimer.Stop();
        footerToastTimer.Start();
    }

    private void ShowLauncherError(string message)
    {
        if (currentRows.Length == 0) Status.Text = message;
        else FlashFooterFeedback(message, isError: true);
    }

    private void ClearFooterFeedback()
    {
        footerToastTimer.Stop();
        if (FooterToast is not null) FooterToast.Visibility = Visibility.Collapsed;
        UpdateFooterContents();
    }

    private void SetContentProgress(string text)
    {
        ContentProgress.Text = text;
        ToolTipService.SetToolTip(ContentProgress, text.Length == 0 ? null : text);
        UpdateFooterContents();
    }

    private void UpdateFooterContents()
    {
        if (PathLabel is null || ContentProgress is null || FooterToast is null) return;
        bool toast = FooterToast.Visibility == Visibility.Visible;
        bool progress = ContentProgress.Text.Length > 0;
        PathLabel.Visibility = toast || progress ? Visibility.Collapsed : Visibility.Visible;
        ContentProgress.Visibility = !toast && progress ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && e.AddedItems.FirstOrDefault() is LauncherRow row) Choose(row, userInitiated: true);
    }

    private void SelectPressedRow(object sender, PointerRoutedEventArgs e)
    {
        if (sender is UIElement list && e.GetCurrentPoint(list).Properties.IsLeftButtonPressed &&
            RowFromSource(e.OriginalSource, list) is { } row)
            previewSelection = ReferenceEquals(selected, row);
    }

    private static LauncherRow? RowFromSource(object? source, DependencyObject list)
    {
        var element = source as DependencyObject;
        while (element is not null && element != list && element is not ListViewItem && element is not GridViewItem)
            element = VisualTreeHelper.GetParent(element);
        return (element as Microsoft.UI.Xaml.Controls.Primitives.SelectorItem)?.Content as LauncherRow;
    }

    private void Choose(LauncherRow? row, bool userInitiated = false)
    {
        previewSelection = row is not null && (userInitiated || previewSelection &&
            string.Equals(row.Item.Path, selected?.Item.Path, StringComparison.OrdinalIgnoreCase));
        selecting = true;
        if (home)
        {
            bool inFav = row is not null && Array.IndexOf(favorites, row) >= 0;
            bool inRecent = !inFav && row is not null && Array.IndexOf(recentRows, row) >= 0;
            FavoritesGrid.SelectedItem = inFav ? row : null;
            RecentList.SelectedItem = inRecent ? row : null;
            if (inFav) FavoritesGrid.ScrollIntoView(row);
            else if (inRecent) DispatcherQueue.TryEnqueue(() =>
            {
                if (visible && home && ReferenceEquals(selected, row) && RecentList.ContainerFromItem(row) is UIElement item)
                    item.StartBringIntoView();
            });
        }
        else
        {
            Results.SelectedItem = row;
            if (row is not null) Results.ScrollIntoView(row);
        }
        Select(row);
        selecting = false;
    }

    private void LoadIcon(object sender, RoutedEventArgs e) => SetIcon((Image)sender);
    private void IconRowChanged(FrameworkElement sender, DataContextChangedEventArgs e) => SetIcon((Image)sender);
    private async void SetIcon(Image image)
    {
        if (!visible || !image.IsLoaded || image.DataContext is not LauncherRow row || row.IsCalculator) { image.Source = null; return; }
        await ShellIconLoader.LoadIntoAsync(image, row.Item.Path, () => visible && ReferenceEquals(image.DataContext, row), lifetime.Token);
    }

    private void ConfigureScopeMenu()
    {
        FilterButton.ItemsSource = ScopeOptions();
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
        FilterButton.SelectionCommitted += (_, _) => SetFilter(FilterButton.SelectedValue);
    }

    private void ApplyFilter(LauncherFilter value)
    {
        filter = value;
        FilterButton.SelectedValue = (int)value;
        FilterName.Text = FilterLabel(value);
    }

    private void SetFilter(int value)
    {
        LauncherFilter? scope = value == ContentScope ? null : (LauncherFilter)value;
        var next = LauncherSearch.ReplacePrefix(Query.Text, scope);
        if (scope.HasValue) ApplyFilter(scope.Value);
        Query.Focus(FocusState.Programmatic);
        if (Query.Text == next) StartQuery();
        else { Query.Text = next; Query.Select(next.Length, 0); }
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
        catch (Exception error) { if (!released) ShowLauncherError(error.Message); }
        finally { picking = false; if (visible) { Activate(); Query.Focus(FocusState.Programmatic); } }
    }
    internal async Task AddPrograms(IEnumerable<string> paths)
    {
        await loaded;
        var dropped = paths.ToArray();
        var added = await search.AddProgramsAsync(dropped);
        if (!visible) return;
        if (added > 0)
        {
            if (Query.Text.Length == 0) StartQuery();
            else Query.Text = "";
        }
        if (dropped.Length == 0 || dropped.Any(path => !LauncherSearch.IsProgram(path) || !File.Exists(path)))
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (visible) FlashFooterFeedback(T($"新增 {added} 项，仅支持有效程序或快捷方式",
                    $"Added {added}. Only valid apps and shortcuts are supported."), isError: true);
            });
        else if (added == 0) FlashFooterFeedback(T("已在常用软件中", "Already pinned"));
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
        try { e.Handled = true; await AddPrograms((await e.DataView.GetStorageItemsAsync()).Select(f => f.Path)); }
        catch (Exception error) { if (visible) ShowLauncherError(error.Message); }
        finally { deferral.Complete(); }
    }

    private async void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (renaming && e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelInlineRename();
            return;
        }
        if (previewing || picking || ScopeFlyout.IsOpen || renaming || composingQuery) return;
        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Escape)
        { e.Handled = true; if (menuOpen) CloseActions(); else HideSearch(); return; }
        if (e.Key == VirtualKey.F5 && !menuOpen)
        { e.Handled = true; shortcuts = null; Refresh(); return; }
        if (ctrl && e.Key == VirtualKey.C && Query.SelectionLength > 0 && !menuOpen) return;
        if (waitingForRows && (e.Key == VirtualKey.F2 || ctrl && e.Key == VirtualKey.K)) return;
        if (ctrl && e.Key == VirtualKey.K) { e.Handled = true; ToggleActions(); return; }
        if (e.Key == VirtualKey.F2 && !menuOpen && selected is { IsCalculator: false } target)
        { e.Handled = true; BeginInlineRename(target); return; }
        if (menuOpen) return;
        if (e.Key == VirtualKey.Tab)
        {
            e.Handled = true;
            int direction = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down) ? -1 : 1;
            int current = FilterButton.SelectedValue == ContentScope ? Filters.Length : FilterButton.SelectedValue;
            int next = (current + Filters.Length + 1 + direction) % (Filters.Length + 1);
            SetFilter(next == Filters.Length ? ContentScope : next);
            return;
        }
        if (!ctrl && e.Key == VirtualKey.Back && e.OriginalSource is DependencyObject source)
        {
            for (DependencyObject? node = source; node != null; node = VisualTreeHelper.GetParent(node))
            {
                if (node != Results && node != RecentList && node != FavoritesGrid) continue;
                e.Handled = true;
                Query.Focus(FocusState.Programmatic);
                if (Query.SelectionLength == 0 && Query.SelectionStart > 0)
                {
                    var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(Query.Text[..Query.SelectionStart]);
                    Query.Select(offsets[^1], Query.SelectionStart - offsets[^1]);
                }
                Query.SelectedText = "";
                return;
            }
        }
        if (waitingForRows && e.Key == VirtualKey.Enter && !ctrl && e.OriginalSource is not Button)
        {
            pendingEnter = queryRevision;
            e.Handled = true;
            return;
        }
        if (e.Key is VirtualKey.Left or VirtualKey.Right && home && string.IsNullOrEmpty(Query.Text) && favorites.Length > 0)
        {
            int favIdx = selected is null ? -1 : Array.IndexOf(favorites, selected);
            if (favIdx >= 0)
            {
                int step = e.Key == VirtualKey.Right ? 1 : -1;
                e.Handled = true;
                Choose(favorites[Math.Clamp(favIdx + step, 0, favorites.Length - 1)], userInitiated: true);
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
                    int nextFav = LauncherSearch.NextFavorite(favIdx, gridColumns, favorites.Length, step);
                    if (nextFav >= 0 && nextFav < favorites.Length) Choose(favorites[nextFav], userInitiated: true);
                    else if (step > 0 && recentRows.Length > 0) Choose(recentRows[0], userInitiated: true);
                    else previewSelection = selected is not null;
                }
                else
                {
                    int recIdx = selected is null ? -1 : Array.IndexOf(recentRows, selected);
                    if (recIdx < 0) Choose(currentRows[0], userInitiated: true);
                    else if (recIdx + step >= 0 && recIdx + step < recentRows.Length) Choose(recentRows[recIdx + step], userInitiated: true);
                    else if (step < 0 && favorites.Length > 0) Choose(favorites[^1], userInitiated: true);
                    else previewSelection = selected is not null;
                }
                return;
            }
            var rows = currentRows;
            if (rows.Length == 0) return;
            e.Handled = true;
            Choose(rows[Math.Clamp(Array.IndexOf(rows, selected!) + step, 0, rows.Length - 1)], userInitiated: true);
            return;
        }
        if (selected is null) return;
        if (!ctrl && (menuOpen ? e.Key == VirtualKey.Enter : e.OriginalSource is Button)) return;
        var action = e.Key switch
        {
            VirtualKey.Enter => ctrl ? "reveal" : "open",
            VirtualKey.Space when previewSelection && !ctrl && !selected.IsCalculator => "preview",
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
        if (visible && !released && NativeWindowChrome.GetForeground() == WinRT.Interop.WindowNative.GetWindowHandle(this))
            Query.Focus(FocusState.Programmatic);
    }

    private void ToggleActions(FrameworkElement? anchor = null, Windows.Foundation.Point? cursorPoint = null)
    {
        if (cursorPoint is null && menuOpen) { CloseActions(); return; }
        if (waitingForRows || selected is not { IsCalculator: false } row) return;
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
            (T("原地改名", "Rename"), "F2", "rename"),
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
            if (visible && !released && NativeWindowChrome.GetForeground() == WinRT.Interop.WindowNative.GetWindowHandle(this))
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
        if (RowFromSource(e.OriginalSource, sender) is { } row) Choose(row, userInitiated: true);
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
        if (waitingForRows) return;
        var visit = activation;
        var revision = queryRevision;
        bool CurrentAction() => visible && activation == visit && queryRevision == revision && !released;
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
                case "rename":
                    BeginInlineRename(row);
                    break;
                case "pin":
                    Query.Focus(FocusState.Programmatic);
                    if (!row.Pinned && (row.Item.File.IsFolder || !LauncherSearch.IsProgram(row.Item.Path)))
                    {
                        FlashFooterFeedback(T("常用软件仅支持程序或快捷方式", "Only apps and shortcuts can be pinned"), isError: true);
                        return;
                    }
                    await search.ChangeAsync(row.Item.Path, true);
                    if (CurrentAction())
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
                    var report = await App.StageFromLauncherAsync(row.Item.Path);
                    if (CurrentAction()) FlashFooterFeedback(App.StageFeedback(report), isError: report.Added == 0 && report.Duplicates == 0);
                    break;
                case "preview":
                    if (previewing) return;
                    var previewQuery = ContentPreviewQuery.FromRequest(LauncherCatalog.Request(filter, Query.Text) with
                    { ContentLimitMB = App.Preferences.Current.ContentLimitMB });
                    var previousBounds = ExpandForPreview();
                    previewing = true;
                    var files = currentRows.Where(r => !r.IsCalculator).Select(r => r.Item.File)
                        .DistinctBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToArray();
                    int index = Array.FindIndex(files, f => string.Equals(f.FullPath, row.Item.Path, StringComparison.OrdinalIgnoreCase));
                    try { await Preview.QuickLookDialog.ShowAsync(Surface, index < 0 ? [row.Item.File] : files, Math.Max(index, 0), contentQuery: previewQuery); }
                    finally
                    {
                        previewing = false;
                        if (!released && visit == activation) RestoreAfterPreview(previousBounds);
                        if (CurrentAction()) Query.Focus(FocusState.Programmatic);
                        if (pathsDirty) RefreshPaths();
                    }
                    break;
                case "reveal": new WindowsFileInteraction().Reveal(row.Item.File); HideSearch(); break;
                default:
                    new WindowsFileInteraction().Open(row.Item.File);
                    HideSearch();
                    await search.ChangeAsync(row.Item.Path, false);
                    break;
            }
        }
        catch (Exception error) { if (visible) ShowLauncherError(error.Message); else App.ReportFailure(error); }
    }

    private void BeginInlineRename(LauncherRow row)
    {
        if (row.IsCalculator) return;
        if (!File.Exists(row.Item.Path) && !Directory.Exists(row.Item.Path))
        {
            FlashFooterFeedback(T("找不到目标文件或目录", "Item no longer exists"), isError: true);
            return;
        }
        CloseActions();
        renaming = true;
        renameTarget = row;
        TranslateRename();
        RenameBox.Text = Path.GetFileName(row.Item.Path);
        RenameOverlay.Visibility = Visibility.Visible;
        RenameBox.Focus(FocusState.Programmatic);
        int dot = row.Item.File.IsFolder ? -1 : RenameBox.Text.LastIndexOf('.');
        RenameBox.Select(0, dot > 0 ? dot : RenameBox.Text.Length);
    }

    private void TranslateRename()
    {
        RenameLabel.Text = T("F2 改名", "Rename");
        RenameConfirmBtn.Content = T("保存", "Save");
        RenameCancelBtn.Content = T("取消", "Cancel");
        AutomationProperties.SetName(RenameBox, RenameLabel.Text);
    }

    private void CancelInlineRename(bool refocusQuery = true)
    {
        if (!renaming) return;
        renaming = false;
        renameTarget = null;
        RenameOverlay.Visibility = Visibility.Collapsed;
        if (refocusQuery && visible && !released)
        {
            Query.Focus(FocusState.Programmatic);
            if (pathsDirty) RefreshPaths();
        }
    }

    private void RenameCancel_Click(object sender, RoutedEventArgs e) => CancelInlineRename();
    private void RenameConfirm_Click(object sender, RoutedEventArgs e) => CommitInlineRename();

    private void RenameBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelInlineRename();
        }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitInlineRename();
        }
    }

    private async void CommitInlineRename()
    {
        if (!renaming || !RenameConfirmBtn.IsEnabled || renameTarget is not { } target) return;
        var nextName = (RenameBox.Text ?? "").Trim();
        if (nextName.Length == 0 || nextName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || nextName is "." or "..")
        {
            FlashFooterFeedback(T("文件名包含无效字符", "Invalid file name"), isError: true);
            return;
        }
        if (string.Equals(nextName, Path.GetFileName(target.Item.Path), StringComparison.Ordinal))
        {
            CancelInlineRename();
            return;
        }
        RenameConfirmBtn.IsEnabled = false;
        try
        {
            await ((App)App.Current).RenameFromLauncherAsync(target.Item.Path, nextName);
            if (released || !visible || renameTarget != target) return;
            CancelInlineRename(refocusQuery: false);
            Query.Focus(FocusState.Programmatic);
            Refresh();
            FlashFooterFeedback(T($"已改名为「{nextName}」✓", $"Renamed to \"{nextName}\" ✓"));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (visible && renameTarget == target) FlashFooterFeedback(T("改名失败：", "Rename failed: ") + error.Message, isError: true);
        }
        finally { if (!released) RenameConfirmBtn.IsEnabled = true; }
    }
}
