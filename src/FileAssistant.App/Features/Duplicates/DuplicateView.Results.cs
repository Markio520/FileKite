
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
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? $"本地磁盘 ({root.TrimEnd('\\')})" : $"{drive.VolumeLabel} ({root.TrimEnd('\\')})";
                var used = FileDisplay.Size(Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace));
                DriveNavList.Children.Add(MakeLeftNavButton(label, "\uEDA2", used, string.Equals(scopePath, root, StringComparison.OrdinalIgnoreCase), () => SelectScopeQuick(root)));
            }
        }
        catch { }

        var commons = new (string Title, string Glyph, string Path)[]
        {
            ("桌面", "\uE7F4", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("下载", "\uE896", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
            ("文档", "\uE8A5", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            ("图片", "\uEB9F", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures))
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
        scopePath = path;
        SearchFilterBox.Text = path;
        UpdateScopeDisplays();
        RebuildLeftScopeNav();
    }

    private void UpdateScopeDisplays()
    {
        if (HasResults) return;
        var hasScope = !string.IsNullOrWhiteSpace(scopePath);
        CenterSummary.Text = hasScope ? $"当前扫描范围：{scopePath}" : "选择或拖入目录，开始文件查重";
        ScopeSummaryText.Text = hasScope ? scopePath : "尚未选择目录（可在左侧点击磁盘/常用位置，或拖入任意文件夹）";
        EmptyScanButton.IsEnabled = hasScope && operation is null;
        UpdateFooterSummary();
    }

    private void ShowResultsStage()
    {
        if (review.Length == 0)
        {
            ResetToEmpty(preserveScope: true);
            EmptyTitle.Text = IncludeSmall.IsChecked == true ? "未发现可清理的重复文件" : "未发现大于 100 KB 的重复文件，可勾选「包含小文件」重试";
            return;
        }

        EmptyStage.Visibility = ReceiptStage.Visibility = Expanded.Visibility = Visibility.Collapsed;
        SortBar.Visibility = Visibility.Visible;
        ChangeScopeButton.Visibility = Visibility.Visible;

        LeftPaneTitle.Text = "分类与位置";
        LeftScopePanel.Visibility = Visibility.Collapsed;
        LeftFilterPanel.Visibility = Visibility.Visible;

        RightPaneTitle.Text = "副本对比与清理";
        ScopeInfoCard.Visibility = Visibility.Collapsed;
        InspectorPanel.Visibility = Visibility.Visible;

        SetGalleryMode(galleryMode);
        RebuildLeftFilterNav();
        ApplyFiltersAndShowPage(0);
    }

    private void RebuildLeftFilterNav()
    {
        CategoryNavList.Children.Clear();
        LocationNavList.Children.Clear();

        long allBytes = review.Sum(g => g.Bytes);
        CategoryNavList.Children.Add(MakeLeftNavButton($"全部重复 ({review.Length:N0})", "\uE8A9", FileDisplay.Size(allBytes), selectedCategory == 0, () =>
        {
            selectedCategory = 0;
            RebuildLeftFilterNav();
            ApplyFiltersAndShowPage(0);
        }));

        var byKind = review.ToLookup(g => (int)g.Kind);
        for (int i = 0; i < CategoryNames.Length; i++)
        {
            int idx = i + 1;
            var bucket = byKind[i];
            int count = bucket.Count();
            long bytes = bucket.Sum(g => g.Bytes);
            var category = MakeLeftNavButton($"{CategoryNames[i]} ({count:N0})", CategoryGlyphs[i], FileDisplay.Size(bytes), selectedCategory == idx, () =>
            {
                selectedCategory = idx;
                RebuildLeftFilterNav();
                ApplyFiltersAndShowPage(0);
            });
            category.IsEnabled = count > 0;
            CategoryNavList.Children.Add(category);
        }

        var topFolders = review
            .SelectMany(g => g.Group.Files.Select(f => TopFolderKey(f.Path)))
            .Where(k => k.Length > 0)
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .ToArray();

        LocationNavList.Children.Add(MakeLeftNavButton("全部位置", "\uE8B7", "", selectedLocationRoot is null, () =>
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

    private void ApplyFiltersAndShowPage(int page)
    {
        IEnumerable<CleanupGroup> seq = review;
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
        filteredCopyCount = filtered.Sum(g => g.RemoveCount);
        filteredBytes = filtered.Sum(g => g.Bytes);
        UpdateColumnHeaders();
        if (active) ShowPage(page);
    }

    private ListViewBase GroupList => galleryMode ? GalleryStage : ResultList;

    private void ShowPage(int page, HashSet<CleanupGroup>? preserveSelection = null)
    {
        ClearVisuals();
        int totalPages = Math.Max(1, (filtered.Length + PageSize - 1) / PageSize);
        groupPage = Math.Clamp(page, 0, totalPages - 1);
        int thumbnailEdge = galleryMode ? 224 : 68;
        var rows = filtered.Skip(groupPage * PageSize).Take(PageSize)
            .Select(g => new DuplicateGroupRow(g, path => LoadPhotoAsync(path, thumbnailEdge))).ToArray();
        var previous = preserveSelection is not null ? selectedGroup?.Review : null;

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
            ? "Ctrl 或 Shift 可多选本页 · 右键查看操作"
            : "可尝试清空搜索词或切换左侧分类";

        UpdateInspector();
    }

    private void UpdateResultSummary()
    {
        CenterSummary.Text = filtered.Length > 0
            ? $"发现 {filtered.Length:N0} 组 · 可清理 {filteredCopyCount:N0} 份 · {FileDisplay.Size(filteredBytes)}"
            : "当前筛选条件下没有重复文件";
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
        HeroMeta.Text = $"单份 {group.SingleSizeText} · 共 {group.CopyCount} 份 · 可省 {group.ReclaimText}";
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
            bool blocked = !wholeGroup && copies.Any(row => row.IsKeeper);
            CopiesCaption.Text = copies.Length == 0 ? "所有副本" : $"已选 {copies.Length:N0} 份";
            CleanThisGroupBtn.Content = wholeGroup || copies.Length == 0 && selectedGroup?.Review.KeepsOriginal == false
                ? "回收整组…" : copies.Length == 0 ? "清理本组" : "清理所选";
            CleanThisGroupBtn.IsEnabled = selectedGroup is not null && !blocked;

            FooterSummary.Text = copies.Length > 0
                ? blocked ? "所选包含保留原件" : $"{(wholeGroup ? "整组" : "所选")} {copies.Length:N0} 份 · {FileDisplay.Size(copies.Sum(row => Math.Max(0, row.File.Allocated)))}"
                : chosen.Length > 0
                    ? $"所选 {chosen.Length:N0} 组 · 可清理 {chosen.Sum(row => row.RemoveCount):N0} 份"
                    : $"筛选结果 · 可清理 {filteredCopyCount:N0} 份";
            PrimaryActionButton.Content = wholeGroup ? "回收整组…" : "移入回收站";
            PrimaryActionButton.IsEnabled = filtered.Length > 0 && !blocked;
            ToolTipService.SetToolTip(PrimaryActionButton, FooterSummary.Text);
        }
        else
        {
            bool ready = !string.IsNullOrWhiteSpace(scopePath) && ReceiptStage.Visibility != Visibility.Visible;
            FooterSummary.Text = ready ? "已就绪 · 点击开始查重" : "待选择扫描范围";
            PrimaryActionButton.Content = "开始查重";
            PrimaryActionButton.IsEnabled = ready;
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
        if (selection is not null) ShowPage(groupPage, selection);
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
        ColName.Content = sortMode == 3 ? "重复文件 ↑" : "重复文件";
        ColCount.Content = sortMode == 1 ? "副本数 ↓" : "副本数";
        ColSize.Content = sortMode == 2 ? "单份大小 ↓" : "单份大小";
        ColReclaim.Content = sortMode == 0 ? "可释放 ↓" : "可释放";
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
        if (active) UpdateFooterSummary();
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
        copy.Owner.ChooseKeeper(copy.IsKeeper ? null : copy.File);
        filteredBytes += copy.Owner.Review.Bytes - previousBytes;
        filteredCopyCount += copy.Owner.RemoveCount - previousCount;
        foreach (var item in selectedCopies) item.RefreshState();
        UpdateResultSummary();
        UpdateHero();
        RenderPair();
        UpdateFooterSummary();
    }

    private void PreviousPage_Click(object sender, RoutedEventArgs e) => ShowPage(groupPage - 1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => ShowPage(groupPage + 1);

    private void ChangeFilter_Click(object sender, RoutedEventArgs e)
    {
        if (operation is null && !string.IsNullOrWhiteSpace(scopePath) && HasResults)
            StartScan();
    }

    private async void RuleChanged(object? sender, EventArgs e)
    {
        if (editingRule || operation is not null) return;
        if ((OriginalRule)KeepRule.SelectedValue == OriginalRule.DirectoryPriority)
        {
            editingRule = true;
            try
            {
                var input = new TextBox { AcceptsReturn = true, Text = string.Join(Environment.NewLine, priorityDirs), PlaceholderText = "每行一个绝对目录路径" };
                var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "优先保留这些目录", Content = input, PrimaryButtonText = "应用", CloseButtonText = "取消" };
                var result = await dialog.ShowAsync();
                var dirs = input.Text.Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (result != ContentDialogResult.Primary || dirs.Length == 0 || dirs.Any(p => !Path.IsPathFullyQualified(p)))
                    KeepRule.SelectedValue = 0;
                else
                    priorityDirs = dirs;
            }
            finally { editingRule = false; }
        }
        if (groups.Count > 0) ReapplyKeepRule();
    }

    private void ReapplyKeepRule()
    {
        bool small = IncludeSmall.IsChecked == true || referenceFile != null;
        var rule = (OriginalRule)KeepRule.SelectedValue;
        running = RunAsync(async token =>
        {
            var next = await Task.Run(() => CleanupReview.Prepare(groups, small, rule, priorityDirs, token), token);
            token.ThrowIfCancellationRequested();
            review = next;
            ShowResultsStage();
        });
    }

    private async void CleanSingleGroup_Click(object sender, RoutedEventArgs e)
    {
        if (selectedGroup is null) return;
        var copies = CopiesList.SelectedItems.OfType<DuplicateCopyRow>().ToArray();
        if (copies.Length > 0)
            await CleanCopiesAsync(copies);
        else
            await ConfirmRecycleAsync([selectedGroup.Review]);
    }

    private void Recycle(CleanupGroup[] scope, DuplicateFile[] plan, bool showReceipt, HashSet<DuplicateGroup> wholeGroups)
    {
        recycling = true;
        running = RunAsync(async token =>
        {
            var partialGroups = scope.Select(g => g.Group).Where(g => !wholeGroups.Contains(g)).ToArray();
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
                next.Add(kept);
            }
            review = next.ToArray();

            if (!showReceipt && review.Length > 0 && removed.Count > 0)
            {
                RebuildLeftFilterNav();
                ApplyFiltersAndShowPage(groupPage);
                StatusText.Text = result.Errors.FirstOrDefault() ?? $"已将 {removed.Count:N0} 份文件移入回收站";
            }
            else if (removed.Count == 0)
            {
                StatusText.Text = result.Errors.FirstOrDefault() ?? "未移除任何文件";
            }
            else
            {
                ClearVisuals();
                ResultList.ItemsSource = GalleryStage.ItemsSource = CopiesList.ItemsSource = null;
                selectedGroup = null;
                ListStage.Visibility = GalleryStage.Visibility = EmptyStage.Visibility = Expanded.Visibility = Visibility.Collapsed;
                SortBar.Visibility = GroupPager.Visibility = InspectorPanel.Visibility = Visibility.Collapsed;
                ReceiptStage.Visibility = Visibility.Visible;
                ReceiptTitle.Text = removed.Count == plan.Length ? "清理完成" : "部分文件已回收";
                ReleasedText.Text = $"已回收 {FileDisplay.Size(bytes)}";
                RemovedText.Text = $"{removed.Count:N0} 个文件已移入 Windows 回收站";
                StatusText.Text = result.Errors.FirstOrDefault() ?? "清理完成";
            }
        });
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
        var token = visuals.Token;
        await Task.Delay(50, token);
        if (thumbnails.TryGetValue(path, out var cached)) return cached;
        var art = await DuplicateArtwork.LoadAsync(path, edge, false, token);
        token.ThrowIfCancellationRequested();
        if (art.Bitmap is not null)
        {
            if (thumbnails.Count >= 24) thumbnails.Remove(thumbnails.Keys.First());
            thumbnails[path] = art;
        }
        return art;
    }
}
