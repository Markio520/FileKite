
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Duplicates;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Duplicates;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Duplicates;

public sealed partial class DuplicateView
{
    private static readonly string[] CategoryNames = ["视频", "图片", "压缩与安装包", "大文件", "文档", "其他"];
    private static readonly string[] CategoryGlyphs = ["\uE8B2", "\uEB9F", "\uE7B8", "\uEDA2", "\uE8A5", "\uE7C3"];
    private bool editingRule;
    private int appliedRule;
    private int filteredWholeGroups;
    private CleanupGroup[] VisibleReview => DuplicateScope.Visible(review,
        !scannedSmall || IncludeSmall.IsChecked == true || referenceFile != null);
    private int filteredCopyCount;
    private long filteredBytes;

    private Brush Ink(string name) => WorkspaceMaterials.ThemeBrush(ActualTheme, name);

    private void RebuildLeftScopeNav()
    {
        if (DriveNavList is null || CommonFolderNavList is null || QuickChipsRow is null) return;
        DriveNavList.Children.Clear();
        CommonFolderNavList.Children.Clear();
        QuickChipsRow.Children.Clear();

        try
        {
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
            {
                var root = drive.RootDirectory.FullName;
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? T($"本地磁盘 ({root.TrimEnd('\\')})", $"Local Disk ({root.TrimEnd('\\')})") : $"{drive.VolumeLabel} ({root.TrimEnd('\\')})";
                var used = FileDisplay.Size(Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace));
                DriveNavList.Children.Add(MakeLeftNavButton(label, "\uEDA2", used, string.Equals(scopePath, root, StringComparison.OrdinalIgnoreCase), () => SelectScopeQuick(root)));
            }
        }
        catch (Exception error) { App.LogWarning("DuplicateView.Drives", error); }

        var commons = new (string Title, string Glyph, string Path)[]
        {
            (T("桌面", "Desktop"), "\uE7F4", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            (T("下载", "Downloads"), "\uE896", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
            (T("文档", "Documents"), "\uE8A5", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            (T("图片", "Pictures"), "\uEB9F", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))
        };

        foreach (var item in commons.Where(c => !string.IsNullOrWhiteSpace(c.Path) && Directory.Exists(c.Path)))
        {
            bool activeScope = string.Equals(scopePath, item.Path, StringComparison.OrdinalIgnoreCase);
            CommonFolderNavList.Children.Add(MakeLeftNavButton(item.Title, item.Glyph, "", activeScope, () => SelectScopeQuick(item.Path)));

            var chip = new Button
            {
                Content = item.Title,
                Style = (Style)Resources["QuickChipStyle"]
            };
            if (activeScope)
            {
                chip.Background = Ink("WorkspaceNavigationSelectedBrush");
                chip.BorderBrush = Ink("WorkspaceAccentBrush");
            }
            chip.Click += (_, _) => SelectScopeQuick(item.Path);
            QuickChipsRow.Children.Add(chip);
        }
    }

    private void SelectScopeQuick(string path)
    {
        if (operation is not null) return;
        referenceFile = null;
        Mode.IsEnabled = true;
        scopePath = path;
        SearchFilterBox.Text = path;
        UpdateScopeDisplays();
        RebuildLeftScopeNav();
    }

    private void UpdateScopeDisplays()
    {
        if (HasResults) return;
        var hasScope = !string.IsNullOrWhiteSpace(scopePath);
        SwitchToFolderButton.Visibility = referenceFile is null ? Visibility.Collapsed : Visibility.Visible;
        CenterSummary.Text = referenceFile != null
            ? T($"参考文件：{Path.GetFileName(referenceFile)}", $"Reference file: {Path.GetFileName(referenceFile)}")
            : hasScope ? T($"当前扫描范围：{scopePath}", $"Scope: {scopePath}") : T("选择或拖入目录，开始文件查重", "Select or drop folders to find duplicates");
        ScopeSummaryText.Text = hasScope ? scopePath : T("尚未选择目录（可在左侧点击磁盘/常用位置，或拖入任意文件夹）", "No folder selected yet (pick a drive/folder on the left or drop one here)");
        EmptyScanButton.IsEnabled = hasScope && operation is null;
        UpdateFooterSummary();
    }

    private void ShowResultsStage()
    {
        if (review.Length == 0)
        {
            ResetToEmpty(preserveScope: true);
            EmptyTitle.Text = IncludeSmall.IsChecked == true ? T("未发现可清理的重复文件", "No duplicate files found") : T("未发现大于 100 KB 的重复文件，可勾选「包含小文件」重试", "No duplicates over 100 KB found — check \"Include small files\" to retry");
            return;
        }

        SwitchToFolderButton.Visibility = Visibility.Collapsed;
        ChangeScopeButton.Content = referenceFile is null ? T("更改范围", "Change scope") : T("改扫目录", "Scan folder");
        EmptyStage.Visibility = ReceiptStage.Visibility = Expanded.Visibility = Visibility.Collapsed;
        SortBar.Visibility = Visibility.Visible;
        ChangeScopeButton.Visibility = Visibility.Visible;

        LeftPaneTitle.Text = T("分类与位置", "Categories & folders");
        LeftScopePanel.Visibility = Visibility.Collapsed;
        LeftFilterPanel.Visibility = Visibility.Visible;

        RightPaneTitle.Text = T("副本对比与清理", "Compare & clean");
        ScopeInfoCard.Visibility = Visibility.Collapsed;
        InspectorPanel.Visibility = Visibility.Visible;

        SetGalleryMode(galleryMode);
        RebuildLeftFilterNav();
        ApplyFiltersAndShowPage(0);
        Controls.WorkspaceMotion.PlayStageEntrance(galleryMode ? GalleryStage : ListStage, 1);
        Controls.WorkspaceMotion.PlayStageEntrance(InspectorPanel, 1);
    }

    private void RebuildLeftFilterNav()
    {
        CategoryNavList.Children.Clear();
        LocationNavList.Children.Clear();

        var visible = VisibleReview;
        long allBytes = visible.Sum(g => g.Bytes);
        CategoryNavList.Children.Add(MakeLeftNavButton(T($"全部重复 ({visible.Length:N0})", $"All duplicates ({visible.Length:N0})"), "\uE8A9", FileDisplay.Size(allBytes), selectedCategory == 0, () =>
        {
            selectedCategory = 0;
            RebuildLeftFilterNav();
            ApplyFiltersAndShowPage(0);
        }));

        var byKind = visible.ToLookup(g => (int)g.Kind);
        for (int i = 0; i < CategoryNames.Length; i++)
        {
            int idx = i + 1;
            var bucket = byKind[i];
            int count = bucket.Count();
            long bytes = bucket.Sum(g => g.Bytes);
            var catLabel = Controls.WorkspaceLocalization.Translate(CategoryNames[i]);
            var category = MakeLeftNavButton($"{catLabel} ({count:N0})", CategoryGlyphs[i], FileDisplay.Size(bytes), selectedCategory == idx, () =>
            {
                selectedCategory = idx;
                RebuildLeftFilterNav();
                ApplyFiltersAndShowPage(0);
            });
            category.IsEnabled = count > 0;
            CategoryNavList.Children.Add(category);
        }

        var topFolders = visible
            .SelectMany(g => g.Group.Files.Select(f => TopFolderKey(f.Path)))
            .Where(k => k.Length > 0)
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .ToArray();

        LocationNavList.Children.Add(MakeLeftNavButton(T("全部位置", "All locations"), "\uE8B7", "", selectedLocationRoot is null, () =>
        {
            selectedLocationRoot = null;
            RebuildLeftFilterNav();
            ApplyFiltersAndShowPage(0);
        }));

        foreach (var loc in topFolders)
        {
            string key = loc.Key;
            LocationNavList.Children.Add(MakeLeftNavButton(key, "\uE8B7", $"{loc.Count():N0}", string.Equals(selectedLocationRoot, key, StringComparison.OrdinalIgnoreCase), () =>
            {
                selectedLocationRoot = key;
                RebuildLeftFilterNav();
                ApplyFiltersAndShowPage(0);
            }));
        }
    }

    private static string TopFolderKey(string filePath)
    {
        var path = filePath.AsSpan();
        var root = Path.GetPathRoot(path);
        var separator = path[root.Length..].IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return separator < 0 ? root.TrimEnd(Path.DirectorySeparatorChar).ToString()
            : path[..(root.Length + separator)].ToString();
    }

    private Button MakeLeftNavButton(string title, string glyph, string meta, bool isSelected, Action onClick)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 13.5,
            Foreground = Ink(isSelected ? "WorkspaceNavigationTextBrush" : "WorkspaceSecondaryBrush")
        };
        grid.Children.Add(icon);

        var nameText = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = Ink(isSelected ? "WorkspaceNavigationTextBrush" : "WorkspaceTextBrush")
        };
        Grid.SetColumn(nameText, 1);
        grid.Children.Add(nameText);

        if (!string.IsNullOrEmpty(meta))
        {
            var metaText = new TextBlock
            {
                Text = meta,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Ink("WorkspaceSecondaryBrush")
            };
            Grid.SetColumn(metaText, 2);
            grid.Children.Add(metaText);
        }

        var btn = new Button
        {
            Content = grid,
            Style = (Style)Resources["NavFilterButtonStyle"]
        };
        if (isSelected) btn.Background = Ink("WorkspaceNavigationSelectedBrush");
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void ApplyFiltersAndShowPage(int page, CleanupGroup? expandedGroup = null)
    {
        IEnumerable<CleanupGroup> seq = VisibleReview;
        if (selectedCategory > 0)
            seq = seq.Where(g => (int)g.Kind == selectedCategory - 1);
        if (selectedLocationRoot is not null)
            seq = seq.Where(g => g.Group.Files.Any(f => string.Equals(TopFolderKey(f.Path), selectedLocationRoot, StringComparison.OrdinalIgnoreCase)));
        if (!string.IsNullOrWhiteSpace(queryText))
            seq = seq.Where(g => g.Group.Files.Any(f => f.Path.Contains(queryText, StringComparison.OrdinalIgnoreCase)));

        seq = sortMode switch
        {
            1 => seq.OrderByDescending(g => g.Group.Files.Count).ThenByDescending(g => g.Bytes),
            2 => seq.OrderByDescending(g => g.Original.Size).ThenByDescending(g => g.Bytes),
            3 => seq.OrderBy(g => Path.GetFileName(g.Original.Path), StringComparer.OrdinalIgnoreCase),
            _ => seq.OrderByDescending(g => g.Bytes).ThenByDescending(g => g.Group.Files.Count)
        };

        filtered = seq.ToArray();
        filteredWholeGroups = DuplicateScope.WholeGroupCount(filtered);
        filteredCopyCount = filtered.Sum(g => g.RemoveCount);
        filteredBytes = filtered.Sum(g => g.Bytes);
        UpdateColumnHeaders();
        if (!active) { groupPage = page; return; }
        if (Expanded.Visibility == Visibility.Visible)
        {
            int target = DuplicateScope.PageOf(filtered, expandedGroup, PageSize);
            if (target >= 0 && expandedGroup != null)
            {
                ShowPage(target, [expandedGroup], new(expandedGroup, [expandedGroup], [], -1, 0));
                if (selectedGroup != null) GroupList.ScrollIntoView(selectedGroup);
                RenderPair();
                return;
            }
            Expanded.Visibility = Visibility.Collapsed;
        }
        ShowPage(page);
    }

    private ListViewBase GroupList => galleryMode ? GalleryStage : ResultList;

    private void ShowPage(int page, HashSet<CleanupGroup>? preserveSelection = null, ViewState? restore = null)
    {
        int revision = ++pageRevision;
        var selectedFiles = restore?.Copies ?? (preserveSelection is null ? null :
            CopiesList.SelectedItems.OfType<DuplicateCopyRow>().Select(row => row.File).ToHashSet());
        ClearVisuals();
        int totalPages = Math.Max(1, (filtered.Length + PageSize - 1) / PageSize);
        groupPage = Math.Clamp(page, 0, totalPages - 1);
        int thumbnailEdge = galleryMode ? 224 : 68;
        var rows = filtered.Skip(groupPage * PageSize).Take(PageSize)
            .Select(g => new DuplicateGroupRow(g, path => LoadPhotoAsync(path, thumbnailEdge))).ToArray();
        var previous = restore?.Inspected ?? (preserveSelection is not null ? selectedGroup?.Review : null);

        syncingSelection = true;
        try
        {
            ResultList.ItemsSource = galleryMode ? null : rows;
            GalleryStage.ItemsSource = galleryMode ? rows : null;
            selectedGroup = rows.FirstOrDefault(row => row.Review == previous) ?? rows.FirstOrDefault();
            if (preserveSelection is not null)
                foreach (var row in rows)
                    if (preserveSelection.Contains(row.Review)) GroupList.SelectedItems.Add(row);
        }
        finally { syncingSelection = false; }

        GroupPager.Visibility = totalPages > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageLabel.Text = $"{groupPage + 1} / {totalPages}";
        PreviousPageBtn.IsEnabled = groupPage > 0;
        NextPageBtn.IsEnabled = groupPage + 1 < totalPages;
        UpdateResultSummary();
        StatusText.Text = filtered.Length > 0
            ? T("Ctrl 或 Shift 可多选本页 · 右键查看操作", "Use Ctrl or Shift to multi-select · Right-click for actions")
            : T("可尝试清空搜索词或切换左侧分类", "Try clearing your search or switching categories");

        UpdateInspector();
        if (selectedFiles?.Count > 0 && previous == selectedGroup?.Review)
        {
            syncingSelection = true;
            try
            {
                foreach (var copy in selectedCopies)
                    if (selectedFiles.Contains(copy.File)) CopiesList.SelectedItems.Add(copy);
            }
            finally { syncingSelection = false; }
            UpdateFooterSummary();
        }
        if (restore is not null && previous == selectedGroup?.Review)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!active || pageRevision != revision || previous != selectedGroup?.Review) return;
                UpdateLayout();
                if (restore.GroupOffset >= 0)
                    Controls.MarqueeSelection.FindScroller(GroupList)?.ChangeView(null, restore.GroupOffset, null, true);
                Controls.MarqueeSelection.FindScroller(CopiesList)?.ChangeView(null, restore.CopyOffset, null, true);
            });
        }
    }

    private void UpdateResultSummary()
    {
        if (referenceFile != null) ChangeScopeButton.Content = T("改扫目录", "Scan folder");
        CurrentScanScope.Text = referenceFile is null ? T($"扫描范围：{scopePath}", $"Scope: {scopePath}")
            : T($"参考文件：{Path.GetFileName(referenceFile)}", $"Reference file: {Path.GetFileName(referenceFile)}");
        CurrentScanScope.Visibility = Visibility.Visible;
        ToolTipService.SetToolTip(CurrentScanScope, scopePath);
        CenterSummary.Text = filtered.Length > 0
            ? T($"发现 {filtered.Length:N0} 组 · 可清理 {filteredCopyCount:N0} 份 · {FileDisplay.Size(filteredBytes)}", $"{filtered.Length:N0} groups · {filteredCopyCount:N0} removable · {FileDisplay.Size(filteredBytes)}")
            : T("当前筛选条件下没有重复文件", "No duplicates match the current filter");
    }

    private void UpdateInspector()
    {
        heroLifetime?.Cancel();
        selectedCopies = selectedGroup?.CreateCopies() ?? [];
        CopiesList.ItemsSource = selectedCopies;
        InspectorPanel.Visibility = selectedGroup is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateHero();
        UpdateFooterSummary();
    }

    private void UpdateHero()
    {
        heroLifetime?.Cancel();
        HeroImage.Source = null;
        HeroImage.Visibility = Visibility.Collapsed;
        if (selectedGroup is not { } group) return;
        HeroName.Text = group.Name;
        ToolTipService.SetToolTip(HeroName, group.Path);
        HeroMeta.Text = T($"单份 {group.SingleSizeText} · 共 {group.CopyCount} 份 · 可省 {group.ReclaimText}", $"{group.SingleSizeText} each · {group.CopyCount} copies · Save {group.ReclaimText}");
        HeroIcon.Glyph = group.Glyph;
        HeroIcon.Visibility = Visibility.Visible;
        if (group.IsPhoto) _ = LoadHeroPreviewAsync(group.Path);
    }

    private async Task LoadHeroPreviewAsync(string path)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(visuals.Token);
        heroLifetime = cts;
        try
        {
            await Task.Delay(60, cts.Token);
            var art = await DuplicateArtwork.LoadAsync(path, 360, false, cts.Token, imageFallback: true);
            cts.Token.ThrowIfCancellationRequested();
            if (art.ContentImage && art.Bitmap is not null && string.Equals(selectedGroup?.Path, path, StringComparison.Ordinal))
            {
                HeroImage.Source = art.Bitmap;
                HeroImage.Visibility = Visibility.Visible;
                HeroIcon.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException) { }
        finally { if (heroLifetime == cts) heroLifetime = null; }
    }

    private void UpdateFooterSummary()
    {
        if (operation is not null) return;
        if (HasResults)
        {
            var copies = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToArray();
            var chosen = GroupList.SelectedItems.OfType<DuplicateGroupRow>().ToArray();
            bool wholeGroup = copies.Length > 0 && copies.Length == selectedGroup?.CopyCount;
            bool blocked = DuplicateScope.BlocksSelection(copies.Length, selectedGroup?.CopyCount ?? 0, copies.Any(row => row.IsKeeper));
            bool keeperOnly = blocked && copies.Length == 1;
            ClearCopySelection.Visibility = copies.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            CopiesCaption.Text = copies.Length == 0 ? T("所有副本", "All copies") : T($"已选 {copies.Length:N0} 份", $"{copies.Length:N0} selected");
            CleanThisGroupBtn.Content = wholeGroup || copies.Length == 0 && selectedGroup?.Review.KeepsOriginal == false
                ? T("回收整组…", "Recycle group…") : copies.Length == 0 || keeperOnly
                    ? T("清理本组副本…", "Clean group copies…") : T($"清理所选 {copies.Length} 份…", $"Clean {copies.Length} selected…");
            CleanThisGroupBtn.IsEnabled = selectedGroup is not null && (!blocked || keeperOnly);

            FooterSummary.Text = copies.Length > 0
                ? blocked ? T("所选包含保留原件", "Selection includes kept original") : T($"{(wholeGroup ? "整组" : "所选")} {copies.Length:N0} 份 · {FileDisplay.Size(copies.Sum(row => Math.Max(0, row.File.Allocated)))}", $"{(wholeGroup ? "Whole group" : "Selected")} {copies.Length:N0} · {FileDisplay.Size(copies.Sum(row => Math.Max(0, row.File.Allocated)))}")
                : chosen.Length > 0
                    ? T($"所选 {chosen.Length:N0} 组 · {chosen.Sum(row => row.RemoveCount):N0} 份", $"{chosen.Length:N0} groups · {chosen.Sum(row => row.RemoveCount):N0} copies")
                        + " · " + FileDisplay.Size(chosen.Sum(row => row.Review.Bytes))
                    : T($"筛选结果 · 可清理 {filteredCopyCount:N0} 份", $"Filtered · {filteredCopyCount:N0} removable");
            int count = chosen.Length > 0 ? chosen.Length : filtered.Length;
            int whole = chosen.Length > 0 ? DuplicateScope.WholeGroupCount(chosen.Select(row => row.Review)) : filteredWholeGroups;
            PrimaryActionButton.Content = copies.Length > 0
                ? wholeGroup ? T("回收整组…", "Recycle whole group…")
                    : blocked ? T("保留原件受保护", "Original protected")
                    : T($"清理所选 {copies.Length:N0} 份…", $"Clean {copies.Length:N0} selected files…")
                : whole > 0
                    ? chosen.Length > 0
                        ? T($"所选 {count:N0} 组含整组回收…", $"{count:N0} selected · Includes whole groups…")
                        : T($"全部 {count:N0} 组含整组回收…", $"All {count:N0} · Includes whole groups…")
                    : chosen.Length > 0
                        ? T($"清理所选 {count:N0} 组…", $"Clean {count:N0} selected groups…")
                        : T($"清理全部 {count:N0} 组副本…", $"Clean copies in all {count:N0} groups…");
            if (copies.Length == 0 && whole > 0)
                FooterSummary.Text = T($"含 {whole:N0} 组全部文件", $"Includes all files in {whole:N0} groups");
            PrimaryActionButton.IsEnabled = filtered.Length > 0 && !blocked;
            ToolTipService.SetToolTip(FooterSummary, FooterSummary.Text);
            ToolTipService.SetToolTip(PrimaryActionButton, $"{PrimaryActionButton.Content} · {FooterSummary.Text}");
        }
        else
        {
            bool ready = !string.IsNullOrWhiteSpace(scopePath) && ReceiptStage.Visibility != Visibility.Visible;
            FooterSummary.Text = ready ? T("已就绪 · 点击开始查重", "Ready · Click to scan") : T("待选择扫描范围", "Select a scan scope");
            PrimaryActionButton.Content = T("开始查重", "Start scan");
            PrimaryActionButton.IsEnabled = ready;
            ToolTipService.SetToolTip(FooterSummary, FooterSummary.Text);
            ToolTipService.SetToolTip(PrimaryActionButton, null);
        }
    }

    private void SetGalleryMode(bool isGallery)
    {
        var selection = galleryMode != isGallery && HasResults
            ? GroupList.SelectedItems.OfType<DuplicateGroupRow>().Select(row => row.Review).ToHashSet()
            : null;
        galleryMode = isGallery;
        ListViewToggle.IsChecked = !isGallery;
        GalleryViewToggle.IsChecked = isGallery;
        if (!HasResults) return;
        ListStage.Visibility = isGallery ? Visibility.Collapsed : Visibility.Visible;
        GalleryStage.Visibility = isGallery ? Visibility.Visible : Visibility.Collapsed;
        if (selection is not null)
        {
            ShowPage(groupPage, selection);
            Controls.WorkspaceMotion.PlayStageEntrance(isGallery ? GalleryStage : ListStage, 1);
        }
    }

    private void ListViewToggle_Click(object sender, RoutedEventArgs e) => SetGalleryMode(false);
    private void GalleryViewToggle_Click(object sender, RoutedEventArgs e) => SetGalleryMode(true);

    private void SortMenu_Changed(object? sender, EventArgs e)
    {
        sortMode = SortMenu.SelectedValue;
        if (HasResults) ApplyFiltersAndShowPage(0);
    }

    private void ColumnSort_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        sortMode = tag switch { "count" => 1, "size" => 2, "name" => 3, _ => 0 };
        SortMenu.SelectedValue = sortMode;
        if (HasResults) ApplyFiltersAndShowPage(0);
    }

    private void UpdateColumnHeaders()
    {
        ColName.Content = sortMode == 3 ? T("重复文件 ↑", "Duplicate file ↑") : T("重复文件", "Duplicate file");
        ColCount.Content = sortMode == 1 ? T("副本数 ↓", "Copies ↓") : T("副本数", "Copies");
        ColSize.Content = sortMode == 2 ? T("单份大小 ↓", "Size ↓") : T("单份大小", "Size");
        ColReclaim.Content = sortMode == 0 ? T("可释放 ↓", "Reclaimable ↓") : T("可释放", "Reclaimable");
    }

    private void Groups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingSelection || !active || !ReferenceEquals(sender, GroupList)) return;
        var row = e.AddedItems.OfType<DuplicateGroupRow>().LastOrDefault()
            ?? GroupList.SelectedItems.OfType<DuplicateGroupRow>().FirstOrDefault()
            ?? selectedGroup;
        InspectGroup(row);
    }

    private void InspectGroup(DuplicateGroupRow? row)
    {
        if (row != selectedGroup)
        {
            selectedGroup = row;
            UpdateInspector();
            RenderPair();
        }
        else UpdateFooterSummary();
    }

    private void Copies_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (active && !syncingSelection) UpdateFooterSummary();
    }

    private void CopySelectedPath_Click(object sender, RoutedEventArgs e)
    {
        if (selectedGroup is null) return;
        var copies = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToArray();
        var paths = copies.Length > 0
            ? string.Join(Environment.NewLine, copies.Select(c => c.Path))
            : selectedGroup.Path;
        try
        {
            new WindowsFileInteraction().CopyText(paths);
            Controls.WorkspaceMotion.FlashCopied(sender as Button);
            StatusText.Text = T("已复制路径 ✓", "Path copied ✓");
        }
        catch (Exception error) { StatusText.Text = error.Message; }
    }

    private void KeepBadge_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DuplicateCopyRow copy }) ChooseKeeper(copy);
    }

    private void ChooseKeeper(DuplicateCopyRow copy)
    {
        if (copy.Owner != selectedGroup || operation is not null || confirmingRecycle) return;
        long previousBytes = copy.Owner.Review.Bytes;
        int previousCount = copy.Owner.RemoveCount;
        manualKeepers.Remove(copy.Owner.Review.Original);
        if (!copy.IsKeeper) manualKeepers.Add(copy.File);
        copy.Owner.ChooseKeeper(copy.IsKeeper ? null : copy.File);
        filteredBytes += copy.Owner.Review.Bytes - previousBytes;
        filteredCopyCount += copy.Owner.RemoveCount - previousCount;
        filteredWholeGroups += copy.Owner.RemoveCount - previousCount;
        foreach (var item in selectedCopies) item.RefreshState();
        if (CopiesList.ContainerFromItem(copy) is UIElement cardContainer)
            Controls.WorkspaceMotion.PlayPopBounce(cardContainer, 1.035f);
        UpdateResultSummary();
        UpdateHero();
        RenderPair();
        UpdateFooterSummary();
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e) => ShowPage(groupPage - 1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => ShowPage(groupPage + 1);

    private void ClearCopySelection_Click(object sender, RoutedEventArgs e) => CopiesList.SelectedItems.Clear();

    private void ChangeFilter_Click(object sender, RoutedEventArgs e)
    {
        if (operation is not null || !HasResults) return;
        if (IncludeSmall.IsChecked == true && !scannedSmall) { StartScan(); return; }
        RebuildLeftFilterNav();
        ApplyFiltersAndShowPage(0);
    }

    private async void RuleChanged(object? sender, EventArgs e)
    {
        if (editingRule || operation is not null) return;
        if ((OriginalRule)KeepRule.SelectedValue == OriginalRule.DirectoryPriority)
        {
            editingRule = true;
            try
            {
                var input = new TextBox
                {
                    AcceptsReturn = true,
                    MinHeight = 110,
                    CornerRadius = new CornerRadius(8),
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                    FontSize = 12,
                    Text = string.Join(Environment.NewLine, priorityDirs),
                    PlaceholderText = T("每行一个绝对目录路径", "One absolute folder path per line")
                };
                var error = new TextBlock
                {
                    Foreground = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "SystemFillColorCriticalBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = Visibility.Collapsed
                };
                var body = new StackPanel { Spacing = 6, Children = { input, error } };
                string[] dirs = [];
                bool Validate()
                {
                    dirs = input.Text.Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    var invalid = dirs.FirstOrDefault(path => !Path.IsPathFullyQualified(path) || !Directory.Exists(path));
                    if (dirs.Length > 0 && invalid == null) return true;
                    error.Text = invalid == null
                        ? T("请至少填写一个目录。", "Enter at least one folder.")
                        : T($"请输入可访问的绝对目录路径：{invalid}", $"Enter an accessible absolute folder path: {invalid}");
                    error.Visibility = Visibility.Visible;
                    input.Focus(FocusState.Programmatic);
                    return false;
                }
                var confirmed = await Controls.BentoDialog.ConfirmCustomAsync(
                    this,
                    title: T("优先保留这些目录", "Priority folders to keep"),
                    subtitle: T("命中以下目录的文件将优先保留为原件（每行一个绝对路径）。", "Files inside these folders are preferred as originals (one absolute path per line)."),
                    customBody: body,
                    validatePrimary: Validate,
                    primaryText: T("应用", "Apply"),
                    glyph: "\uE8B7",
                    automationId: "DuplicatePriorityFoldersDialog");
                if (!confirmed) { KeepRule.SelectedValue = appliedRule; return; }
                priorityDirs = dirs;
            }
            finally { editingRule = false; }
        }
        appliedRule = KeepRule.SelectedValue;
        if (groups.Count > 0) ReapplyKeepRule();
    }

    private void RestoreKeepers(HashSet<DuplicateFile> previous)
    {
        if (previous.Count == 0) return;
        foreach (var group in review)
        {
            if (group.Group.Files.FirstOrDefault(previous.Contains) is not { } keeper) continue;
            group.Choose(keeper);
            manualKeepers.Add(keeper);
        }
    }

    private void ReapplyKeepRule()
    {
        bool small = scannedSmall;
        var rule = (OriginalRule)KeepRule.SelectedValue;
        running = RunAsync(async token =>
        {
            var next = await Task.Run(() => CleanupReview.Prepare(groups, small, rule, priorityDirs, token), token);
            token.ThrowIfCancellationRequested();
            review = next;
            RestoreKeepers(manualKeepers);
            ShowResultsStage();
        });
    }

    private async void CleanSingleGroup_Click(object sender, RoutedEventArgs e)
    {
        if (selectedGroup is null) return;
        var copies = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToArray();
        if (copies.Length > 0 && !(copies.Length == 1 && copies[0].IsKeeper))
            await CleanCopiesAsync(copies);
        else
            await ConfirmRecycleAsync([selectedGroup.Review]);
    }

    private void Recycle(CleanupGroup[] scope, DuplicateFile[] plan, bool showReceipt, HashSet<DuplicateGroup> wholeGroups)
    {
        var expandedGroup = Expanded.Visibility == Visibility.Visible ? selectedGroup?.Review : null;
        recycling = true;
        running = RunAsync(async token =>
        {
            activeJob?.ReportScan(T($"正在复核 {plan.Length:N0} 份", $"Checking {plan.Length:N0} copies"));
            // DuplicateRecycler holds the first surviving file open throughout the operation.
            // Protect the user's actual keeper even when other unselected copies precede it.
            var partialGroups = scope.Where(g => !wholeGroups.Contains(g.Group)).Select(g =>
                g.KeepsOriginal && g.Group.Files[0] != g.Original
                    ? g.Group with { Files = [g.Original, .. g.Group.Files.Where(f => f != g.Original)] }
                    : g.Group).ToArray();
            var partial = partialGroups.Length == 0 ? new DuplicateRecycleResult([], [])
                : await DuplicateRecycler.RecycleAsync(partialGroups, plan.Select(f => f.Path), App.WindowHandle, token);
            var whole = wholeGroups.Count == 0 || token.IsCancellationRequested ? new DuplicateRecycleResult([], [])
                : await DuplicateRecycler.RecycleWholeGroupsAsync(wholeGroups.ToArray(), App.WindowHandle, token);
            var result = new DuplicateRecycleResult([.. partial.Removed, .. whole.Removed], [.. partial.Errors, .. whole.Errors]);
            var removed = result.Removed.ToHashSet(StringComparer.Ordinal);
            App.NotifyDuplicatesRemoved(result.Removed);
            var touched = plan.Where(f => removed.Contains(f.Path)).ToArray();
            long bytes = touched.Sum(f => Math.Max(0, f.Allocated));

            DuplicateGroup? Remaining(DuplicateGroup group)
            {
                if (!group.Files.Any(f => removed.Contains(f.Path))) return group;
                var survivors = group.Files.Where(f => !removed.Contains(f.Path)).ToArray();
                return survivors.Length >= 2 ? group with { Files = survivors } : null;
            }

            groups = groups.Select(Remaining).OfType<DuplicateGroup>().ToArray();
            var next = new List<CleanupGroup>();
            foreach (var g in review)
            {
                var group = Remaining(g.Group);
                if (group is null) continue;
                if (ReferenceEquals(group, g.Group)) { next.Add(g); continue; }
                var kept = new CleanupGroup(group, OriginalRule.Smart, []);
                if (group.Files.Contains(g.Original)) kept.Choose(g.Original);
                if (!g.KeepsOriginal) kept.ClearKeeper();
                if (expandedGroup == g) expandedGroup = kept;
                next.Add(kept);
            }
            review = next.ToArray();
            manualKeepers.RemoveWhere(file => removed.Contains(file.Path));

            if ((!showReceipt || removed.Count < plan.Length) && review.Length > 0 && removed.Count > 0)
            {
                RebuildLeftFilterNav();
                ApplyFiltersAndShowPage(groupPage, expandedGroup);
                StatusText.Text = T($"已回收 {removed.Count:N0} / {plan.Length:N0} 份", $"Recycled {removed.Count:N0} of {plan.Length:N0}")
                    + (result.Errors.FirstOrDefault() is { } failure ? " · " + failure : "");
            }
            else if (removed.Count == 0)
            {
                StatusText.Text = result.Errors.FirstOrDefault() ?? T("未移除任何文件", "No files were removed");
            }
            else
            {
                ClearVisuals();
                ResultList.ItemsSource = GalleryStage.ItemsSource = CopiesList.ItemsSource = null;
                selectedGroup = null;
                ListStage.Visibility = GalleryStage.Visibility = EmptyStage.Visibility = Expanded.Visibility = Visibility.Collapsed;
                SortBar.Visibility = GroupPager.Visibility = InspectorPanel.Visibility = Visibility.Collapsed;
                ReceiptStage.Visibility = Visibility.Visible;
                Controls.WorkspaceMotion.PlayFadeScaleSettle(ReceiptStage, 220);
                ReceiptTitle.Text = removed.Count == plan.Length ? T("清理完成", "Cleanup complete") : T("部分文件已回收", "Partially recycled");
                ReleasedText.Text = T($"已回收 {FileDisplay.Size(bytes)}", $"Reclaimed {FileDisplay.Size(bytes)}");
                RemovedText.Text = T($"{removed.Count:N0} 个文件已移入 Windows 回收站", $"{removed.Count:N0} files moved to Windows Recycle Bin");
                StatusText.Text = result.Errors.FirstOrDefault() ?? T("清理完成", "Cleanup complete");
            }
            activeJob?.Complete($"已回收 {removed.Count:N0} / {plan.Length:N0} 项", result.Errors,
                token.IsCancellationRequested || removed.Count != plan.Length || result.Errors.Count > 0, cancelled: token.IsCancellationRequested, hasSuccess: removed.Count > 0);
        }, "查重回收");
    }

    private void ReceiptDone_Click(object sender, RoutedEventArgs e)
    {
        if (review.Length == 0) ResetToEmpty(preserveScope: true);
        else ShowResultsStage();
    }

    private void OpenBin_Click(object sender, RoutedEventArgs e)
    {
        try { new WindowsSpaceRecycler().OpenRecycleBin(); }
        catch (Exception error) { StatusText.Text = error.Message; }
    }

    private async Task<DuplicateArtwork> LoadPhotoAsync(string path, int edge)
    {
        if (!active) throw new OperationCanceledException();
        var token = visuals.Token;
        await Task.Delay(50, token);
        if (thumbnails.TryGetValue(path, out var cached))
        {
            thumbnailLru.Remove(cached.Node);
            thumbnailLru.AddLast(cached.Node);
            return cached.Art;
        }
        var art = await DuplicateArtwork.LoadAsync(path, edge, false, token);
        token.ThrowIfCancellationRequested();
        if (art.Bitmap is not null)
        {
            if (thumbnails.TryGetValue(path, out var existing))
            {
                thumbnailLru.Remove(existing.Node);
                thumbnailLru.AddLast(existing.Node);
                thumbnails[path] = (art, existing.Node);
            }
            else
            {
                while (thumbnails.Count >= ThumbnailCacheCapacity && thumbnailLru.First is { } oldest)
                {
                    thumbnailLru.RemoveFirst();
                    thumbnails.Remove(oldest.Value);
                }
                var node = thumbnailLru.AddLast(path);
                thumbnails[path] = (art, node);
            }
        }
        return art;
    }
}
