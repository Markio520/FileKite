using System.Globalization;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    private bool explorerItemsExpanded;
    private void BuildGeneral()
    {
        AddSection("语言与启动", "Language & startup", "多语言 简体 繁体 英文 开机 Windows login system tray launch 右键 子菜单 资源管理器 shell context submenu", cards =>
        {
            var culture = CultureInfo.CurrentUICulture;
            var systemName = culture.TwoLetterISOLanguageName != "zh" ? "English" :
                culture.Name is "zh-TW" or "zh-HK" or "zh-MO" || culture.Name.Contains("Hant") ? "繁體中文" : "简体中文";
            cards.Children.Add(BentoGroup(g =>
            {
                g.ChoiceRow(T("界面语言", "Interface language"), s => s.Language, (s, v) => s with { Language = v },
                [
                    (InterfaceLanguage.System, string.Format(T("跟随系统（{0}）", "System default ({0})"), systemName)),
                    (InterfaceLanguage.SimplifiedChinese, "简体中文"), (InterfaceLanguage.TraditionalChinese, "繁體中文"),
                    (InterfaceLanguage.English, "English")
                ], T("切换主界面导航、操作栏与提示文本的显示语言", "Set the language for navigation, controls, and interface messages."), "\uE774");
                g.ChoiceRow(T("启动时打开页面", "Page to open at startup"), s => s.StartupModule, (s, v) => s with { StartupModule = v },
                [
                    ("last", T("上次关闭时停留的模块", "Last opened module")), ("workspace", T("文件暂存区", "Staging area")),
                    ("search", T("搜索与筛选", "Search & filter")), ("convert", T("格式转换", "Format conversion")),
                    ("space", T("空间分析", "Space analysis")), ("duplicates", T("文件查重", "Duplicate files")),
                    ("organize", T("复制与整理", "Copy & organize")),
                    ("naming", T("创建与改名", "Create & rename")), ("cleanup", T("卸载与清理", "Uninstall & cleanup")),
                    ("outputs", T("文件输出区", "Outputs"))
                ], glyph: "\uE80F");
                g.SwitchRow(T("开机自动启动", "Start at sign-in"), s => s.StartAtLogin, (s, v) => s with { StartAtLogin = v },
                    T("登录 Windows 后在系统托盘中启动", "Start quietly in the system tray when you sign in to Windows."), "\uE945");
            }));
            BuildExplorerMenuCard(cards);
        });
        AddSection("窗口与关闭行为", "Window & closing behavior", "最小化 拦截 任务 退出 关闭 驻留 置顶 记忆 常驻 win position",
            cards =>
        {
            cards.Children.Add(BentoGroup(g =>
            {
                g.ChoiceRow(T("点击主窗口关闭按钮（✕）时", "When closing the main window"), s => s.CloseAction, (s, v) => s with { CloseAction = v },
                [
                    (CloseBehavior.Tray, T("最小化到系统托盘", "Minimize to the system tray")),
                    (CloseBehavior.Exit, T("直接退出程序", "Exit the app")), (CloseBehavior.Ask, T("每次询问", "Ask every time"))
                ], T("驻留托盘时可继续更新索引，并通过热键唤起窗口", "Keep indexing in the tray and bring back the window with a shortcut."), "\uE8BB");
                g.SwitchRow(T("后台有批处理任务时确认退出", "Confirm before exiting with active batch tasks"),
                    s => s.ConfirmBusyExit, (s, v) => s with { ConfirmBusyExit = v }, glyph: "\uE7BA");
                g.SwitchRow(T("窗口始终置顶", "Keep the window on top"), s => s.AlwaysOnTop, (s, v) => s with { AlwaysOnTop = v },
                    T("便于从资源管理器连续拖入文件", "Keep FileKite visible while dragging files from Explorer."), "\uE718");
                g.SwitchRow(T("跨重启记住窗口尺寸、屏幕位置与分栏比例", "Remember window size, position, and pane widths"),
                    s => s.RememberWindow, (s, v) => s with { RememberWindow = v }, glyph: "\uE91B");
            }));
        });
        AddSection("列表交互与显示单位", "File lists & units", "双击 容量 分组 移出 移除 文件扩展 Windows Explorer locate group", cards =>
        {
            cards.Children.Add(BentoGroup(g =>
            {
                g.ChoiceRow(T("双击列表中的文件时", "When double-clicking a file"), s => s.DoubleClick, (s, v) => s with { DoubleClick = v },
                [
                    (FileDoubleClick.Open, T("使用系统默认程序打开", "Open with the default app")),
                    (FileDoubleClick.Preview, T("打开内置快速预览", "Open Quick Look")),
                    (FileDoubleClick.Reveal, T("在资源管理器中定位", "Show in File Explorer"))
                ], glyph: "\uE8A7");
                g.ChoiceRow(T("容量与文件大小单位制", "File size units"), s => s.Units, (s, v) => s with { Units = v },
                [
                    (SizeUnits.Classic, "KB / MB / GB (1024)"), (SizeUnits.Binary, T("KiB / MiB / GiB（二进制）", "KiB / MiB / GiB (binary)")),
                    (SizeUnits.Decimal, "KB / MB / GB (1000)")
                ], glyph: "\uE9D9");
                g.SwitchRow(T("移出非空软件分组前询问确认", "Confirm before removing a nonempty group"),
                    s => s.ConfirmNonemptyGroup, (s, v) => s with { ConfirmNonemptyGroup = v },
                    T("只移除软件内的引用，磁盘上的文件保留", "Removing a group leaves its files on disk."), "\uE8B7");
            }));
        });
    }

    private void BuildExplorerMenuCard(StackPanel cards)
    {
        var countText = Label("", "SettingCaption");
        countText.FontSize = 11;
        var countPill = new Border
        {
            Style = LocalStyle("SettingAccentPill"),
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
            UseLayoutRounding = true, Child = countText
        };
        var titleRow = Flow(8, Label(T("资源管理器右键菜单", "File Explorer context menu")), countPill);
        var caption = Label("", "SettingCaption");
        var headerText = new StackPanel { Spacing = 2, VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center };
        headerText.Children.Add(titleRow);
        headerText.Children.Add(caption);
        var iconBadge = IconBadge("\uE8B7");
        var masterSwitch = Switch(T("资源管理器右键菜单", "File Explorer context menu"), s => s.ExplorerMenu, (s, v) => s with { ExplorerMenu = v });
        var header = new Grid { ColumnSpacing = 12, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch, Padding = new(0, 4, 0, 4), UseLayoutRounding = true };
        header.ColumnDefinitions.Add(new() { Width = new(1, Microsoft.UI.Xaml.GridUnitType.Star) });
        header.ColumnDefinitions.Add(new() { Width = Microsoft.UI.Xaml.GridLength.Auto });
        header.Children.Add(Leading(iconBadge, headerText));
        Grid.SetColumn(masterSwitch, 1);
        header.Children.Add(masterSwitch);

        var body = new StackPanel { Spacing = 12, UseLayoutRounding = true };
        var subBar = new Grid { ColumnSpacing = 8 };
        subBar.ColumnDefinitions.Add(new() { Width = new(1, Microsoft.UI.Xaml.GridUnitType.Star) });
        subBar.ColumnDefinitions.Add(new() { Width = Microsoft.UI.Xaml.GridLength.Auto });
        subBar.Children.Add(Label(T("点击即可勾选或取消显示在右键二级菜单中的操作", "Click to toggle actions shown in the File Explorer submenu"), "SettingCaption"));
        var commonBtn = new Button { Content = T("仅常用", "Common"), Style = LocalStyle("SettingTextLinkButton") };
        var allBtn = new Button { Content = T("全选", "Select all"), Style = LocalStyle("SettingTextLinkButton") };
        commonBtn.Click += async (_, _) => await Save(s => s with
        {
            ExplorerItems = ExplorerMenuItems.Stage | ExplorerMenuItems.Search | ExplorerMenuItems.Rename | ExplorerMenuItems.Convert | ExplorerMenuItems.Unlock
        });
        allBtn.Click += async (_, _) => await Save(s => s with { ExplorerItems = ExplorerMenuItems.All });
        var quickActions = Horizontal(2, commonBtn, Label("·", "SettingCaption"), allBtn);
        Grid.SetColumn(quickActions, 1);
        subBar.Children.Add(quickActions);
        body.Children.Add(subBar);

        (int Group, string Title, int Columns)[] groups =
        [
            (0, T("常用与批处理", "Common & batch"), 3),
            (1, T("空间与查重", "Space & duplicates"), 2),
            (2, T("占用诊断", "Lock diagnostics"), 2)
        ];
        foreach (var group in groups)
        {
            var entries = ExplorerMenuCatalog.Commands.Where(c => c.Group == group.Group).ToArray();
            if (entries.Length == 0) continue;
            var section = new StackPanel { Spacing = 6 };
            var groupLabel = Label(group.Title, "SettingCaption");
            groupLabel.FontSize = 12;
            section.Children.Add(groupLabel);
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            for (int c = 0; c < group.Columns; c++) grid.ColumnDefinitions.Add(new());
            for (int i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (i % group.Columns == 0) grid.RowDefinitions.Add(new() { Height = Microsoft.UI.Xaml.GridLength.Auto });
                var label = T(entry.Label, entry.English);
                var content = Horizontal(7, new FontIcon { Glyph = ExplorerItemGlyph(entry.Item), FontSize = 13 },
                    new TextBlock { Text = label, FontSize = 12, TextTrimming = Microsoft.UI.Xaml.TextTrimming.CharacterEllipsis });
                var item = new CheckBox { Style = LocalStyle("ExplorerCommandChipStyle"), Content = content };
                NameControl(item, label);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, "Explorer" + entry.Item);
                Bind(s =>
                {
                    item.IsChecked = (s.ExplorerItems & entry.Item) != 0;
                    item.IsEnabled = s.ExplorerMenu;
                });
                item.Click += async (_, _) =>
                {
                    bool enabled = item.IsChecked == true;
                    await Save(s => s with { ExplorerItems = enabled ? s.ExplorerItems | entry.Item : s.ExplorerItems & ~entry.Item });
                };
                Grid.SetRow(item, i / group.Columns);
                Grid.SetColumn(item, i % group.Columns);
                grid.Children.Add(item);
            }
            section.Children.Add(grid);
            body.Children.Add(section);
        }

        Bind(s =>
        {
            int selected = ExplorerMenuCatalog.Commands.Count(c => (s.ExplorerItems & c.Item) != 0);
            countText.Text = s.ExplorerMenu
                ? string.Format(T("已选 {0} / {1} 项", "{0} / {1} selected"), selected, ExplorerMenuCatalog.Commands.Length)
                : T("已关闭", "Off");
            body.Visibility = Visible(s.ExplorerMenu);
            if (s.ExplorerMenu && selected == 0)
                caption.Foreground = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "SystemFillColorCautionBrush");
            else caption.ClearValue(TextBlock.ForegroundProperty);
            caption.Text = s.ExplorerMenu && selected == 0
                ? T("尚未勾选任何操作，右键菜单将不会显示。", "No actions selected. The context menu will be hidden.")
                : s.ExplorerMenu
                ? T("展开选择右键操作。Windows 11 可在“显示更多选项”中找到纸鸢。", "Expand to choose actions. On Windows 11, look under Show more options.")
                : T("开启后可自定义右键操作，已选项目会保留。", "Enable to customize actions. Your choices are kept.");
        });

        var commands = new Expander
        {
            Style = LocalStyle("SettingExpander"),
            Header = header, Content = body, IsExpanded = explorerItemsExpanded,
            UseLayoutRounding = true
        };
        commands.RegisterPropertyChangedCallback(Expander.IsExpandedProperty, (sender, _) =>
        {
            if (((Expander)sender).IsExpanded && !masterSwitch.IsOn) commands.IsExpanded = false;
            explorerItemsExpanded = commands.IsExpanded;
        });
        Bind(s => { if (!s.ExplorerMenu) commands.IsExpanded = false; });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(commands, "ExplorerCommands");
        cards.Children.Add(commands);
    }

    private static string ExplorerItemGlyph(ExplorerMenuItems item) => item switch
    {
        ExplorerMenuItems.Stage => "\uE7B8",
        ExplorerMenuItems.Search => "\uE721",
        ExplorerMenuItems.Create => "\uE8F4",
        ExplorerMenuItems.Rename => "\uE8AC",
        ExplorerMenuItems.Convert => "\uE8AB",
        ExplorerMenuItems.Organize => "\uE8C8",
        ExplorerMenuItems.Analyze => "\uEB05",
        ExplorerMenuItems.Duplicates => "\uE80A",
        ExplorerMenuItems.Unlock => "\uE785",
        _ => "\uE8B7"
    };
}
