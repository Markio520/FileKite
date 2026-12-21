using System.Runtime.InteropServices;
using System.Text;
using FileAssistant.App.Controls;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Persistence;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog : ContentDialog
{
    private sealed record Page(string Id, string Zh, string En, string Description, string EnglishDescription, string Icon);
    private sealed record Section(Page Page, string Title, string Keywords, StackPanel View, FrameworkElement Header, TextBlock Heading, bool ShowHeading);

    private static readonly Page[] Pages =
    [
        new("general", "常规", "General", "配置界面语言、启动和关闭行为，以及文件列表的操作习惯。",
            "Choose your language, startup and closing behavior, and file list actions.", "\uE7F4"),
        new("appearance", "外观", "Appearance", "自定义窗口色彩模式、精选主题方案、导航结构与视觉密度。",
            "Customize color mode, theme palettes, navigation layout, and visual density.", "\uE706"),
        new("shortcuts", "快捷键", "Shortcuts", "管理快捷键、文件筐、托盘拖入和游戏免打扰。",
            "Manage shortcuts, the file shelf, tray drops, and Do Not Disturb.", "\uE765"),
        new("wheel", "快捷轮盘", "Quick wheel", "编辑轮盘页面、样式与动作。", "Edit wheel pages, styles, and actions.", "\uE7C1"),
        new("batch", "批处理", "Batch Rules", "设置格式转换、创建改名、复制整理与清理任务的默认参数与并发策略。",
            "Set defaults for conversion, naming, copying, and cleanup, including concurrency and safeguards.", "\uE9E9"),
        new("search", "搜索与索引", "Search & Index", "管理本机 NTFS 索引、监听盘符、排除目录与快速预览行为。",
            "Manage the local NTFS index, included volumes, excluded directories, and Quick Look.", "\uE721"),
        new("engines", "引擎管理", "Engines", "查看与维护本机离线图像、音视频、PDF、Office 及软件卸载引擎。",
            "Check and manage the local image, media, PDF, Office, and uninstall engines.", "\uE81E"),
        new("ai", "AI 插件", "AI & MCP", "在智能体侧边栏或独立小窗使用纸鸢的空间、搜索、暂存、批处理与清理工作台。",
            "Use FileKite in an agent sidebar or companion window to browse, search, stage, process, and clean up files.", "\uE99A"),
        new("storage", "存储与数据", "Storage & Data", "查看缓存与索引的空间占用，清理临时数据，迁移配置或重置偏好。",
            "Review storage usage, clear temporary data, transfer settings, or restore defaults.", "\uEDA2"),
        new("about", "关于", "About", "应用版本、运行环境、更新检查、隐私与第三方组件许可。",
            "View the app version, runtime information, updates, privacy, and third-party licenses.", "\uE946")
    ];

    public static bool IsOpen { get; private set; }
    public static bool IsRecordingShortcut { get; private set; }

    private readonly FrameworkElement themeRoot;
    private readonly List<Section> sections = [];
    private readonly HashSet<string> builtPages = [];
    private readonly List<Action<AppSettings>> settingBindings = [];
    private readonly List<(Page Page, ToggleButton Button, TextBlock Label)> nav = [];
    private readonly List<TextBlock> navGroupHeaders = [];
    private readonly List<Border> navCompactRules = [];
    private readonly DispatcherTimer badgeTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private readonly DispatcherTimer indexTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private AppSettings shown = App.Preferences.Current;
    private Page activePage;
    private Page buildingPage = Pages[0];
    private StringBuilder? sectionKeywords;
    private bool compact, openShelf;
    private int scrollRevision;

    private void RestoreScroll(double offset, bool shelf = false)
    {
        int revision = ++scrollRevision;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!opened || revision != scrollRevision || ShowingWheel) return;
            PageScroll.UpdateLayout();
            if (shelf && sections.FirstOrDefault(s => s.Page.Id == "shortcuts" && s.Title == T("桌面触点", "Desktop touchpoints")) is { } target)
                offset = Math.Max(0, target.View.TransformToVisual(BodyInset).TransformPoint(new(0, 0)).Y - 10);
            PageScroll.ChangeView(null, Math.Min(offset, PageScroll.ScrollableHeight), null, true);
        });
    }
    private bool applying;
    private bool changingSearch;
    private bool opened;
    private double? customWidth;
    private double? customHeight;
    private bool ShowingWheel => activePage.Id == "wheel" && query.Length == 0;
    private WheelEditorView? wheelEditor;
    private string query = "";
    private int saveSequence, saveFailure, pendingWrites;
    private TaskCompletionSource? writesFinished;
    private TaskCompletionSource<bool>? confirmation;
    private Control? confirmationReturnFocus;

    public SettingsDialog(FrameworkElement owner, bool selectEngines = false, string? initialPage = null)
    {
        InitializeComponent();
        XamlRoot = owner.XamlRoot;
        themeRoot = (FrameworkElement)App.Window.Content;
        RequestedTheme = themeRoot.ActualTheme;
        openShelf = initialPage == "shelf";
        if (openShelf) initialPage = "shortcuts";
        activePage = Pages.FirstOrDefault(p => p.Id == initialPage) ?? Pages.First(p => p.Id == (selectEngines ? "engines" : "appearance"));
        badgeTimer.Tick += (_, _) => { badgeTimer.Stop(); SaveBadgeHost.Visibility = Visibility.Collapsed; };
        indexTimer.Tick += (_, _) => RefreshIndexStatus(periodic: true);
        DialogDismiss.Attach(this);
        ResizableDialogShell.Attach(
            this,
            DialogLayout,
            minWidth: 520,
            minHeight: 380,
            onResized: (w, h) => { (customWidth, customHeight) = (w, h); Resize(); },
            onReset: () => { customWidth = customHeight = null; Resize(); });
        Opened += Dialog_Opened;
        Closed += Dialog_Closed;
        Closing += Dialog_Closing;
        LocalizeShell();
        Resize();
        ShowPage();
    }

    private void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        opened = true;
        IsOpen = true;
        themeRoot.ActualThemeChanged += ThemeChanged;
        XamlRoot.Changed += RootChanged;
        App.Preferences.Changed += PreferencesChanged;
        App.EngineSettings.PropertyChanged += EngineProgressChanged;
        App.EngineSettings.AvailabilityChanged += EngineAvailabilityChanged;
        ApplyPreferences();
        UpdateVisibleServices();
        nav.First(item => item.Page == activePage).Button.Focus(FocusState.Programmatic);
        if (openShelf) { openShelf = false; RestoreScroll(0, shelf: true); }
        if (App.Preferences.LoadError is { Length: > 0 } failure)
            Notify(T("无法读取已保存的设置", "Could not read saved settings"), failure, InfoBarSeverity.Warning);
    }

    private async void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (confirmation is not null) { args.Cancel = true; FinishConfirmation(false); }
        else if (wheelEditor?.IsRecording == true) { args.Cancel = true; wheelEditor.StopRecording(); }
        else if (IsRecordingShortcut) { args.Cancel = true; EndRecording(); }
        else if (!pendingQualitySave.IsCompleted || writesFinished is not null)
        {
            var deferral = args.GetDeferral();
            int before = saveFailure;
            try
            {
                await pendingQualitySave;
                if (writesFinished is { } writes) await writes.Task;
                if (saveFailure != before) args.Cancel = true;
            }
            finally { deferral.Complete(); }
        }
    }

    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        opened = false;
        IsOpen = false;
        wheelEditor?.StopRecording();
        WheelHost.Child = wheelEditor = null;
        EndRecording();
        FinishConfirmation(false);
        WorkspaceToast.DismissImmediate();
        indexTimer.Stop();
        badgeTimer.Stop();
        App.Preferences.Changed -= PreferencesChanged;
        App.EngineSettings.PropertyChanged -= EngineProgressChanged;
        App.EngineSettings.AvailabilityChanged -= EngineAvailabilityChanged;
        themeRoot.ActualThemeChanged -= ThemeChanged;
        XamlRoot.Changed -= RootChanged;
        ClearPageReferences();
        sections.Clear();
        builtPages.Clear();
        settingBindings.Clear();
        SectionsHost.Children.Clear();
    }

    private void ThemeChanged(FrameworkElement sender, object args)
    {
        if (RequestedTheme == themeRoot.ActualTheme) return;
        RequestedTheme = themeRoot.ActualTheme;
        if (!opened) return;
        if (confirmation is not null || IsRecordingShortcut) { Rebind(); return; }
        var offset = PageScroll.VerticalOffset;
        ClearPageReferences();
        sections.Clear();
        builtPages.Clear();
        settingBindings.Clear();
        SectionsHost.Children.Clear();
        LocalizeShell();
        Resize();
        ShowPage();
        RestoreScroll(offset);
    }
    private void RootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Resize();
    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    private void Resize()
    {
        var root = XamlRoot.Size;
        var maxW = Math.Max(320, root.Width - (root.Width < 660 ? 16 : 24));
        var maxH = Math.Max(280, root.Height - (root.Height < 480 ? 16 : 24));
        var width = customWidth.HasValue
            ? Math.Clamp(customWidth.Value, Math.Min(520, maxW), maxW)
            : Math.Max(0, Math.Min(920, root.Width - (root.Width < 660 ? 16 : 48)));
        var height = customHeight.HasValue
            ? Math.Clamp(customHeight.Value, Math.Min(380, maxH), maxH)
            : Math.Max(0, Math.Min(604, root.Height - (root.Height < 480 ? 16 : 48)));
        DialogLayout.Width = Math.Floor(width / 2d) * 2d;
        DialogLayout.Height = Math.Floor(height / 2d) * 2d;
        compact = width < 660;
        SidebarColumn.Width = new(compact ? 56 : width < 820 ? 170 : 216);
        Rail.Padding = compact ? new(5, 14, 5, 12) : new(12, 16, 12, 12);
        var inset = compact ? 14 : width < 820 ? 22 : 34;
        HeadingArea.Margin = new(inset, compact ? 12 : 20, compact ? 12 : 24, compact ? 12 : 14);
        HeaderActions.Margin = new(0);
        BodyInset.Padding = new(inset, compact ? 12 : 18, width >= 820 ? inset + 4 : inset, 32);
        RailTitle.Visibility = SearchHost.Visibility = BrandText.Visibility = Visible(!compact);
        RailFooter.Padding = compact ? new(0, 10, 0, 0) : new(8, 10, 8, 0);
        RailBrandIcon.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        CompactFind.Visibility = Visible(compact);
        CompactSearch.Visibility = Visible(compact);
        foreach (var header in navGroupHeaders) header.Visibility = Visible(!compact);
        foreach (var rule in navCompactRules) rule.Visibility = Visible(compact);
        foreach (var (_, button, label) in nav)
        {
            label.Visibility = Visible(!compact);
            button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        }
    }

    private void LocalizeShell()
    {
        RailTitle.Text = T("设置", "Settings");
        BrandText.Text = InterfaceText.Brand;
        AppIconAssets.SetImage(RailBrandIcon, App.Preferences.Current.AppIcon);
        var find = T("查找设置", "Find a setting");
        SettingsSearch.PlaceholderText = CompactSearch.PlaceholderText = find;
        AutomationProperties.SetName(this, RailTitle.Text);
        AutomationProperties.SetName(SettingsSearch, find);
        AutomationProperties.SetName(CompactSearch, find);
        NameControl(CompactFind, find);
        NameControl(CloseSettings, T("关闭设置（Esc）", "Close settings (Esc)"));
        AutomationProperties.SetName(NavigationList, T("设置分类", "Settings categories"));
        NoResults.Text = T("未找到匹配的设置项。可以试试「语言」「托盘」「主题」「FFmpeg」「缓存」或「MIT」。",
            "No matching settings. Try language, tray, theme, FFmpeg, cache, or MIT.");
        nav.Clear();
        navGroupHeaders.Clear();
        navCompactRules.Clear();
        NavigationList.Children.Clear();
        foreach (var page in Pages)
        {
            if (page.Id is "general" or "batch" or "engines")
            {
                var groupTitle = page.Id switch
                {
                    "general" => T("偏好设置", "Preferences"),
                    "batch" => T("工作流", "Workflow"),
                    _ => T("扩展与系统", "Extensions & system")
                };
                var groupLabel = new TextBlock
                {
                    Text = groupTitle,
                    Style = LocalStyle("SettingGroupLabel"),
                    Visibility = Visible(!compact)
                };
                if (page.Id == "general") groupLabel.Margin = new(10, 2, 8, 3);
                NavigationList.Children.Add(groupLabel);
                navGroupHeaders.Add(groupLabel);
                if (page.Id != "general")
                {
                    var compactRule = new Border
                    {
                        Height = 1,
                        Margin = new(8, 6, 8, 6),
                        Style = LocalStyle("SettingRule"),
                        Visibility = Visible(compact)
                    };
                    NavigationList.Children.Add(compactRule);
                    navCompactRules.Add(compactRule);
                }
            }
            var title = T(page.Zh, page.En);
            var label = new TextBlock { Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Visibility = Visible(!compact) };
            var button = new ToggleButton
            {
                Style = LocalStyle("SettingNavigationItem"),
                Content = Horizontal(10, Icon(page.Icon, 15), label)
            };
            NameControl(button, title, "Settings.Nav." + page.Id);
            button.Click += (_, _) => QueueNavigation(page.Id);
            NavigationList.Children.Add(button);
            nav.Add((page, button, label));
        }
    }

    internal void SelectCategory(string id)
    {
        if (id != "shelf" && !Pages.Any(page => page.Id == id)) return;
        FinishConfirmation(false);
        Navigate(id);
    }

    private void QueueNavigation(string id)
    {
        // A click may still be in WinUI's input dispatch while page creation changes the visual tree.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (opened) Navigate(id);
        });
    }

    private void Navigate(string id)
    {
        EndRecording();
        bool shelf = id == "shelf";
        activePage = Pages.First(p => p.Id == (shelf ? "shortcuts" : id));
        MessageBar.IsOpen = false;
        SetSearchText("");
        ShowPage();
        var target = nav.First(item => item.Page == activePage).Button;
        if (!ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), target))
            target.Focus(FocusState.Programmatic);
        RestoreScroll(0, shelf);
    }

    private void SettingsSearch_Changed(object sender, TextChangedEventArgs args)
    {
        if (changingSearch || SectionsHost is null || ((TextBox)sender).Text.Trim() == query) return;
        scrollRevision++;
        EndRecording();
        SetSearchText(((TextBox)sender).Text);
        ShowPage();
        PageScroll.ChangeView(null, 0, null, true);
    }
    private void SetSearchText(string value)
    {
        changingSearch = true;
        try
        {
            query = value.Trim();
            if (SettingsSearch.Text != value) SettingsSearch.Text = value;
            if (CompactSearch.Text != value) CompactSearch.Text = value;
        }
        finally { changingSearch = false; }
    }
    private void CompactFind_Click(object sender, RoutedEventArgs e)
    {
        if (ShowingWheel) Navigate("general");
        CompactSearch.Focus(FocusState.Keyboard);
    }

    private void ShowPage()
    {
        var searching = query.Length > 0;
        Resize();
        WheelHost.Visibility = Visible(ShowingWheel);
        HeadingDivider.Visibility = PageScroll.Visibility = Visible(!ShowingWheel);
        if (ShowingWheel)
        {
            if (wheelEditor == null)
            {
                wheelEditor = new WheelEditorView(edit => Save(s => s with { Wheel = edit(s.Wheel) }), Hide,
                    () => QueueNavigation("shortcuts"),
                    page => ConfirmAsync(T("清空当前页？", "Clear this page?"),
                        T($"将清空第 {page + 1} 页的全部槽位，其他页面不变。", $"All slots on page {page + 1} will be cleared. Other pages are unchanged."),
                        T("清空本页", "Clear page"), danger: true));
                WheelHost.Child = wheelEditor;
            }
            wheelEditor.RefreshSettings();
        }
        else wheelEditor?.StopRecording();
        foreach (var page in searching ? Pages : [activePage]) EnsurePage(page);
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int count = 0;
        foreach (var section in sections)
        {
            var show = searching ? terms.All(term => section.Keywords.Contains(term, StringComparison.OrdinalIgnoreCase)) : section.Page == activePage;
            section.View.Visibility = Visible(show);
            if (!show) continue;
            count++;
            section.Header.Visibility = Visible(section.ShowHeading || searching);
            section.Heading.Text = searching ? T(section.Page.Zh, section.Page.En) + "  ›  " + section.Title : section.Title;
        }
        foreach (var (page, button, _) in nav) button.IsChecked = !searching && page == activePage;
        var pageTitle = activePage.Id == "about" ? InterfaceText.Brand : T(activePage.Zh, activePage.En);
        PageTitle.Text = searching ? T("搜索结果", "Search results") : pageTitle;
        PageDescription.Text = searching
            ? string.Format(T("“{0}”匹配 {1} 个设置分组", "“{0}” matches {1} settings groups"), query, count)
            : T(activePage.Description, activePage.EnglishDescription);
        NoResults.Visibility = Visible(count == 0);
        UpdateVisibleServices();
    }

    private void EnsurePage(Page page)
    {
        if (!builtPages.Add(page.Id)) return;
        buildingPage = page;
        switch (page.Id)
        {
            case "general": BuildGeneral(); break;
            case "appearance": BuildAppearance(); break;
            case "shortcuts": BuildShortcuts(); break;
            case "wheel":
                AddSection("快捷轮盘", "Quick wheel", "轮盘 场景 多页 样式 动作 wheel radial pages styles actions", cards =>
                    cards.Children.Add(ActionButton(T("编辑快捷轮盘", "Edit quick wheel"), () => { Navigate("wheel"); return Task.CompletedTask; })));
                break;
            case "batch": BuildBatch(); break;
            case "search": BuildSearch(); break;
            case "engines": BuildEngines(); break;
            case "ai": BuildAiPlugin(); break;
            case "storage": BuildStorage(); break;
            case "about": BuildAbout(); break;
        }
    }

    private void AddSection(string zh, string en, string aliases, Action<StackPanel> build, Func<FrameworkElement>? action = null, bool showHeading = true)
    {
        sectionKeywords = new();
        try
        {
            T(buildingPage.Zh, buildingPage.En);
            var title = T(zh, en);
            sectionKeywords.Append(' ').Append(aliases).Append(' ').Append(InterfaceText.Get(aliases, aliases, InterfaceLanguage.TraditionalChinese));
            var heading = Label(title, "SettingHeading");
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
            var command = action?.Invoke();
            if (command is Button headerButton) headerButton.Style = LocalStyle("SettingHeaderAction");
            var header = Pair(heading, command, 400);
            header.Margin = new(2, 0, 2, 0);
            var cards = new StackPanel { Spacing = 8 };
            build(cards);
            var root = new StackPanel { Spacing = 9, Visibility = Visibility.Collapsed };
            root.Children.Add(header);
            root.Children.Add(cards);
            var item = new Section(buildingPage, title, sectionKeywords.ToString(), root, header, heading, showHeading);
            int pageIndex = Array.IndexOf(Pages, buildingPage);
            int index = sections.FindIndex(s => Array.IndexOf(Pages, s.Page) > pageIndex);
            if (index < 0) index = sections.Count;
            sections.Insert(index, item);
            SectionsHost.Children.Insert(index, root);
        }
        finally { sectionKeywords = null; }
    }

    private string T(string zh, string en)
    {
        var result = InterfaceText.Get(zh, en);
        if (sectionKeywords is not null)
            sectionKeywords.Append(' ').Append(zh).Append(' ').Append(en).Append(' ')
                .Append(InterfaceText.Get(zh, en, InterfaceLanguage.TraditionalChinese));
        return result;
    }

    private void Bind(Action<AppSettings> apply)
    {
        settingBindings.Add(apply);
        var previous = applying;
        applying = true;
        try { apply(App.Preferences.Current); }
        finally { applying = previous; }
    }

    private void Rebind()
    {
        applying = true;
        try { foreach (var bind in settingBindings) bind(App.Preferences.Current); }
        finally { applying = false; }
    }

    private void PreferencesChanged(object? sender, EventArgs args)
    {
        if (DispatcherQueue.HasThreadAccess) ApplyPreferences();
        else DispatcherQueue.TryEnqueue(() => { if (opened) ApplyPreferences(); });
    }

    private void ApplyPreferences()
    {
        var previous = shown;
        shown = App.Preferences.Current;
        if (previous.Language != shown.Language)
        {
            var offset = PageScroll.VerticalOffset;
            wheelEditor?.StopRecording();
            wheelEditor?.LocalizeEditor();
            EndRecording();
            ClearPageReferences();
            sections.Clear();
            builtPages.Clear();
            settingBindings.Clear();
            SectionsHost.Children.Clear();
            MessageBar.IsOpen = false;
            LocalizeShell();
            Resize();
            ShowPage();
            RestoreScroll(offset);
        }
        else
        {
            Rebind();
            if (!ReferenceEquals(previous.Wheel, shown.Wheel) || previous.AppIcon != shown.AppIcon) wheelEditor?.RefreshSettings();
        }
        if (previous.AppIcon != shown.AppIcon) AppIconAssets.SetImage(RailBrandIcon, shown.AppIcon);
        if (previous.FfmpegPath != shown.FfmpegPath || previous.OfficePath != shown.OfficePath)
        {
            enginesChecked = false;
            UpdateVisibleServices();
        }
        if (previous.IndexedVolumes != shown.IndexedVolumes || previous.PrewarmIndex != shown.PrewarmIndex) indexMetadataDirty = true;
        if (previous.Units != shown.Units) { UpdateStorageFigures(); UpdateEngineCards(); RefreshIndexStatus(); }
    }

    private bool SectionVisible(string page, string? zh = null) =>
        sections.Any(s => s.Page.Id == page && (zh is null || s.Title == zh) && s.View.Visibility == Visibility.Visible);

    private void UpdateVisibleServices()
    {
        if (!opened) return;
        if (indexTitle is not null && SectionVisible("search", T("NTFS 全盘索引", "NTFS volume index")))
        {
            if (!indexTimer.IsEnabled) { RefreshIndexStatus(); indexTimer.Start(); }
            LoadIndexDrives();
        }
        else { indexTimer.Stop(); indexDotBreath?.Stop(); }
        if (SectionVisible("ai") && initialClientRefresh is { } loadClients)
        {
            initialClientRefresh = null;
            _ = loadClients();
        }
        if (SectionVisible("engines")) LoadEngines();
        if (SectionVisible("storage", T("应用本地数据占用", "Local app storage"))) LoadStorage();
    }

    private void ClearPageReferences()
    {
        indexTimer.Stop();
        indexDotBreath?.Stop();
        indexDotBreath = null;
        indexTitle = indexDescription = indexPillText = null;
        indexPill = indexPillDot = null;
        indexSync = indexRebuild = indexFast = null;
        volumeHost = null;
        initialClientRefresh = null;
        clientScanRevision++;
        engineRows.Clear();
        engineFeedback = null;
        engineRecheck = null;
        storageUpdate = null;
        wheelTriggerDropDown = null;
        wheelTriggerRecordButton = null;
    }

    private async Task Save(Func<AppSettings, AppSettings> update)
    {
        var previousWheel = App.Preferences.Current.Wheel;
        int sequence = ++saveSequence;
        int previousFailure = saveFailure;
        if (pendingWrites++ == 0) writesFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        badgeTimer.Stop();
        SaveBadge.Text = T("正在保存…", "Saving…");
        SaveBadgeCheck.Visibility = Visibility.Collapsed;
        SaveBadgeHost.Visibility = Visibility.Visible;
        try
        {
            await App.Preferences.UpdateAsync(update);
            if (!opened || sequence != saveSequence) return;
            if (saveFailure == previousFailure) MessageBar.IsOpen = false;
            var current = App.Preferences.Current.Wheel;
            if (previousWheel != current && current.Enabled && App.WheelRegistrationError != 0)
            {
                WarnRegistration();
                wheelEditor?.RefreshSettings();
                return;
            }
            ShowSaved();
            if (ShowingWheel) wheelEditor?.ShowSaved();
        }
        catch (Exception error)
        {
            saveFailure++;
            App.ReportFailure(error);
            if (!opened) return;
            ApplyPreferences();
            wheelEditor?.RefreshSettings();
            if (sequence == saveSequence) SaveBadgeHost.Visibility = Visibility.Collapsed;
            Notify(T("未能保存设置", "Could not save this setting"), FormatActionError(error), InfoBarSeverity.Error);
        }
        finally
        {
            if (--pendingWrites == 0)
            {
                writesFinished?.TrySetResult();
                writesFinished = null;
            }
        }
    }

    private void ShowSaved()
    {
        SaveBadge.Text = T("已保存", "Saved");
        SaveBadgeCheck.Visibility = Visibility.Visible;
        SaveBadgeHost.Visibility = Visibility.Visible;
        badgeTimer.Stop();
        badgeTimer.Start();
    }
    private void Notify(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational,
        Microsoft.UI.Xaml.Controls.Primitives.ButtonBase? action = null)
    {
        if (!opened) return;
        MessageBar.IsOpen = false;
        WorkspaceToast.Show(XamlRoot, ActualTheme, title, message, severity, action, hostContainer: ToastOverlay);
    }

    private string FormatActionError(Exception error)
    {
        if (error is SettingsFileWriteDeniedException denied)
        {
            return IsLowIntegrityProcess()
                ? T("当前纸鸢从受限（低完整性）目录启动，无法写入设置。请从托盘退出后，再从正常安装目录打开。",
                    "FileKite is running from a restricted (low-integrity) folder and cannot write settings. Quit from the tray and reopen from its normal installation folder.")
                  + Environment.NewLine + denied.FilePath
                : T("当前无法写入设置文件，请确认文件及所在目录可写。",
                    "FileKite cannot write the settings file. Check that the file and its folder are writable.")
                  + Environment.NewLine + denied.FilePath;
        }

        if (error is UnauthorizedAccessException)
        {
            return IsLowIntegrityProcess()
                ? T("当前纸鸢从受限（低完整性）目录启动，Windows 拒绝写入此路径。请从托盘退出后，再从正常安装目录打开。",
                    "FileKite is running from a restricted (low-integrity) folder and Windows denied writing this path. Quit from the tray and reopen from its normal installation folder.")
                  + Environment.NewLine + error.Message
                : T("Windows 拒绝了本次写入操作，请确认目标文件未被只读或占用。",
                    "Windows denied this write operation. Check that the target file is not read-only or locked.")
                  + Environment.NewLine + error.Message;
        }

        return error.Message;
    }

    private static bool IsLowIntegrityProcess()
    {
        const uint tokenQuery = 0x0008;
        const int tokenIntegrityLevel = 25;
        const uint mediumRid = 0x2000;
        if (!OpenProcessToken(GetCurrentProcess(), tokenQuery, out var token)) return false;
        try
        {
            GetTokenInformation(token, tokenIntegrityLevel, IntPtr.Zero, 0, out var needed);
            if (needed <= 0) return false;
            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetTokenInformation(token, tokenIntegrityLevel, buffer, needed, out _)) return false;
                var sid = Marshal.ReadIntPtr(buffer);
                if (sid == IntPtr.Zero) return false;
                var countPtr = GetSidSubAuthorityCount(sid);
                if (countPtr == IntPtr.Zero) return false;
                byte count = Marshal.ReadByte(countPtr);
                if (count == 0) return false;
                var ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
                if (ridPtr == IntPtr.Zero) return false;
                uint rid = unchecked((uint)Marshal.ReadInt32(ridPtr));
                return rid < mediumRid;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { return false; }
        finally { CloseHandle(token); }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass,
        IntPtr tokenInformation, uint tokenInformationLength, out uint returnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint subAuthority);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private async Task<bool> ConfirmAsync(string title, string details, string accept, bool danger = false)
    {
        if (!opened || confirmation is not null) return false;
        EndRecording();
        confirmationReturnFocus = FocusManager.GetFocusedElement(XamlRoot) as Control;
        var pending = confirmation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfirmTitle.Text = title;
        ConfirmDetails.Text = details;
        ConfirmAccept.Content = accept;
        ConfirmCancel.Content = T("取消", "Cancel");
        ConfirmAccept.Style = LocalStyle(danger ? "SettingDangerPrimaryButton" : "SettingPrimaryButton");
        ConfirmIconGlyph.Glyph = danger ? "\uE7BA" : "\uE946";
        ConfirmIconHost.ClearValue(Border.BackgroundProperty);
        ConfirmIconHost.ClearValue(Border.BorderBrushProperty);
        ConfirmIconHost.Style = LocalStyle(danger ? "SettingConfirmIconDanger" : "SettingConfirmIconAccent");
        ConfirmIconGlyph.ClearValue(FontIcon.ForegroundProperty);
        ConfirmIconGlyph.Style = LocalStyle(danger ? "SettingConfirmGlyphDanger" : "SettingConfirmGlyphAccent");
        Rail.IsHitTestVisible = DetailPane.IsHitTestVisible = false;
        ConfirmationLayer.Visibility = Visibility.Visible;
        ConfirmCancel.Focus(FocusState.Keyboard);
        return await pending.Task;
    }
    private void FinishConfirmation(bool accept)
    {
        if (confirmation is not { } pending) return;
        confirmation = null;
        ConfirmationLayer.Visibility = Visibility.Collapsed;
        Rail.IsHitTestVisible = DetailPane.IsHitTestVisible = true;
        if (opened) confirmationReturnFocus?.Focus(FocusState.Programmatic);
        confirmationReturnFocus = null;
        pending.TrySetResult(accept);
    }
    private void ConfirmCancel_Click(object sender, RoutedEventArgs e) => FinishConfirmation(false);
    private void ConfirmAccept_Click(object sender, RoutedEventArgs e) => FinishConfirmation(true);

    private void Dialog_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (confirmation is not null)
        {
            if (args.Key == VirtualKey.Escape) { args.Handled = true; FinishConfirmation(false); }
            else if (args.Key == VirtualKey.Tab)
            {
                args.Handled = true;
                (ConfirmCancel.FocusState != FocusState.Unfocused ? ConfirmAccept : ConfirmCancel).Focus(FocusState.Keyboard);
            }
            return;
        }
        if (wheelEditor?.IsRecording == true) { wheelEditor.RecordKey(args); return; }
        if (IsRecordingShortcut) { HandleShortcutKey(args); return; }
        if (args.Key == VirtualKey.F && Down(VirtualKey.Control))
        {
            args.Handled = true;
            if (compact && ShowingWheel) Navigate("general");
            var field = compact ? CompactSearch : SettingsSearch;
            field.Focus(FocusState.Keyboard);
            field.SelectAll();
            return;
        }
        if (args.Key == VirtualKey.Escape && query.Length > 0)
        { args.Handled = true; SetSearchText(""); ShowPage(); RestoreScroll(0); }
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
