using FileAssistant.App.Controls;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Cleanup;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FileAssistant.App.Features.Cleanup;

public sealed partial class CleanupView
{
    private int softwareCategory, filesCategory;
    private bool? lastFilesMode;
    private CleanupMethod? displayedMethod;
    private readonly Dictionary<string, bool> directoryFlags = new(StringComparer.OrdinalIgnoreCase);
    private bool sortSoftwareBySize, softwareDescending;
    private string softwareQuery = "", filesQuery = "";
    private readonly HashSet<string> fileProblemPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool foldersOpen = true;
    private bool? lastFoldersOpen;
    private double? preferredFoldersWidth;
    private double DesiredFoldersWidth => Math.Clamp(preferredFoldersWidth ?? 194, 176, 360);
    private double AvailableFoldersWidth => Math.Clamp(InputSurface.ActualWidth - 380, 176, 360);
    private bool? wasCompact;
    private void InputSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ActualWidth > 0)
        {
            var compact = ActualWidth < 1050;
            if (wasCompact != compact) { wasCompact = compact; foldersOpen = !compact; }
        }
        UpdateFoldersWidth();
    }
    private void UpdateFoldersWidth()
    {
        if (FoldersResizeHandle is null) return;
        var open = foldersOpen;
        DetailsPane.MinimumContentWidth = 380 + (open ? DesiredFoldersWidth : 48);
        WorkspaceMotion.UpdateLeftSidePane(
            this,
            InputSurface.ActualWidth,
            FoldersColumn,
            FoldersGapColumn,
            FolderSidebar,
            CollapsedFolders,
            FoldersResizeHandle,
            MainListBorder,
            open,
            ref lastFoldersOpen,
            Math.Min(DesiredFoldersWidth, AvailableFoldersWidth),
            collapsedWidth: 48);
    }
    private void CollapseFolders_Click(object sender, RoutedEventArgs e) { foldersOpen = false; UpdateFoldersWidth(); }
    private void ExpandFolders_Click(object sender, RoutedEventArgs e) { foldersOpen = true; UpdateFoldersWidth(); }
    private void Folders_ResizeRequested(object? sender, double delta)
    {
        if (!foldersOpen || !double.IsFinite(delta)) return;
        preferredFoldersWidth = Math.Clamp(Math.Min(DesiredFoldersWidth, AvailableFoldersWidth) + delta, 176, AvailableFoldersWidth);
        UpdateFoldersWidth(); App.PaneWidths.SetWidth("Cleanup.Folders", preferredFoldersWidth);
    }
    private void Folders_ResetRequested(object? sender, EventArgs e)
    { preferredFoldersWidth = null; UpdateFoldersWidth(); App.PaneWidths.SetWidth("Cleanup.Folders", null); }
    private void Category_Click(object sender, RoutedEventArgs e)
    {
        if (Model.IsBusy) return;
        var value = int.Parse(((ToggleButton)sender).Tag.ToString()!);
        if (Model.FilesMode) filesCategory = value; else { softwareCategory = value; Model.BackToSoftware(); }
        Render();
    }
    private void Search_Changed(DependencyObject sender, DependencyProperty property) { if (!rendering) Render(); }
    private void UpdateListChrome(bool files, bool residue)
    {
        if (lastFilesMode != files)
        {
            lastFilesMode = files; Search.Text = ""; Search.SelectedValue = 0;
            Search.ItemsSource = files
                ? new[] { new SelectionOption(0, "所有类型"), new SelectionOption(1, "文件夹"), new SelectionOption(2, "文件") }
                : new[] { new SelectionOption(0, "不限登记大小"), new SelectionOption(1, "有登记大小"), new SelectionOption(2, "无登记大小") };
        }
        Search.PlaceholderText = files ? T("搜索目标名称或路径", "Search target names or paths") : T("搜索软件名称或发布者", "Search apps or publishers");
        var category = files ? filesCategory : softwareCategory;
        CategoryTitle.Text = files ? T("粉碎目标", "Shred targets") : T("软件分类", "Categories");
        AllCategoryLabel.Text = files ? T("全部目标", "All targets") : T("全部软件", "All apps");
        AvailableCategoryLabel.Text = files ? T("未完成", "Unfinished") : T("可卸载", "Uninstallable");
        ProtectedCategoryLabel.Text = T("受保护 / 无入口", "Protected / System");
        ProtectedCategory.Visibility = Visible(!files);
        AllCategory.IsChecked = category == 0; AvailableCategory.IsChecked = category == 1; ProtectedCategory.IsChecked = category == 2;
        foreach (var button in Categories.Children.OfType<Control>()) button.IsEnabled = !Model.IsBusy;
        Search.IsEnabled = SoftwareQuery.IsEnabled = SoftwareFilter.IsEnabled = !Model.IsBusy;
        Search.Visibility = Visible(files && !residue);
        SoftwareQueryField.Visibility = SoftwareFilter.Visibility = Visible(!files && !residue);
        SoftwareFilter.Content = Search.SelectedValue > 0 ? T("筛选 · 1", "Filters · 1") : T("筛选", "Filters");
        Back.Visibility = Visible(residue); FileActions.Visibility = AddButtons.Visibility = Visible(files);
        FromStaging.IsEnabled = AddButtons.IsEnabled = !Model.IsBusy;
        ListTitle.Text = residue ? Model.DirectPlan is null ? T("核对残留", "Review leftovers") : T("自主卸载清单", "Direct uninstall list")
            : files ? category == 0 ? T("全部目标", "All targets") : T("未完成", "Unfinished")
            : category switch { 1 => T("可卸载", "Uninstallable"), 2 => T("受保护 / 无入口", "Protected / System"), _ => T("已安装软件", "Installed apps") };
    }
    private void RenderLists(bool files, bool residue)
    {
        var query = $"{Search.SelectedValue}:{Search.Text}";
        var arrow = softwareDescending ? " ↓" : " ↑";
        SoftwareNameSort.Content = T("软件 / 发布者与版本", "App / Publisher and version") + (sortSoftwareBySize ? "" : arrow);
        SoftwareSizeSort.Content = T("登记大小", "Size") + (sortSoftwareBySize ? arrow : "");
        SoftwareNameSort.IsEnabled = SoftwareSizeSort.IsEnabled = !Model.IsBusy;
        if (!files && !residue && (!ReferenceEquals(softwareSource, Model.Software) || softwareQuery != softwareCategory + query))
        {
            softwareSource = Model.Software; softwareQuery = softwareCategory + query;
            var rows = CleanupViewModel.SortSoftware(Model.Software.Where(item =>
                (softwareCategory == 0 || (softwareCategory == 1) == IsUninstallable(item)) &&
                (Search.SelectedValue == 0 || (Search.SelectedValue == 1 ? item.EstimatedBytes > 0 : item.EstimatedBytes <= 0)) &&
                (item.Name.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase) || item.Publisher.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase))), sortSoftwareBySize, softwareDescending)
                .Select(item => new SoftwareRow(item)).ToArray();
            SoftwareList.ItemsSource = rows; SoftwareList.SelectedItem = rows.FirstOrDefault(row => row.Item.Id == Model.SelectedSoftware?.Id);
            if (!viewingResults && Model.SelectedIsInstalled && SoftwareList.SelectedItem is null) Model.ClearSoftwareSelection();
        }
        SoftwareEmpty.Visibility = Visible(SoftwareList.Items.Count == 0);
        SoftwareListEmptyTitle.Text = Model.IsBusy ? T("正在读取软件…", "Loading installed apps…")
            : Model.HasLoaded ? T("没有匹配的软件", "No matching apps")
            : T("尚未读取软件列表", "Installed apps not loaded");
        SoftwareListEmptyHint.Text = Model.IsBusy ? T("正在扫描系统已安装的桌面与商店程序，请稍候。", "Scanning installed desktop and Store applications…")
            : Model.HasLoaded ? T("可调整搜索关键词、切换左侧分类或点击右上角刷新列表。", "Try adjusting search keywords, switching categories, or clicking Refresh.")
            : T("点击右上角「刷新软件」，即可读取本机已安装的软件列表。", "Click Refresh in the top right to load installed apps.");
        if (files && (!ReferenceEquals(pathsSource, Model.Paths) || !ReferenceEquals(planSource, Model.Plan) || !ReferenceEquals(resultsSource, Model.Results) ||
            displayedMethod != Model.Method || filesQuery != filesCategory + query))
        {
            if (!ReferenceEquals(pathsSource, Model.Paths))
            {
                directoryFlags.Clear();
                foreach (var path in Model.Paths) directoryFlags[path] = Directory.Exists(path);
            }
            pathsSource = Model.Paths; planSource = Model.Plan; resultsSource = Model.Results; filesQuery = filesCategory + query; displayedMethod = Model.Method;
            // Preparing a retry or closing a lock clears operation results. Keep failed
            // targets in this category until they are actually handled or removed.
            fileProblemPaths.IntersectWith(Model.Paths);
            fileProblemPaths.UnionWith(Model.Results.Where(x => x.Status is CleanupStatus.Failed or CleanupStatus.Partial or CleanupStatus.NeedsAttention or CleanupStatus.Cancelled).Select(x => x.Path));
            fileProblemPaths.UnionWith(Model.Plan?.Issues.Select(x => x.Path) ?? []);
            var results = Model.Results.ToLookup(item => item.Path, StringComparer.OrdinalIgnoreCase);
            var issues = (Model.Plan?.Issues ?? []).ToLookup(item => item.Path, StringComparer.OrdinalIgnoreCase);
            var roots = (Model.Plan?.Roots ?? []).ToLookup(root => root.Path, StringComparer.OrdinalIgnoreCase);
            var parentPaths = roots.Select(group => group.Key.TrimEnd('\\'))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parents = parentPaths.GetAlternateLookup<ReadOnlySpan<char>>();
            var defaultDetail = Model.Method switch
            {
                CleanupMethod.ShredQuick => T("拟快速粉碎（1 遍覆写）", "Quick shred (1-pass)"),
                CleanupMethod.ShredStandard => T("拟标准粉碎（3 遍覆写）", "Standard shred (3-pass)"),
                CleanupMethod.Permanent => T("拟永久删除", "Permanent delete"),
                _ => T("拟移入回收站", "To Recycle Bin")
            };
            var rows = Model.Paths.Where(path => (filesCategory == 0 || fileProblemPaths.Contains(path)) && path.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase))
                .Select(path => new CleanupFileRow(path, FileDetail(path), directoryFlags[path]))
                .Where(row => Search.SelectedValue == 0 || (Search.SelectedValue == 1 ? row.IsDirectory : !row.IsDirectory)).ToArray();
            FilesList.ItemsSource = rows;
            foreach (var row in rows.Where(row => Model.IsChecked(row.Path))) FilesList.SelectedItems.Add(row);

            string FileDetail(string path)
            {
                if (results[path].FirstOrDefault() is { } result) return result.Message;
                if (issues[path].FirstOrDefault() is { } issue) return issue.Message;
                if (roots[path].FirstOrDefault() is { } root)
                    return T($"可处理 · {WorkspaceFile.FormatSize(root.Bytes)} · {root.Nodes.Count:N0} 个项目",
                        $"Ready · {WorkspaceFile.FormatSize(root.Bytes)} · {root.Nodes.Count:N0} items");
                if (parentPaths.Count > 0)
                {
                    for (var prefix = path.AsSpan(); ; )
                    {
                        int separator = prefix.LastIndexOf('\\');
                        if (separator < 0) break;
                        prefix = prefix[..separator];
                        if (parents.Contains(prefix)) return T("已包含在上级目标中", "Included in parent target");
                    }
                }
                return defaultDetail;
            }
        }
        FilesEmpty.Visibility = Visible(FilesList.Items.Count == 0);
        FilesEmptyTitle.Text = Model.Paths.Length == 0 ? T("将需要粉碎或无法删除的文件拖到这里", "Drop files or folders to shred") : T("没有匹配的目标", "No matching targets");
        FilesEmptyHint.Text = Model.Paths.Length == 0 ? T("支持占用解锁、提权接管与防恢复覆写粉碎；也可从右上角或暂存区导入。", "Supports lock removal, ownership takeover, and overwrite shredding. Add from top right or Staging.") : T("调整分类或清空搜索，即可查看其他目标。", "Change category or clear the search to view other targets.");
        ListCount.Text = T($"{(files ? FilesList.Items.Count : residue ? Model.Residues.Length : SoftwareList.Items.Count):N0} 项", $"{(files ? FilesList.Items.Count : residue ? Model.Residues.Length : SoftwareList.Items.Count):N0} items");
        UpdateCategoryCounts(files);
    }

    private void UpdateCategoryCounts(bool files)
    {
        AllCategoryCount.Text = files ? Model.Paths.Length.ToString("N0") : Model.HasLoaded ? Model.Software.Length.ToString("N0") : "—";
        var available = Model.Software.Count(IsUninstallable);
        AvailableCategoryCount.Text = files ? fileProblemPaths.Count.ToString("N0") : Model.HasLoaded ? available.ToString("N0") : "—";
        ProtectedCategoryCount.Text = Model.HasLoaded ? (Model.Software.Length - available).ToString("N0") : "—";
        foreach (var (button, label, count) in new[] { (AllCategory, AllCategoryLabel, AllCategoryCount), (AvailableCategory, AvailableCategoryLabel, AvailableCategoryCount), (ProtectedCategory, ProtectedCategoryLabel, ProtectedCategoryCount) })
        {
            var text = label.Text + " · " + count.Text;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, text);
            ToolTipService.SetToolTip(button, text);
        }
    }
    private static bool IsUninstallable(InstalledSoftware software) => !software.IsProtected && (software.CanUninstall || software.CanDirectUninstall);
    private string[] FileTargets() => FilesList.SelectedItems.Cast<CleanupFileRow>().Select(row => row.Path).ToArray();
}
