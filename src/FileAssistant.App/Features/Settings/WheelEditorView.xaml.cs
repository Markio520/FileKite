using FileAssistant.App.Controls;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Settings;

public sealed partial class WheelEditorView : UserControl
{
    private readonly Func<Func<RadialWheelSettings, RadialWheelSettings>, Task> save;
    private readonly Action close, openShortcuts;
    private readonly Func<int, Task<bool>> confirmClear;
    private readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly List<WheelAction> picked = [];
    private WheelAction[] favorites = [], presets = [];
    private RadialWheelSettings wheel => App.Preferences.Current.Wheel;
    private int selected = -1, hovered = -1, hoveredHubPage = -1, lastPage = -1, lastFlipDirection = 1;
    private bool hubHovered;
    private string category = "filekite";
    private bool batch, rendering, attached;

    internal WheelEditorView(Func<Func<RadialWheelSettings, RadialWheelSettings>, Task> save, Action close,
        Action openShortcuts, Func<int, Task<bool>> confirmClear)
    {
        this.save = save;
        this.close = close;
        this.openShortcuts = openShortcuts;
        this.confirmClear = confirmClear;
        InitializeComponent();
        toastTimer.Tick += (_, _) => { toastTimer.Stop(); ToastHost.Visibility = Visibility.Collapsed; };
        Loaded += async (_, _) =>
        {
            attached = true;
            RefreshSettings();
            await LoadFavorites();
        };
        Unloaded += (_, _) => { attached = false; StopRecording(); toastTimer.Stop(); ClearDragGhost(); libraryPointerId = null; libraryDragging = false; externalDragging = false; hubHovered = false; hoveredHubPage = -1; dragAction = null; };
        ActualThemeChanged += (_, _) => { if (attached) RefreshSettings(); };
        AutomationProperties.SetAutomationId(this, "Settings.Wheel.Editor");
        LocalizeEditor();
    }

    internal void ShowSaved() => Status(T("已保存", "Saved"));

    internal void LocalizeEditor()
    {
        WheelTitle.Text = T("快捷轮盘", "Quick wheel");
        EnableLabel.Text = T("启用", "Enable");
        Clear.Content = T("清空", "Clear");
        LibrarySearch.PlaceholderText = T("搜索功能、应用或快捷键…", "Find an action, app or shortcut…");
        SetAccessibleName(AddPage, T("新建一页", "Add page"), "Settings.Wheel.AddPage");
        SetAccessibleName(Master, T("启用快捷轮盘", "Enable quick wheel"), "Settings.Wheel.Enabled");
        SetAccessibleName(StyleDropDown, T("轮盘样式", "Wheel style"), "Settings.Wheel.Style");
        SetAccessibleName(CountDropDown, T("轮盘格数", "Slot count"), "Settings.Wheel.Count");
        SetAccessibleName(CloseButton, T("关闭设置", "Close settings"));
        SetAccessibleName(LibrarySearch, LibrarySearch.PlaceholderText);
    }

    private static string T(string zh, string en) => InterfaceText.Get(zh, en);
    private static string PageName(int page) => string.Format(T("第 {0} 页", "Page {0}"), page + 1);
    private static string Label(WheelAction a) => WheelCatalog.IsCustom(a) || a.Id is "file" or "fk-preset" ? a.Label :
        T(WheelCatalog.Label(a, false), WheelCatalog.Label(a, true));
    private static string Description(WheelAction a) => a.Id switch
    {
        "fk-preset" => T("应用预设 · 先预览目标", "Apply preset · Preview targets first"),
        "file" => a.Value,
        _ when WheelCatalog.IsCustom(a) => a.Value,
        _ => T(WheelCatalog.Description(a, false), WheelCatalog.Description(a, true))
    };

    private readonly Windows.UI.ViewManagement.AccessibilitySettings accessibility = new();
    private Brush Ink(string key)
    {
        if (!accessibility.HighContrast)
        {
            var themeMode = ActualTheme == ElementTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;
            if (key == "WheelAccent") return global::FileAssistant.App.Resources.WorkspaceMaterials.ThemeBrush(themeMode, "WorkspaceAccentBrush");
            if (key == "WheelTint") return global::FileAssistant.App.Resources.WorkspaceMaterials.ThemeBrush(themeMode, "WorkspaceAccentSoftBrush");
        }
        string theme = accessibility.HighContrast ? "HighContrast" :
            ActualTheme == ElementTheme.Dark ? "Default" : "Light";
        return (Brush)((ResourceDictionary)Resources.ThemeDictionaries[theme])[key];
    }

    private static void SetAccessibleName(FrameworkElement element, string name, string? id = null)
    {
        AutomationProperties.SetName(element, name);
        if (id != null) AutomationProperties.SetAutomationId(element, id);
    }

    private Button Button(string label, RoutedEventHandler click, bool active = false)
    {
        var button = new Button { Style = (Style)Resources["WheelButton"], Content = label };
        if (active) { button.Background = Ink("WheelTint"); button.Foreground = Ink("WheelAccent"); }
        button.Click += click;
        return button;
    }

    private TextBlock Text(string value, double size, Brush? brush = null) => new()
    {
        Text = value, FontSize = size, Foreground = brush ?? Foreground,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
    };

    private void Status(string message)
    {
        if (!attached) return;
        Toast.Text = message; ToastHost.Visibility = Visibility.Visible;
        toastTimer.Stop(); toastTimer.Start();
    }

    private void UpdateHintText()
    {
        if (Hint is null) return;
        if (wheel.Enabled && App.WheelRegistrationError != 0)
        {
            Hint.Text = T("轮盘触发键未能注册，请前往「快捷键」设置更换。", "The wheel trigger is unavailable. Change it in Shortcuts settings.");
            return;
        }
        if (hovered >= 0 && hovered < wheel.Count)
        {
            var slotAction = wheel.Pages[wheel.ActivePage].Slots[hovered];
            if (slotAction != null)
            {
                string desc = Description(slotAction);
                Hint.Text = string.IsNullOrWhiteSpace(desc)
                    ? $"{Label(slotAction)} · {T("拖曳互换 · 右键清空", "Drag to swap · right-click to clear")}"
                    : $"{Label(slotAction)} · {desc} · {T("右键清空", "Right-click to clear")}";
                return;
            }
            Hint.Text = string.Format(T("槽位 {0} · 拖入或点击右侧动作绑定", "Slot {0} · drag or click an action to bind"), hovered + 1);
            return;
        }
        Hint.Text = T("按住触发键呼出，指向动作后松手执行 · 点击中心翻页", "Hold to open, point and release to run · Click center to flip");
    }

    internal void RefreshSettings()
    {
        if (!attached || Dial is null) return;
        rendering = true;
        bool animatePageTurn = false;
        try
        {
            if (lastPage != wheel.ActivePage)
            {
                animatePageTurn = attached && lastPage >= 0;
                lastPage = wheel.ActivePage; selected = hovered = hoveredHubPage = -1; hubHovered = false;
            }
            if (selected >= wheel.Count) selected = -1;
            WheelTitle.Text = T("快捷轮盘", "Quick wheel");
            EnableLabel.Text = T("启用", "Enable");
            Clear.Content = T("清空", "Clear");
            Master.IsOn = wheel.Enabled;
            TriggerText.Text = wheel.Trigger switch
            {
                WheelTrigger.X1 => T("侧键 X1", "Mouse X1"),
                WheelTrigger.X2 => T("侧键 X2", "Mouse X2"),
                WheelTrigger.Middle => T("鼠标中键", "Middle mouse"),
                _ => wheel.EffectiveKeyboardTrigger
            };
            bool failed = wheel.Enabled && App.WheelRegistrationError != 0;
            TriggerWarning.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            string tip = TriggerText.Text + " · " + (failed
                ? T("注册失败，点击更换触发键", "Registration failed. Click to change trigger.")
                : T("按住呼出、松手执行。点击更换触发键", "Hold to open, release to run. Click to change trigger."));
            ToolTipService.SetToolTip(TriggerChip, tip);
            SetAccessibleName(TriggerChip, tip);

            // Compact numbered page buttons [1][2][+]
            PageTabs.Children.Clear();
            for (int i = 0; i < wheel.Pages.Length; i++)
            {
                int page = i;
                bool active = i == wheel.ActivePage;
                var tab = Button((i + 1).ToString(), async (_, _) => await GoTo(page));
                tab.MinWidth = 24;
                tab.Height = 24;
                tab.Padding = new(6, 0, 6, 0);
                tab.CornerRadius = new(6);
                tab.FontSize = 11.5;
                tab.BorderThickness = new(0);
                tab.Background = active ? Ink("WheelPanel") : Transparent;
                tab.Foreground = active ? Foreground : Ink("WheelMuted");
                tab.FontWeight = active ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium;
                SetAccessibleName(tab, PageName(i), "Settings.Wheel.Page." + i);
                if (wheel.Pages.Length > 1)
                {
                    ToolTipService.SetToolTip(tab, PageName(i) + " · " + T("右键可删除此页", "Right-click to delete page"));
                    var menu = new MenuFlyout();
                    var del = new MenuFlyoutItem { Text = T("删除", "Delete") + " " + PageName(i) };
                    del.Click += async (_, _) => await save(w => w.DeletePage(page));
                    menu.Items.Add(del);
                    tab.ContextFlyout = menu;
                }
                else
                {
                    ToolTipService.SetToolTip(tab, PageName(i));
                }
                PageTabs.Children.Add(tab);
            }
            AddPage.Visibility = wheel.Pages.Length < 5 ? Visibility.Visible : Visibility.Collapsed;
            AddPage.IsEnabled = wheel.Pages.Length < 5;

            SyncHeaderDropDowns();
            UpdateHintText();
            BuildLibrary();
            DrawWheel();
            if (animatePageTurn)
                Controls.WorkspaceMotion.PlayWheelPageTurn(DialRing, DialHub, lastFlipDirection);
        }
        finally { rendering = false; }
    }

    private void SyncHeaderDropDowns()
    {
        StyleDropDown.ItemsSource = new SelectionOption[]
        {
            new((int)WheelStyle.Petals, T("浮玉分瓣", "Petals")),
            new((int)WheelStyle.Disc, T("流光圆盘", "Disc")),
            new((int)WheelStyle.Cards, T("卡片星环", "Cards")),
            new((int)WheelStyle.Minimal, T("极简细环", "Minimal"))
        };
        StyleDropDown.SelectedValue = (int)wheel.Style;

        CountDropDown.ItemsSource = new SelectionOption[]
        {
            new(4, "4 " + T("格", "slots")),
            new(6, "6 " + T("格", "slots")),
            new(8, "8 " + T("格", "slots"))
        };
        CountDropDown.SelectedValue = wheel.Count;
    }

    private async void StyleDropDown_Committed(object? sender, EventArgs e)
    {
        if (rendering) return;
        var style = (WheelStyle)StyleDropDown.SelectedValue;
        if (style != wheel.Style) await save(w => w with { Style = style });
    }

    private async void CountDropDown_Committed(object? sender, EventArgs e)
    {
        if (rendering) return;
        int count = CountDropDown.SelectedValue;
        if (count != wheel.Count) await save(w => w with { Count = count });
    }

    private async Task LoadFavorites()
    {
        try
        {
            presets = (await App.Presets.LoadAsync()).Items.Select(item => item.ToWheelAction()).ToArray();
            favorites = await App.ReadWheelFavoritesAsync();
            if (attached) BuildLibrary();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { Status(error.Message); }
    }

    private void BuildLibrary()
    {
        Batch.Content = batch ? T("✓ 连填中", "✓ Filling") : T("批量连填", "Batch fill");
        if (batch) { Batch.Background = Ink("WheelTint"); Batch.Foreground = Ink("WheelAccent"); }
        else { Batch.ClearValue(Control.BackgroundProperty); Batch.ClearValue(Control.ForegroundProperty); }
        Categories.Children.Clear();
        string[] ids = ["filekite", "file", "syskey"];
        string[] labels = [T("纸鸢", "FileKite"), T("文件与软件", "Files & apps"), T("系统与按键", "System & keys")];
        for (int i = 0; i < ids.Length; i++)
        {
            string cat = ids[i];
            var tab = Button(labels[i], (_, _) => { StopRecording(); category = cat; BuildLibrary(); }, category == cat);
            tab.HorizontalAlignment = HorizontalAlignment.Stretch; tab.FontSize = 12; tab.Padding = new(2, 3, 2, 3);
            tab.Background = Ink(category == cat ? "WheelPanel" : "WheelSoft"); tab.BorderThickness = new(0);
            SetAccessibleName(tab, labels[i], "Settings.Wheel.Tab." + cat); Grid.SetColumn(tab, i); Categories.Children.Add(tab);
        }
        LibraryItems.Children.Clear();
        string query = LibrarySearch.Text.Trim();
        if (category == "file" && query.Length == 0)
        {
            var choose = Button(T("选择文件或软件…", "Choose file or app…"), PickFile_Click);
            choose.HorizontalAlignment = HorizontalAlignment.Stretch;
            LibraryItems.Children.Add(choose);
            var sync = Button(T("同步悬浮搜索「常用软件」到空位", "Fill empty slots from pinned apps"), Sync_Click, true);
            sync.HorizontalAlignment = HorizontalAlignment.Stretch; LibraryItems.Children.Add(sync);
        }
        if (category == "syskey" && query.Length == 0)
        {
            if (creatorOpen) LibraryItems.Children.Add(Creator());
            else
            {
                var create = Button(T("+ 自定义快捷键与图标", "+ Custom shortcut and icon"), (_, _) => { creatorOpen = true; BuildLibrary(); }, true);
                create.HorizontalAlignment = HorizontalAlignment.Stretch; LibraryItems.Children.Add(create);
            }
        }
        var rows = wheel.CustomActions.Concat(WheelCatalog.BuiltIns).Concat(presets).Concat(favorites)
            .Where(a => SettingsInteraction.MatchesAction(a, category, query, Label(a), Description(a)));
        int visibleRows = 0;
        foreach (var action in rows) { LibraryItems.Children.Add(LibraryRow(action)); visibleRows++; }
        if (visibleRows == 0 && query.Length > 0) LibraryItems.Children.Add(Text(T("没有匹配的动作", "No matching actions"), 12, Ink("WheelMuted")));
        UpdateFooter();
    }

    private FrameworkElement LibraryRow(WheelAction action)
    {
        bool isPicked = batch && picked.Contains(action);
        var row = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new(8, 6, 8, 6),
            CornerRadius = new(8),
            BorderThickness = new(1),
            Background = isPicked ? Ink("WheelTint") : Transparent,
            BorderBrush = isPicked ? Ink("WheelAccent") : Transparent
        };
        SetAccessibleName(row, Label(action), "Settings.Wheel.Action." + action.Id);
        var grid = new Grid { ColumnSpacing = 8 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(28), new GridLength(1, GridUnitType.Star), GridLength.Auto })
            grid.ColumnDefinitions.Add(new() { Width = width });
        var grip = Text(batch ? isPicked ? "☑" : "☐" : "⋮⋮", 12, isPicked ? Ink("WheelAccent") : Ink("WheelFaint"));
        grid.Children.Add(grip);
        var mark = new Border { Width = 28, Height = 28, CornerRadius = new(7), Background = Ink("WheelSoft"), Child = ActionIcon(action, 15) };
        Grid.SetColumn(mark, 1); grid.Children.Add(mark);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        var title = Text(Label(action), 12.5);
        title.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
        names.Children.Add(title);
        names.Children.Add(Text(Description(action), 10.5, Ink("WheelMuted")));
        Grid.SetColumn(names, 2); grid.Children.Add(names);
        var plus = Text("+", 14, Ink("WheelFaint"));
        Grid.SetColumn(plus, 3); grid.Children.Add(plus);
        row.Child = grid;
        ToolTipService.SetToolTip(row, Label(action) + "\n" + Description(action));

        row.PointerEntered += (_, _) =>
        {
            if (isPicked || libraryPointerId.HasValue) return;
            row.Background = Ink("WheelSoft");
            row.BorderBrush = Ink("WheelBorder");
            plus.Foreground = Ink("WheelAccent");
        };
        row.PointerExited += (_, _) =>
        {
            if (isPicked || libraryPointerId.HasValue) return;
            row.Background = Transparent;
            row.BorderBrush = Transparent;
            plus.Foreground = Ink("WheelFaint");
        };
        row.PointerPressed += (_, e) => BeginLibraryPointer(row, action, e);
        row.PointerMoved += (_, e) => MoveLibraryPointer(e);
        row.PointerReleased += async (_, e) => await EndLibraryPointerAsync(row, action, e);
        row.PointerCaptureLost += (_, e) => CancelLibraryPointer(row, e);
        row.PointerCanceled += (_, e) => CancelLibraryPointer(row, e);

        if (action.Id.StartsWith("key-", StringComparison.Ordinal))
        {
            var menu = new MenuFlyout(); var item = new MenuFlyoutItem { Text = T("删除自定义动作", "Delete custom action") };
            item.Click += async (_, _) => await save(w => w with { CustomActions = w.CustomActions.Where(a => a.Id != action.Id).ToArray() });
            menu.Items.Add(item); row.ContextFlyout = menu;
        }
        return row;
    }

    private async Task SelectAction(WheelAction action)
    {
        if (batch) { if (!picked.Remove(action)) picked.Add(action); BuildLibrary(); return; }
        int target = selected >= 0 ? selected : Array.FindIndex(wheel.Pages[wheel.ActivePage].Slots, 0, wheel.Count, a => a == null);
        if (target < 0) { Status(T("当前页已满", "This page is full")); return; }
        int page = wheel.ActivePage;
        selected = -1;
        await save(w => w.Bind(page, target, action));
    }

    private void UpdateFooter()
    {
        Footer.Children.Clear();
        if (!batch)
        {
            var text = Text(T("支持从桌面拖入文件 / 文件夹 / 软件到左侧扇区", "Drop files, folders or apps from the desktop onto a slot"), 11, Ink("WheelMuted"));
            text.TextWrapping = TextWrapping.Wrap; text.TextAlignment = TextAlignment.Center;
            Footer.Children.Add(new Border { Background = Ink("WheelSoft"), CornerRadius = new(7), Padding = new(6), Child = text });
            return;
        }
        var flow = new SettingsFlowPanel { Gap = 5 };
        flow.Children.Add(Text(string.Format(T("已选 {0} 项", "{0} selected"), picked.Count), 12));
        flow.Children.Add(Button(T("取消", "Cancel"), (_, _) => { batch = false; picked.Clear(); BuildLibrary(); }));
        var apply = Button(T("一键填入空位", "Fill empty slots"), async (_, _) =>
        {
            int page = wheel.ActivePage; var chosen = picked.ToArray();
            batch = false; picked.Clear(); await save(w => w.Fill(page, chosen)); BuildLibrary();
        }, true);
        apply.IsEnabled = picked.Count > 0; flow.Children.Add(apply); Footer.Children.Add(flow);
    }

    private Task GoTo(int page)
    {
        lastFlipDirection = page >= wheel.ActivePage ? 1 : -1;
        return save(w => w with { ActivePage = Math.Clamp(page, 0, w.Pages.Length - 1) });
    }
    private Task JumpToPage(int page)
    {
        int target = Math.Clamp(page, 0, wheel.Pages.Length - 1);
        lastFlipDirection = RadialWheelSettings.ShortestFlipDirection(wheel.ActivePage, target, wheel.Pages.Length);
        return save(w => w with { ActivePage = target });
    }
    private Task Flip(int delta)
    {
        lastFlipDirection = delta >= 0 ? 1 : -1;
        return save(w => w with { ActivePage = (w.ActivePage + w.Pages.Length + delta) % w.Pages.Length });
    }
    private async void AddPage_Click(object sender, RoutedEventArgs e) => await save(w => w.AddPage());
    private void Close_Click(object sender, RoutedEventArgs e) => close();
    private void Trigger_Click(object sender, RoutedEventArgs e) => openShortcuts();

    private async void PickFile_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            if (await picker.PickSingleFileAsync() is { Path.Length: > 0 } file && attached)
                await SelectAction(WheelCatalog.FromPath(file.Path));
        }
        catch (Exception error) { Status(error.Message); }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        int page = wheel.ActivePage;
        if (!await confirmClear(page) || !attached || page != wheel.ActivePage) return;
        await save(w => w with { Pages = w.Pages.Select((p, i) => i == page ? p with { Slots = new WheelAction?[8] } : p).ToArray() });
        selected = -1;
    }
    private async void Enabled_Toggled(object sender, RoutedEventArgs e)
    {
        if (!rendering && attached && Master.IsOn != wheel.Enabled)
        { bool enabled = Master.IsOn; await save(w => w with { Enabled = enabled }); }
    }
    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        StopRecording(); if (attached) BuildLibrary();
    }
    private void Batch_Click(object sender, RoutedEventArgs e)
    {
        batch = !batch; picked.Clear(); BuildLibrary();
    }
    private async void Sync_Click(object sender, RoutedEventArgs e)
    {
        await LoadFavorites();
        if (!attached) return;
        int page = wheel.ActivePage;
        var apps = favorites.Where(a => !wheel.Pages[page].Slots.Take(wheel.Count).Contains(a)).ToArray();
        int room = wheel.Pages[page].Slots.Take(wheel.Count).Count(a => a == null);
        if (apps.Length == 0 || room == 0) { Status(room == 0 ? T("当前页已满", "This page is full") : T("没有可添加的常用软件", "No new pinned apps")); return; }
        await save(w => w.Fill(page, apps));
    }

    private void Editor_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Body == null || ActualWidth <= 0) return;
        bool stack = ActualWidth < 560;
        Body.ColumnDefinitions[1].Width = new GridLength(stack ? 0 : 276);
        Body.RowDefinitions[0].Height = stack ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(Library, stack ? 0 : 1); Grid.SetRow(Library, stack ? 1 : 0);
        Stage.Height = stack ? Math.Clamp(ActualWidth + 44, 320, 420) : double.NaN;
        Library.Height = stack ? 360 : double.NaN;
        BodyScroll.VerticalScrollMode = stack ? ScrollMode.Enabled : ScrollMode.Disabled;
        BodyScroll.VerticalScrollBarVisibility = stack ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        bool twoLines = ActualWidth < 870;
        Grid.SetColumn(HeaderTools, twoLines ? 0 : 1); Grid.SetRow(HeaderTools, twoLines ? 1 : 0);
        Grid.SetColumnSpan(HeaderLeft, twoLines ? 2 : 1);
        Grid.SetColumnSpan(HeaderTools, twoLines ? 2 : 1);
        WheelHeader.RowSpacing = twoLines ? 6 : 0;
    }
}
