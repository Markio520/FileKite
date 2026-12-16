using System.Diagnostics;
using FileAssistant.App.Controls;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace FileAssistant.App.Features.Settings;

public sealed partial class SettingsDialog
{
    private sealed record IndexDrive(string Root, DriveType Type, bool Ready, string VolumeName);
    private IReadOnlyList<IndexDrive> driveSnapshot = [];
    private TextBlock? indexTitle, indexDescription, indexPillText;
    private Border? indexPill, indexPillDot;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? indexDotBreath;
    private SettingsFlowPanel? volumeHost;
    private Button? indexSync, indexRebuild, indexFast;
    private bool hasSelectedVolume;
    private string? renderedVolumeSelection;
    private long driveCheckTime;
    private bool loadingDrives, loadedDrives, readingIndexStatus, indexActionPending, indexReadyForAction;

    private void BuildSearch()
    {
        AddSection("NTFS 全盘索引", "NTFS volume index", "全盘索引 NTFS USN 增量 实时 同步 监听 重建 预热 驻留内存 卷 盘符 磁盘 排除目录 node_modules .git $Recycle.Bin System Volume Information include exclude volumes memory",
            cards =>
        {
            var summary = new StackPanel { Spacing = 3 };
            indexTitle = Label(T("正在读取索引状态…", "Reading index status…"), "SettingHeading");
            indexTitle.FontSize = 14.5;
            indexPillDot = new Border { Width = 6, Height = 6, CornerRadius = new(3), Style = LocalStyle("SettingStatusDotMuted"), VerticalAlignment = VerticalAlignment.Center };
            indexPillText = Label(T("检查中", "Checking"), "SettingCaption");
            indexPillText.FontSize = 11;
            indexPill = new Border
            {
                Style = LocalStyle("SettingInset"), BorderThickness = new(1), CornerRadius = new(11),
                Padding = new(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = Horizontal(5, indexPillDot, indexPillText)
            };
            indexDescription = Label("", "SettingCaption");
            summary.Children.Add(Flow(8, indexTitle, indexPill));
            summary.Children.Add(indexDescription);
            indexSync = ActionButton(T("同步", "Sync"), () => RunIndexAction(false), canExecute: CanRunIndexAction);
            indexRebuild = ActionButton(T("重建索引", "Rebuild index"), () => RunIndexAction(true), canExecute: CanRunIndexAction);

            volumeHost = Flow(6);
            cards.Children.Add(BentoGroup(g =>
            {
                g.AddCustom(
                    Pair(Leading(TintedIconBadge("\uEDA2", "WorkspaceSuccessBrush", 36, 16), summary), Flow(6, indexSync, indexRebuild), 410),
                    minHeight: 68, padding: new(16, 13, 16, 13));
                g.AddCustom(
                    Pair(Label(T("纳入实时索引的本地卷", "Local volumes included in the index")), volumeHost, 440, stackAt: 3),
                    minHeight: 50, padding: new(16, 11, 16, 12), dividerLeft: 16);
                var fastTitle = T("极速建库（NTFS 极速读取）", "Build index using NTFS fast read");
                indexFast = ActionButton(T("极速建库", "Build fast"), RunFastBuild, canExecute: () => hasSelectedVolume && !indexActionPending);
                g.Row(fastTitle, indexFast, T("授权后只读本地 NTFS 卷。取消授权或使用其他文件系统时，通过目录扫描建库。",
                    "Allow read-only access to local NTFS volumes. Other file systems and declined requests use a folder scan."), "\uE945");
                g.SwitchRow(T("随软件启动预热索引", "Warm up the index at startup"), s => s.PrewarmIndex, (s, v) => s with { PrewarmIndex = v },
                    T("关闭后，首次使用全盘搜索时加载索引", "When off, the index is loaded on the first full-volume search."), "\uE823");
            }));
            renderedVolumeSelection = null;
            Bind(_ => RenderIndexDrives());
            cards.Children.Add(Exclusions());
        });
        AddSection("检索匹配、预览与空间口径", "Search matching, preview & size", "中文 拼音 首字母 隐藏文件 保护 全文 上限 空格 播放 静音 默认 空间统计 逻辑 分配 physical allocated content match",
            cards =>
        {
            cards.Children.Add(BentoGroup(g =>
            {
                g.SwitchRow(T("中文文件名拼音与首字母检索", "Match Chinese names by pinyin or initials"), s => s.PinyinSearch, (s, v) => s with { PinyinSearch = v },
                    T("例如输入「htbg」可匹配「合同报告.docx」", "For example, “htbg” matches “合同报告.docx”."), "\uE8C1");
                g.SwitchRow(T("显示系统隐藏文件与受保护目录", "Show hidden files and protected directories"), s => s.ShowHidden, (s, v) => s with { ShowHidden = v }, glyph: "\uE7B3");
                var limitTitle = T("文件内容搜索单文件跳过上限", "Maximum file size for content search");
                int[] limits = [20, 50, 200, 0];
                (int Value, string Label)[] LimitOptions(SizeUnits units) => limits.Select(mib =>
                {
                    var size = FileDisplay.Size(mib * 1_048_576L, units);
                    return (mib, mib == 0 ? T("不限制", "Unlimited") : mib == 50 ? string.Format(T("{0}（推荐）", "{0} (recommended)"), size) : size);
                }).ToArray();
                var displayedUnits = shown.Units;
                var limit = Select(limitTitle, s => s.ContentLimitMB, mib => Save(s => s with { ContentLimitMB = mib }), LimitOptions(displayedUnits));
                Bind(s =>
                {
                    if (s.Units == displayedUnits) return;
                    displayedUnits = s.Units;
                    limit.ItemsSource = LimitOptions(s.Units).Select((option, i) => new SelectionOption(i, option.Label)).ToArray();
                });
                g.Row(limitTitle, limit, glyph: "\uE8A5");
                g.ChoiceRow(T("快速预览 (QuickLook) 音视频策略", "Quick Look media playback"), s => s.Playback, (s, v) => s with { Playback = v },
                [
                    (MediaPlayback.Play, T("自动播放并保留音量", "Autoplay with sound")),
                    (MediaPlayback.Muted, T("自动播放但默认静音", "Autoplay muted")),
                    (MediaPlayback.Paused, T("暂停于首帧", "Pause on the first frame"))
                ], glyph: "\uE768");
                g.ChoiceRow(T("空间分析默认统计口径", "Default space analysis metric"), s => s.LogicalSpaceSize, (s, v) => s with { LogicalSpaceSize = v },
                [
                    (false, T("磁盘实际分配大小", "Allocated size on disk")), (true, T("文件逻辑字节大小", "Logical file size"))
                ], T("分配大小统计文件在磁盘上占用的空间", "Allocated size measures how much disk space is assigned to files."), "\uEB05");
            }));
        });
    }

    private bool CanRunIndexAction() => indexReadyForAction && !indexActionPending;
    private void UpdateIndexButtons()
    {
        var reason = indexActionPending || indexStatus.Updating
            ? T("索引任务正在运行，请稍后再试。", "Wait for the current indexing job to finish.")
            : hasSelectedVolume ? T("正在读取索引状态。", "Reading index status.")
            : T("请先选择要索引的本地卷。", "Select a local volume to index first.");
        void Update(Button? button, bool enabled)
        {
            if (button is null) return;
            button.IsEnabled = enabled;
            ToolTipService.SetToolTip(button, enabled ? null : reason);
            AutomationProperties.SetHelpText(button, enabled ? "" : reason);
        }
        Update(indexSync, CanRunIndexAction());
        Update(indexRebuild, CanRunIndexAction());
        Update(indexFast, hasSelectedVolume && !indexActionPending);
    }

    private bool indexMetadataDirty = true;
    private int indexRevision;
    private (long Items, int Ready, int Selected, bool Updating) indexStatus;

    private async void RefreshIndexStatus(bool periodic = false)
    {
        if (!periodic) indexMetadataDirty = true;
        if (!opened || readingIndexStatus || indexTitle is null || indexDescription is null ||
            !SectionVisible("search", T("NTFS 全盘索引", "NTFS volume index"))) return;
        var title = indexTitle;
        readingIndexStatus = true;
        try
        {
            // The working-set caption stays live. Stable volume metadata does not require a SQLite query.
            bool refresh = indexMetadataDirty || indexRevision != App.IndexRevision || indexStatus.Updating != (App.Index?.IsUpdating == true);
            if (refresh)
            {
                indexMetadataDirty = false;
                indexRevision = App.IndexRevision;
                var snapshot = await Task.Run(SettingsOperations.GetIndexStatus);
                if (!opened || indexTitle != title || !SectionVisible("search", T("NTFS 全盘索引", "NTFS volume index"))) return;
                indexStatus = snapshot;
            }
            var state = indexStatus;
            indexTitle.Text = string.Format(T("已索引 {0:N0} 个文件与目录", "{0:N0} files and folders indexed"), state.Items);
            string status = state.Updating && state.Selected > 0 && state.Ready == state.Selected
                ? T("文件名已可搜索，正在后台同步", "File names are searchable. Background sync is in progress.") :
                state.Updating ? T("正在更新索引", "Updating index") :
                state.Selected == 0 ? T("当前没有纳入的卷", "No volumes included") :
                state.Ready == state.Selected ? T("索引已就绪", "Index ready") :
                !shown.PrewarmIndex && state.Ready == 0 ? T("按需加载 · 首次搜索时启动", "On demand · starts on the first search") :
                T("正在等待索引就绪", "Waiting for the index");
            indexDescription.Text = status + " · " + string.Format(T("就绪卷 {0}/{1} · 纸鸢进程驻留内存 {2}", "{0}/{1} volumes ready · FileKite resident memory {2}"),
                state.Ready, state.Selected, FileDisplay.Size(Environment.WorkingSet, shown.Units));
            if (refresh) UpdateIndexPill(state.Updating, state.Selected > 0 && state.Ready == state.Selected);
            indexReadyForAction = !state.Updating && state.Selected > 0;
            hasSelectedVolume = state.Selected > 0;
            UpdateIndexButtons();
        }
        catch (Exception error)
        {
            if (!opened || indexTitle != title) return;
            indexMetadataDirty = true;
            indexTitle.Text = T("暂时无法读取索引状态", "Index status is unavailable");
            indexDescription.Text = error.Message;
            indexReadyForAction = false;
            hasSelectedVolume = false;
            UpdateIndexButtons();
        }
        finally { readingIndexStatus = false; }
        LoadIndexDrives();
    }

    private void UpdateIndexPill(bool updating, bool ready)
    {
        if (indexPill is null || indexPillDot is null || indexPillText is null) return;
        bool light = ActualTheme == ElementTheme.Light;
        if (updating)
        {
            var c = light ? Windows.UI.Color.FromArgb(255, 0xA6, 0x65, 0x1A) : Windows.UI.Color.FromArgb(255, 0xE8, 0xB8, 0x6D);
            indexPillDot.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(c);
            indexPillText.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(c);
            indexPill.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(30, c.R, c.G, c.B));
            indexPill.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(65, c.R, c.G, c.B));
            indexPillText.Text = T("后台同步中", "Syncing");
            if (Controls.WorkspaceMotion.Enabled)
            {
                if (indexDotBreath is null)
                {
                    indexDotBreath = new Microsoft.UI.Xaml.Media.Animation.Storyboard { RepeatBehavior = Microsoft.UI.Xaml.Media.Animation.RepeatBehavior.Forever, AutoReverse = true };
                    var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation { From = 1d, To = 0.3d, Duration = TimeSpan.FromMilliseconds(650) };
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, indexPillDot);
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
                    indexDotBreath.Children.Add(anim);
                }
                indexDotBreath.Begin();
            }
        }
        else
        {
            indexDotBreath?.Stop();
            indexPillDot.Opacity = 1;
            if (ready)
            {
                indexPill.Style = LocalStyle("SettingStatusPillOk");
                indexPillDot.Style = LocalStyle("SettingStatusDotOk");
                indexPillDot.ClearValue(Border.BackgroundProperty);
                indexPill.ClearValue(Border.BackgroundProperty);
                indexPill.ClearValue(Border.BorderBrushProperty);
                indexPillText.Style = LocalStyle("SettingSuccess");
                indexPillText.FontSize = 11;
                indexPillText.ClearValue(TextBlock.ForegroundProperty);
                indexPillText.Text = T("索引就绪", "Ready");
            }
            else
            {
                indexPill.Style = LocalStyle("SettingInset");
                indexPillDot.Style = LocalStyle("SettingStatusDotMuted");
                indexPillDot.ClearValue(Border.BackgroundProperty);
                indexPill.ClearValue(Border.BackgroundProperty);
                indexPill.ClearValue(Border.BorderBrushProperty);
                indexPillText.Style = LocalStyle("SettingCaption");
                indexPillText.FontSize = 11;
                indexPillText.ClearValue(TextBlock.ForegroundProperty);
                indexPillText.Text = T("待就绪", "Pending");
            }
        }
    }

    private async Task RunFastBuild()
    {
        if (indexActionPending || App.Index is not { } engine) return;
        indexActionPending = true;
        UpdateIndexButtons();
        try
        {
            await engine.RebuildFastAsync(App.Stopping);
            Notify(T("索引建库完成", "Index build completed"), "", InfoBarSeverity.Success);
        }
        finally { indexActionPending = false; RefreshIndexStatus(); }
    }

    private async Task RunIndexAction(bool rebuild)
    {
        if (indexActionPending) return;
        if (rebuild && !await ConfirmAsync(T("重建本机索引？", "Rebuild the local index?"),
            T("将重新读取已选卷的文件和目录。重建期间，部分位置的搜索结果可能暂时不完整。",
              "FileKite will read the selected volumes again. Some locations may return partial results until rebuilding finishes."),
            T("重建索引", "Rebuild index"))) return;
        indexActionPending = true;
        UpdateIndexButtons();
        try
        {
            if (rebuild) await SettingsOperations.RebuildIndexAsync();
            else await SettingsOperations.SynchronizeIndexAsync();
            Notify(rebuild ? T("索引重建请求已完成", "Index rebuild request completed") : T("索引同步请求已完成", "Index sync request completed"),
                "", InfoBarSeverity.Success);
        }
        finally { indexActionPending = false; RefreshIndexStatus(); }
    }

    private async void LoadIndexDrives()
    {
        if (!opened || volumeHost is null || loadingDrives || driveCheckTime != 0 && Stopwatch.GetElapsedTime(driveCheckTime).TotalSeconds < 12) return;
        loadingDrives = true; driveCheckTime = Stopwatch.GetTimestamp();
        try
        {
            var drives = await Task.Run(() =>
            {
                var result = new List<IndexDrive>();
                foreach (var d in SettingsOperations.GetIndexDrives())
                {
                    var info = new DriveInfo(d.Root);
                    if (info.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                    bool ready = info.IsReady;
                    string label = "";
                    try { if (ready) label = info.VolumeLabel; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                    result.Add(new(info.Name, info.DriveType, ready, label));
                }
                return result.OrderBy(item => item.Root, StringComparer.OrdinalIgnoreCase).ToArray();
            });
            if (!opened) return;
            if (!loadedDrives || !driveSnapshot.SequenceEqual(drives))
            {
                if (loadedDrives) indexMetadataDirty = true;
                renderedVolumeSelection = null;
            }
            driveSnapshot = drives;
            loadedDrives = true;
            RenderIndexDrives();
        }
        catch (Exception error)
        {
            if (opened) Notify(T("无法读取本地卷", "Could not read local volumes"), error.Message, InfoBarSeverity.Warning);
        }
        finally { loadingDrives = false; }
    }

    private string[] DefaultIndexVolumes() => driveSnapshot.Where(d => d.Ready).Select(d => d.Root).ToArray();

    private void RenderIndexDrives()
    {
        if (volumeHost is null) return;
        var settings = App.Preferences.Current;
        var selected = new HashSet<string>(settings.IndexedVolumes ?? DefaultIndexVolumes(), StringComparer.OrdinalIgnoreCase);
        string fingerprint = string.Join('|', selected.Order(StringComparer.OrdinalIgnoreCase));
        if (fingerprint == renderedVolumeSelection) return;
        renderedVolumeSelection = fingerprint;
        volumeHost.Children.Clear();
        var candidates = driveSnapshot.ToList();
        candidates.AddRange(selected.Where(root => !candidates.Any(d => d.Root.Equals(root, StringComparison.OrdinalIgnoreCase)))
            .Select(root => new IndexDrive(root, DriveType.Unknown, false, "")));
        if (candidates.Count == 0)
        {
            volumeHost.Children.Add(Label(!loadedDrives ? T("正在读取本地卷…", "Reading local volumes…") : T("无可用本地卷", "No local volumes available"), "SettingCaption"));
            return;
        }
        foreach (var drive in candidates)
        {
            string kind = !drive.Ready ? T("未连接", "Offline") : drive.VolumeName.Length > 0 ? drive.VolumeName :
                drive.Root.Equals(Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase) ? T("系统盘", "System") :
                drive.Type == DriveType.Removable ? T("移动盘", "Removable") : T("本地磁盘", "Local disk");
            string name = drive.Root.TrimEnd('\\') + "  " + kind;
            var button = new ToggleButton
            {
                Style = LocalStyle("SettingVolume"), Content = (selected.Contains(drive.Root) ? "✓ " : "") + name, IsChecked = selected.Contains(drive.Root),
                MinHeight = 28, MinWidth = 0, Padding = new(10, 3, 10, 3), FontSize = 12,
                IsEnabled = drive.Ready || selected.Contains(drive.Root)
            };
            NameControl(button, name, "Settings.Volume." + drive.Root[0]);
            button.Click += async (_, _) =>
            {
                bool include = button.IsChecked == true;
                renderedVolumeSelection = null;
                await Save(s =>
                {
                    var roots = new HashSet<string>(s.IndexedVolumes ?? DefaultIndexVolumes(), StringComparer.OrdinalIgnoreCase);
                    if (include) roots.Add(drive.Root); else roots.Remove(drive.Root);
                    return s with { IndexedVolumes = roots.Order(StringComparer.OrdinalIgnoreCase).ToArray() };
                });
                RenderIndexDrives();
            };
            volumeHost.Children.Add(button);
        }
    }

    private Expander Exclusions()
    {
        string title = T("搜索默认排除目录", "Excluded directories");
        var countLabel = Label("", "SettingCaption");
        countLabel.FontSize = 11;
        var countBadge = new Border
        {
            Style = LocalStyle("SettingAccentPill"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = countLabel
        };
        var input = new TextBox
        {
            Style = LocalStyle("SettingFieldStyle"),
            PlaceholderText = T("输入目录名或完整路径…", "Directory name or full path…"), MinWidth = 0, FontSize = 12.5, MinHeight = 32
        };
        NameControl(input, title, "Settings.Exclude.Input");
        var tags = Flow(6);
        string[]? previous = null;
        Bind(s =>
        {
            countLabel.Text = string.Format(T("已排除 {0} 项", "{0} excluded"), s.ExcludedDirectories.Length);
            if (previous is not null && previous.SequenceEqual(s.ExcludedDirectories)) return;
            previous = s.ExcludedDirectories;
            tags.Children.Clear();
            foreach (string rule in s.ExcludedDirectories)
            {
                var name = Label(rule, "SettingCaption");
                name.TextWrapping = TextWrapping.Wrap;
                var remove = ActionButton("×", () => Save(current => current with { ExcludedDirectories = current.ExcludedDirectories
                    .Where(p => !p.Equals(rule, StringComparison.OrdinalIgnoreCase)).ToArray() }));
                remove.Style = LocalStyle("SettingBareButton"); remove.MinHeight = 22; remove.MinWidth = 22;
                NameControl(remove, T("移除此排除项", "Remove this exclusion") + " · " + rule);
                var tag = new Grid { ColumnSpacing = 4 };
                tag.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
                tag.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                Place(tag, name); Place(tag, remove, 1);
                var chip = new Border
                {
                    Style = LocalStyle("SettingInset"),
                    BorderThickness = new(1),
                    CornerRadius = new(8),
                    MinHeight = 26,
                    Padding = new(9, 2, 3, 2),
                    Child = tag
                };
                tags.Children.Add(chip);
            }
            if (tags.Children.Count == 0) tags.Children.Add(Label(T("没有排除目录", "No directories excluded"), "SettingCaption"));
        });
        async Task Add()
        {
            var candidate = input.Text.Trim().Trim('"').Trim();
            if (Path.IsPathFullyQualified(candidate)) candidate = Path.TrimEndingDirectorySeparator(candidate);
            if (string.IsNullOrWhiteSpace(candidate)) { input.Focus(FocusState.Programmatic); return; }
            if (App.Preferences.Current.ExcludedDirectories.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                Notify(T("此目录已在排除列表中", "This directory is already excluded"), candidate);
                return;
            }
            await Save(s => s with { ExcludedDirectories = s.ExcludedDirectories.Append(candidate).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() });
            if (App.Preferences.Current.ExcludedDirectories.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                input.Text = "";
        }
        var add = ActionButton(T("添加", "Add"), Add);
        input.KeyDown += async (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; await Add(); } };
        var browse = ActionButton(T("浏览…", "Browse…"), async () =>
        {
            try
            {
                var folders = await FileInput.FileInputSources.PickFolderAsync();
                if (!opened || folders.Count == 0) return;
                input.Text = folders[0];
                await Add();
            }
            catch (Exception error) { Notify(T("无法选择目录，请手动输入。", "Cannot open the folder picker. Enter a path instead."), error.Message); }
        });
        NameControl(browse, T("选择要排除的目录", "Choose a directory to exclude"), "Settings.Exclude.Browse");
        var entry = new Grid { ColumnSpacing = 7, HorizontalAlignment = HorizontalAlignment.Stretch };
        entry.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        entry.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        entry.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Place(entry, input); Place(entry, browse, 1); Place(entry, add, 2);

        var headerText = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        headerText.Children.Add(Horizontal(8, Label(title), countBadge));
        headerText.Children.Add(Label(T("过滤开发依赖缓存与系统回收站，避免零碎缓存淹没结果", "Skip dependency caches and system folders in search results."), "SettingCaption"));

        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(Leading(IconBadge("\uE71C"), headerText));
        header.Children.Add(entry);
        header.MinHeight = 52;
        return Disclosure(title, header, tags, expanded: false);
    }
}
