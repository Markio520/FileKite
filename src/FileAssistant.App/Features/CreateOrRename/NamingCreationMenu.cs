using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.Search;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.CreateOrRename;

internal static class NamingCreationMenu
{
    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    public static T? TargetAt<T>(object? source) where T : class
    {
        for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { Tag: T target }) return target;
            if (node is ListViewItem { Content: T item }) return item;
            if (node is TreeViewItem { Content: FrameworkElement { Tag: T content } }) return content;
        }
        return null;
    }
    public static void Show(FrameworkElement surface, ContextRequestedEventArgs e, CreationContentRow? row, DirectoryDraft? emptyParent = null)
    {
        var vm = App.Naming;
        if (!vm.CanEdit) return;
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["ActionDropDownPresenterStyle"] };
        MenuFlyoutItem Item(string label, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = label, IsEnabled = enabled, Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"] };
            item.Click += (_, _) => action(); return item;
        }
        var folder = row?.IsDirectory == true ? row.Draft : emptyParent ?? vm.CurrentCreationDirectory;
        if (row is not null)
        {
            menu.Items.Add(Item(row.IsDirectory ? T("打开文件夹", "Open folder") : T("打开文件", "Open file"), () => vm.OpenCreationItem(row), row.IsExisting || row.IsDirectory));
            if (row.IsExisting) menu.Items.Add(Item(T("打开所在文件夹", "Open containing folder"), () => vm.OpenCreationItem(row, true)));
            menu.Items.Add(Item(T("复制完整路径", "Copy full path"), () => vm.CopyCreationText(row), row.Path.Length > 0));
            menu.Items.Add(Item(T("复制名称", "Copy name"), () => vm.CopyCreationText(row, true)));
            if (row.IsExisting)
            {
                var use = new MenuFlyoutSubItem { Text = T("用于功能", "Send to"), Style = (Style)Application.Current.Resources["ActionDropDownSubItemStyle"] };
                use.Items.Add(Item(T("加入暂存区…", "Add to Staging…"), async () => await ImportAsync(surface, row, false)));
                use.Items.Add(Item(T("批量改名…", "Batch rename…"), async () => await ImportAsync(surface, row, true)));
                use.Items.Add(Item(T("复制与整理…", "Copy & organize…"), () => vm.TransferCreationItem(row, false)));
                use.Items.Add(Item(T("格式转换…", "Convert…"), () => vm.TransferCreationItem(row, true)));
                menu.Items.Add(use);
            }
            if (row.Draft is { IsExisting: false, IsDestination: false } draft)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                if (!draft.IsMissing) menu.Items.Add(Item(T("重命名…", "Rename…"), async () => await RenameAsync(surface, draft)));
                menu.Items.Add(Item(T("从待创建清单移除", "Remove from creation list"), () => vm.RemoveCreationDraft(draft)));
            }
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        if (row is null || row.IsDirectory)
        {
            menu.Items.Add(Item(row is null || folder?.IsDestination == true ? T("新建文件夹…", "New folder…") : T("新建子文件夹…", "New subfolder…"), () => vm.PrepareCreationAt(folder, false), folder is { IsMissing: false }));
            menu.Items.Add(Item(T("新建文件…", "New file…"), () => vm.PrepareCreationAt(folder, true), folder is { IsMissing: false }));
        }
        menu.Items.Add(Item(T("刷新", "Refresh"), async () => await vm.ReloadCreationContentsCommand.ExecuteAsync(null)));
        if (e.TryGetPosition(surface, out var position)) menu.ShowAt(surface, new FlyoutShowOptions { Position = position });
        else menu.ShowAt(surface);
        e.Handled = true;
    }
    private static async Task ImportAsync(FrameworkElement owner, CreationContentRow row, bool rename)
    {
        try
        {
            var target = rename ? App.Naming.Input : App.Workspace;
            var report = await FileCollectionDialogs.ImportAsync(target, FileCollectionBundle.FromFiles([new SearchFile(row.Path, row.IsDirectory, null, null)]), owner);
            if (report is not null) { if (rename) App.Naming.ModeValue = 0; App.Naming.Feedback = report.Summary; }
        }
        catch (Exception error) { App.Naming.Feedback = T("无法加入目标列表：", "Unable to add to target list: ") + error.Message; }
    }
    private static async Task RenameAsync(FrameworkElement owner, DirectoryDraft node)
    {
        var name = new TextBox
        {
            Text = node.Name,
            CornerRadius = new CornerRadius(8),
            PlaceholderText = T("输入新名称", "Enter a new name"),
            MinWidth = 260
        };
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = Controls.ResizableDialogShell.ResolveBrush(owner.ActualTheme, "SystemFillColorCriticalBrush"),
            Visibility = Visibility.Collapsed
        };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(name);
        content.Children.Add(error);
        try
        {
            await Controls.BentoDialog.ConfirmCustomAsync(
                owner,
                title: T("重命名待创建项", "Rename draft item"),
                subtitle: T("修改即将创建的目录或文件名称。", "Update the name of the folder or file to be created."),
                customBody: content,
                primaryText: T("保存", "Save"),
                glyph: "\uE8AC",
                validatePrimary: () =>
                {
                    try
                    {
                        App.Naming.RenameCreationDraft(node, name.Text);
                        return true;
                    }
                    catch (ArgumentException failure)
                    {
                        error.Text = failure.Message;
                        error.Visibility = Visibility.Visible;
                        return false;
                    }
                },
                automationId: "RenameDraftDialog");
        }
        catch (Exception failure) { App.Naming.Feedback = failure.Message; }
    }
}
