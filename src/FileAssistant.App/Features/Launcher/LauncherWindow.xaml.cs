using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.App.Controls;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Infrastructure.Windows;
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
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace FileAssistant.App.Features.FloatingSearch;

public sealed record LauncherRow(LauncherItem Item, bool Pinned, string Prefix, string Difference, string Suffix, string Number, bool SearchHit) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public Visibility Indicator { get; private set; } = Visibility.Collapsed;
    public Visibility NumberVisibility => Number.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility Gold => Pinned ? Visibility.Visible : Visibility.Collapsed;
    internal void MarkSelected(bool value)
    {
        Indicator = value ? Visibility.Visible : Visibility.Collapsed;
        PropertyChanged?.Invoke(this,new(nameof(Indicator)));
    }
    public string Name => Item.Name;
    public string Detail => Item.Target is null ? Item.Path : Item.Path + "\n" + Item.Target;
    public string Glyph => Item.File.IsFolder ? "\uE8B7" : "\uE8A5";
    public string Star => Pinned ? "\uE735" : "\uE734";
    public string StarName => Pinned ? "取消收藏" : "收藏";
    public Visibility Badge => Pinned && SearchHit ? Visibility.Visible : Visibility.Collapsed;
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
    private readonly Task loaded;
    private Task<LauncherItem[]>? shortcuts;
    private CancellationTokenSource? query, retention;
    private LauncherFilter filter;
    private LauncherRow? selected;
    private LauncherRow[] favorites = [], currentRows = [];
    private Microsoft.UI.Xaml.Data.CollectionViewSource? groups;
    private bool home;
    private bool visible, previewing, released, picking, selecting;
    private Flyout ScopeFlyout => (Flyout)FilterButton.Flyout;
    internal static string FilterLabel(LauncherFilter value) => value switch
    {
        LauncherFilter.Applications => "应用与可执行", LauncherFilter.All => "全部", LauncherFilter.Documents => "文档",
        LauncherFilter.Images => "图片", LauncherFilter.Media => "音视频", LauncherFilter.Archives => "压缩包", _ => "文件夹"
    };

    internal LauncherWindow(LauncherSearch search)
    {
        this.search = search;
        InitializeComponent();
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
        loaded = search.LoadAsync();
        App.Preferences.Changed += ThemeChanged;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged += MainThemeChanged;
        Activated += Deactivated;
        AppWindow.Closing += (_, e) => { if (!released) { e.Cancel = true; HideSearch(); } };
    }

    private void ThemeChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyTheme);
    private void MainThemeChanged(FrameworkElement sender, object args) => ApplyTheme();
    private void ApplyTheme()
    {
        if (released) return;
        Surface.RequestedTheme = WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        var color = App.Preferences.Current.AppIcon switch
        {
            "pine"=>0x409477, "charcoal"=>darkMark()?0xC4CDD1:0x424E57, "vermilion"=>0xC95946, "amber"=>0xBE903E, _=>darkMark()?0x679BED:0x285BA6
        };
        bool darkMark()=>Surface.RequestedTheme==ElementTheme.Dark;
        Brand.Fill=new SolidColorBrush(Windows.UI.Color.FromArgb(255,(byte)(color>>16),(byte)(color>>8),(byte)color));
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        int dark = Surface.RequestedTheme == ElementTheme.Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
    }

    private async void Deactivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs e)
    {
        if (!visible || picking || e.WindowActivationState != WindowActivationState.Deactivated) return;
        // Allow a drag initiated in Explorer to reach the target before retiring it on focus loss.
        while (visible && !released && GetAsyncKeyState(1) < 0) await Task.Delay(100);
        if (visible && !picking && GetForegroundWindow() != WinRT.Interop.WindowNative.GetWindowHandle(this)) HideSearch();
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

    private void SizeHeader(object sender, RoutedEventArgs args)
    {
        ((Grid)sender).SetBinding(FrameworkElement.WidthProperty,
            new Microsoft.UI.Xaml.Data.Binding { Source = Results, Path = new PropertyPath(nameof(FrameworkElement.ActualWidth)) });
    }

    private void PathLabel_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSelectedPath();

    internal event Action? Released;
    internal void HideSearch()
    {
        if (!visible) return;
        visible = false;
        if (ScopeFlyout.IsOpen) ScopeFlyout.Hide();
        ActionLayer.Visibility = Visibility.Collapsed;
        query?.Cancel();
        if (previewing && Surface.XamlRoot is { } root)
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
                if (popup.Child is ContentDialog dialog) dialog.Hide(); else popup.IsOpen = false;
        AppWindow.Hide();
        _ = RetireAsync();
    }

    private async Task RetireAsync()
    {
        using var delay = new CancellationTokenSource();
        retention = delay;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), delay.Token);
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
        if (ScopeFlyout.IsOpen) ScopeFlyout.Hide();
        retention?.Cancel();
        query?.Cancel();
        lifetime.Cancel();
        App.Preferences.Changed -= ThemeChanged;
        ((FrameworkElement)App.Window.Content).ActualThemeChanged -= MainThemeChanged;
        Results.ItemsSource = null;
        if (groups is not null) groups.Source = null;
        groups = null;
        favorites = currentRows = [];
        selected = null;
        shortcuts = null;
        ActionItems.Children.Clear();
        icons.Clear();
        Content = null;
        Close();
        Released?.Invoke();
        // Let WinUI process its deferred COM releases before a nonblocking, noncompacting collection.
        App.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            _ = Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false)));
    }

    private void QueryChanged(object sender, TextChangedEventArgs e) { if (visible) StartQuery(); }
    private void StartQuery()
    {
        query?.Cancel();
        ActionLayer.Visibility = Visibility.Collapsed;
        Select(null);
        Results.ItemsSource = null;
        if (groups is not null) groups.Source = null;
        favorites = currentRows = [];
        home = string.IsNullOrWhiteSpace(Query.Text);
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
                var recent = Rows(history.Recent, false, false);
                var prior = selected?.Item.Path;
                currentRows = [.. favorites, .. recent];
                groups ??= new() { IsSourceGrouped = true, ItemsPath = new PropertyPath(nameof(LauncherSection.Items)) };
                groups.Source = new[] { new LauncherSection("★ 常用软件收藏",favorites,true), new LauncherSection("最近启动",recent,false) };
                Results.ItemsSource = groups.View;
                FitWindow();
                Choose(currentRows.FirstOrDefault(r => string.Equals(r.Item.Path, prior, StringComparison.OrdinalIgnoreCase)) ?? currentRows.FirstOrDefault());
                return;
            }
            await Task.Delay(70, cancel.Token);
            var text = Query.Text;
            shortcuts ??= Task.Run(() => LauncherShortcuts.Discover(lifetime.Token), lifetime.Token);
            var links = await shortcuts.WaitAsync(cancel.Token);
            var result = await search.QueryAsync(text, filter, links, App.Preferences.Current, provisional =>
            {
                // History alone can omit a just-unpinned file while its index lookup is in flight.
                if (selected is null || provisional.Any(i => string.Equals(i.Path, selected.Item.Path, StringComparison.OrdinalIgnoreCase)))
                    Show(provisional);
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Show(result.Items);
            if (result.Partial) { await Task.Delay(1200, cancel.Token); Refresh(); }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) { if (visible && !cancel.IsCancellationRequested) Status.Text = error.Message; }
        finally { if (query == cancel) query = null; }

        void Show(LauncherItem[] items)
        {
            if (cancel.IsCancellationRequested) return;
            var path = selected?.Item.Path;
            var rows = Rows(items, false, true);
            Results.ItemsSource = currentRows = rows;
            FitWindow();
            Choose(rows.FirstOrDefault(r => string.Equals(r.Item.Path, path, StringComparison.OrdinalIgnoreCase)) ?? rows.FirstOrDefault());
            Status.Text = rows.Length == 0 ? "没有匹配的项目" : "";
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
    }

    private void UpdateSelectedPath()
    {
        PathLabel.Text = CompactPath(selected?.Item.Path ?? "", (int)Math.Max(18, PathLabel.ActualWidth / 6));
        ToolTipService.SetToolTip(PathLabel, selected?.Item.Path);
    }
    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!selecting && e.AddedItems.FirstOrDefault() is LauncherRow row) Choose(row);
    }
    private void Choose(LauncherRow? row)
    {
        selecting = true;
        Results.SelectedItem = row;
        if (row is not null) Results.ScrollIntoView(row);
        Select(row);
        selecting = false;
    }

    private void LoadIcon(object sender, RoutedEventArgs e) => SetIcon((Image)sender);
    private void IconRowChanged(FrameworkElement sender, DataContextChangedEventArgs e) => SetIcon((Image)sender);
    private async void SetIcon(Image image)
    {
        image.Source = null;
        if (!visible || image.DataContext is not LauncherRow row) return;
        var path = row.Item.Path;
        try
        {
            if (!icons.TryGetValue(path, out var source))
            {
                var data = await Task.Run(() => ShellFileIcon.Read(path), lifetime.Token);
                if (data is null || !visible || !ReferenceEquals(image.DataContext, row)) return;
                source = new(data.Width, data.Height);
                using (var bytes = source.PixelBuffer.AsStream()) bytes.Write(data.Bgra);
                source.Invalidate();
                if (icons.Count >= 128) icons.Clear();
                icons[path] = source;
            }
            image.Source = source;
        }
        catch (Exception error) when (error is OperationCanceledException or COMException or IOException) { }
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
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        { e.AcceptedOperation = DataPackageOperation.Copy; e.DragUIOverride.Caption = "添加到常用收藏"; e.Handled = true; }
    }
    private async void DropPrograms(object sender, DragEventArgs e)
    {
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
        bool menuOpen = ActionLayer.Visibility == Visibility.Visible;
        if (e.Key == VirtualKey.Escape)
        { e.Handled = true; if (menuOpen) CloseActions(); else HideSearch(); return; }
        if (ctrl && e.Key == VirtualKey.K) { e.Handled = true; ToggleActions(); return; }
        if (e.Key == VirtualKey.Tab)
        {
            e.Handled = true;
            if (menuOpen) CloseActions();
            int direction = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down) ? -1 : 1;
            SetFilter(Filters[((int)filter + Filters.Length + direction) % Filters.Length]);
            return;
        }
        if (e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            int step = e.Key == VirtualKey.Down ? 1 : -1;
            if (menuOpen)
            {
                var actions = ActionItems.Children.OfType<Button>().ToArray();
                int index = Array.IndexOf(actions, FocusManager.GetFocusedElement(Surface.XamlRoot) as Button);
                e.Handled = true;
                var next = actions[(index + step + actions.Length) % actions.Length];
                next.Focus(FocusState.Keyboard);
                next.StartBringIntoView();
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
        var action = e.Key switch { VirtualKey.Enter => ctrl ? "reveal" : "open", VirtualKey.Space => "preview",
            VirtualKey.P when ctrl => "pin", VirtualKey.S when ctrl => "stage", VirtualKey.C when ctrl => "copy", _ => null };
        if (action is not null)
        {
            e.Handled = true;
            if (menuOpen) CloseActions();
            await ActAsync(selected, action);
        }
    }
    private void CloseActions() { ActionLayer.Visibility = Visibility.Collapsed; FitWindow(); Query.Focus(FocusState.Programmatic); }
    private void DismissActions(object sender, TappedRoutedEventArgs e) => CloseActions();
    private void ToggleActions()
    {
        if (ActionLayer.Visibility == Visibility.Visible) { CloseActions(); return; }
        if (selected is not { } row) return;
        ActionItems.Children.Clear();
        foreach (var (label, key, action) in new[] { ("打开 / 启动","↵","open"),(row.StarName,"Ctrl+P","pin"),("快速预览","Space","preview"),
            ("在资源管理器中定位","Ctrl+↵","reveal"),("加入纸鸢暂存区","Ctrl+S","stage"),("复制完整路径","Ctrl+C","copy") })
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = WorkspaceMaterials.ThemeBrush(Surface.ActualTheme,"WorkspaceTextBrush") });
            var hint = new TextBlock { Text = key, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = WorkspaceMaterials.ThemeBrush(Surface.ActualTheme,"WorkspaceSecondaryBrush") };
            Grid.SetColumn(hint, 1); grid.Children.Add(hint);
            var button = new Button { Content = grid, Style = (Style)Surface.Resources["Plain"], HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10,5,10,5) };
            button.UseSystemFocusVisuals = false;
            button.GotFocus += (_,_) => button.Background=WorkspaceMaterials.ThemeBrush(Surface.ActualTheme,"WorkspaceNavigationSelectedBrush");
            button.LostFocus += (_,_) => button.ClearValue(Control.BackgroundProperty);
            AutomationProperties.SetName(button,label);
            button.Click += async (_, _) => { CloseActions(); await ActAsync(row,action); };
            ActionItems.Children.Add(button);
        }
        ActionLayer.Visibility = Visibility.Visible;
        FitWindow();
        ((Button)ActionItems.Children[0]).Focus(FocusState.Programmatic);
    }
    private void ShowMenu(UIElement sender, ContextRequestedEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element != sender && element is not ListViewItem) element = VisualTreeHelper.GetParent(element);
        if (element is ListViewItem { Content: LauncherRow row }) Choose(row);
        if (selected is not null) { ToggleActions(); e.Handled = true; }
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
            switch (action)
            {
                case "pin": await search.ChangeAsync(row.Item.Path, true); if (visible) Refresh(); break;
                case "copy":
                    var data = new DataPackage(); data.SetText(row.Item.Path); Clipboard.SetContent(data); break;
                case "stage":
                    string summary = await App.StageFromLauncherAsync(row.Item.Path);
                    if (visible) Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(PathLabel, summary);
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
