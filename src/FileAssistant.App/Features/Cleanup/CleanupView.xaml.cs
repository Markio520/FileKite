using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Cleanup;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace FileAssistant.App.Features.Cleanup;

public sealed partial class CleanupView : UserControl
{
    private CleanupViewModel Model => App.Cleanup;
    private bool rendering, active;
    private bool viewingResults;
    private bool confirmingUninstall;
    private string? vendorSelection;
    private string uninstallOutcome = "";
    private string actionScope = "";
    private object? softwareSource, pathsSource, planSource, resultsSource, residuesSource, locksSource;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? radarTimer;
    private long radarStartTicks;
    private long lastAnimatedBytes = -1;
    public CleanupView()
    {
        InitializeComponent();
        TakeOwnershipSwitch.Toggled += PermissionSwitch_Toggled;
        AdministratorSwitch.Toggled += PermissionSwitch_Toggled;
        SoftwareList.AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler(SoftwareList_DoubleTapped), handledEventsToo: true);
        preferredFoldersWidth = App.PaneWidths.GetWidth("Cleanup.Folders");
        Search.RegisterPropertyChangedCallback(FilterSearchBox.TextProperty, Search_Changed);
        Search.RegisterPropertyChangedCallback(FilterSearchBox.SelectedValueProperty, Search_Changed);
        radarTimer = DispatcherQueue.CreateTimer();
        radarTimer.Interval = TimeSpan.FromMilliseconds(24);
        radarTimer.IsRepeating = true;
        radarTimer.Tick += (_, _) =>
        {
            var t = (System.Diagnostics.Stopwatch.GetElapsedTime(radarStartTicks).TotalSeconds % 1.35) / 1.35;
            var eased = 1.0 - Math.Pow(1.0 - t, 2.4);
            RadarOuterScale.ScaleX = RadarOuterScale.ScaleY = 0.45 + 0.65 * eased;
            RadarOuterRing.Opacity = Math.Clamp(0.95 * (1.0 - eased), 0, 1);
        };
        Loaded += (_, _) => { Model.Changed += Model_Changed; WorkspaceLocalization.LanguageChanged += OnLanguageChanged; Render(); };
        Unloaded += (_, _) => { radarTimer?.Stop(); Model.Changed -= Model_Changed; WorkspaceLocalization.LanguageChanged -= OnLanguageChanged; };
        ActualThemeChanged += (_, _) => Render();
        var paste = new KeyboardAccelerator { Key = Windows.System.VirtualKey.V, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        paste.Invoked += async (_, e) => { if (!Model.FilesMode || Model.IsBusy || FocusManager.GetFocusedElement(XamlRoot) is TextBox) return; e.Handled = true; await PasteAsync(); };
        KeyboardAccelerators.Add(paste);
        Render();
    }
    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);
    private void OnLanguageChanged(object? sender, EventArgs e) => Render();
    public async void SetActive(bool value)
    {
        if (active == value) return;
        active = value;
        if (!active) { radarTimer?.Stop(); return; }
        Render();
        if (!Model.HasLoaded && !Model.FilesMode && !Model.IsBusy) await Model.LoadSoftwareAsync();
    }
    public void FocusQuery() { if (Model.FilesMode) Search.FocusQuery(); else if (!Model.ShowResidues) SoftwareQuery.Focus(FocusState.Programmatic); }
    private void Model_Changed(object? sender, EventArgs e)
    {
        if (rendering) return;
        if (!Model.IsBusy && !ReferenceEquals(pathsSource, Model.Paths) && Model.Results.Length == 0)
            viewingResults = false;
        Render();
    }
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void Render()
    {
        if (!active || Status is null) return;
        rendering = true;
        try
        {
            var busy = Model.IsBusy; var files = Model.FilesMode; var residue = !files && Model.ShowResidues && Model.DirectPlan is null;
            var direct = !files && Model.DirectPlan is not null;
            FileDropSurface.AllowDrop = files;
            var results = !busy && viewingResults;
            var uninstallResult = results && !files && !residue && Model.SelectedSoftware is not null;
            UpdateListChrome(files, residue);
            SoftwareTab.IsChecked = !files; FilesTab.IsChecked = files;
            SoftwareTab.IsEnabled = FilesTab.IsEnabled = Refresh.IsEnabled = EmptyItems.IsEnabled = !busy;
            var emptyLabel = T("空项清理 · 空文件夹、0 字节文件和失效快捷方式", "Clean empty folders, zero-byte files and broken shortcuts");
            ToolTipService.SetToolTip(EmptyItems, emptyLabel);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(EmptyItems, emptyLabel);
            Refresh.Visibility = Visible(!files); SoftwareArea.Visibility = Visible(!files && !residue);
            FilesArea.Visibility = Visible(files); ResidueArea.Visibility = Visible(residue);
            SoftwareOptions.Visibility = Visible(!busy && !files && !results && !residue);
            CleanupOptions.Visibility = Visible(!busy && !results && (files || residue));
            OptionsTitle.Text = busy ? T("正在处理", "Processing") : results ? T("本次处理结果", "Results") : files ? T("粉碎设置", "Shredder settings") : residue ? T("清理设置", "Cleanup settings") : T("卸载设置", "Uninstall settings");
            FilesList.IsEnabled = SoftwareList.IsEnabled = ResidueList.IsEnabled = Back.IsEnabled = !busy;
            CleanupOptionsHeading.Text = files ? T("粉碎强度", "Shred intensity") : T("处理方式", "Delete method");
            ShredMethodGrid.Visibility = Visible(files);
            ResidueMethodGrid.Visibility = Visible(!files);
            TakeOwnershipRow.Visibility = Visible(files);
            TileShredQuick.IsEnabled = TileShredStandard.IsEnabled = TilePermanent.IsEnabled = TileRecycle.IsEnabled =
                TileResidueRecycle.IsEnabled = TileResiduePermanent.IsEnabled =
                AdministratorSwitch.IsEnabled = TakeOwnershipSwitch.IsEnabled = !busy;
            AdministratorSwitch.IsOn = Model.Elevated;
            TakeOwnershipSwitch.IsOn = Model.TakeOwnership;
            if (!busy && !results && (files || residue)) RenderMethodCardVisuals(files, residue);
            Status.Text = busy ? Model.ProgressText : string.Empty;
            var showCompleted = results && !files && Model.CurrentUninstallStep == UninstallStep.Completed;
            UpdateUninstallStepper(busy || showCompleted, Model.CurrentUninstallStep);
            var hideIdleStatus = (!files && !residue && !results && Model.SelectedSoftware is not null &&
                (Model.Message == Model.SoftwareSelectionHint || Model.Message.EndsWith("大小来自安装登记，可能不完整。", StringComparison.Ordinal)))
                || direct;
            IdleStatusText.Text = busy || hideIdleStatus ? string.Empty : Model.Message;
            IdleStatusBanner.Visibility = Visible(!busy && !uninstallResult && !hideIdleStatus && Model.Message.Length > 0);
            RadarScanBanner.Visibility = Visible(busy || showCompleted);
            RadarIcon.Visibility = Status.Visibility = Progress.Visibility = Cancel.Visibility = Visible(busy);
            if (busy) { if (radarTimer is { IsRunning: false }) { radarStartTicks = System.Diagnostics.Stopwatch.GetTimestamp(); radarTimer.Start(); } }
            else radarTimer?.Stop();

            if (residue)
            {
                var checkedItems = ResidueList.SelectedItems.Cast<ResidueRow>().Select(row => row.Item).ToArray();
                var registry = checkedItems.Count(item => item.Kind is ResidueKind.RegistryKey or ResidueKind.RegistryValue);
                var uncertain = Model.Residues.Count(item => item.Confidence < 5);
                ResidueReviewHint.Text = T($"已选文件或目录 {checkedItems.Length - registry} 项 · 注册表 {registry} 项。清单中有 {uncertain} 项归属未确认，可能含个人数据，请逐项核对。",
                    $"{checkedItems.Length - registry} files or folders and {registry} registry entries selected. Review {uncertain} unverified candidates. They may contain personal data.");
            }
            var estimatedBytes = files && Model.Plan is { } plan ? plan.Roots.Sum(r => r.Bytes) : 0;
            FreedBytesCard.Visibility = Visible(!busy && !uninstallResult && files && estimatedBytes > 0);
            if (!busy && files && estimatedBytes > 0 && estimatedBytes != lastAnimatedBytes)
            {
                lastAnimatedBytes = estimatedBytes;
                WorkspaceMotion.AnimateRollingBytes(FreedBytesValue, estimatedBytes, WorkspaceFile.FormatSize);
            }
            else if (estimatedBytes <= 0) lastAnimatedBytes = -1;

            Cancel.IsEnabled = !Model.IsCancelling;
            Cancel.Content = !files && !residue ? T("停止等待 / 检查", "Stop waiting / check") : T("停止", "Stop");
            Details.IsEnabled = Model.Results.Length + Model.Warnings.Length + (Model.Plan?.Issues.Count ?? 0) > 0;
            Details.Visibility = Visible(!uninstallResult && Details.IsEnabled);
            UninstallResultCard.Visibility = Visible(uninstallResult);
            if (uninstallResult && Model.SelectedSoftware is { } resultSoftware)
            {
                var installed = Model.SelectedIsInstalled;
                RegisteredBadge.Visibility = Visible(installed);
                RemovedBadge.Visibility = Visible(!installed);
                UninstallResultName.Text = resultSoftware.Name;
                UninstallResultDescription.Text = installed
                    ? uninstallOutcome + (Model.CanDirectUninstall ? T(" 可核对自主卸载清单。", " You can review the direct uninstall list.")
                        : Model.CanOpenUninstallWizard ? T(" 可打开官方卸载向导重试。", " You can open the official uninstaller to retry.") : T(" 可刷新列表核对登记。", " Refresh the list to verify registration."))
                    : uninstallOutcome;
                DirectUninstallResult.Visibility = Visible(installed && Model.CanDirectUninstall);
                OpenUninstallWizard.Visibility = Visible(installed && Model.CanOpenUninstallWizard);
                OpenUninstallWizard.Style = Model.CanDirectUninstall
                    ? (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] : (Style)Resources["CleanupPrimaryVendorActionStyle"];
                OpenUninstallWizard.HorizontalAlignment = HorizontalAlignment.Stretch;
                OpenUninstallWizard.IsEnabled = Model.CanOpenUninstallWizard;
                ScanUninstallResidue.Visibility = Visible(!installed);
                ScanUninstallResidue.IsEnabled = Model.CanScanResidue;
            }
            RenderLists(files, residue);
            int targetCount = files ? FilesList.SelectedItems.Count : 0;
            ClearFiles.Content = T("清空清单", "Clear list");
            ClearFiles.IsEnabled = !busy && Model.Paths.Length > 0;
            RemoveFiles.IsEnabled = !busy && FilesList.SelectedItems.Count > 0;
            if (!ReferenceEquals(residuesSource, Model.Residues)) { residuesSource = Model.Residues; ResidueList.ItemsSource = Model.Residues.Select(item => new ResidueRow(item)).ToArray(); }
            if (!ReferenceEquals(locksSource, Model.Locks))
            {
                locksSource = Model.Locks;
                var owners = Model.Locks.Select(item => new CleanupLockRow(item)).ToArray();
                LocksList.ItemsSource = owners;
                foreach (var owner in owners.Where(owner => owner.Item.CanClose)) LocksList.SelectedItems.Add(owner);
            }
            LocksPanel.Visibility = Visible(!busy && Model.Locks.Length > 0); LocksList.IsEnabled = !busy;
            LocksSystemHint.Visibility = Visible(!busy && Model.Locks.Any(item => !item.CanClose));
            CloseLocks.IsEnabled = TerminateLocks.IsEnabled = !busy && SelectedLocks().Length > 0 && LocksList.SelectedItems.Cast<CleanupLockRow>().All(row => row.Item.CanClose);
            RebootDeletePanel.Visibility = Visible(!busy && Model.CanScheduleRebootDelete);
            RebootDeleteButton.IsEnabled = !busy && Model.CanScheduleRebootDelete;
            SoftwareName.Text = Model.SelectedSoftware?.Name ?? T("选择一个软件", "Select an app");
            var hasSelected = Model.SelectedSoftware is not null;
            SoftwareEmptyHint.Visibility = Visible(!hasSelected);
            SoftwareMetaDivider.Visibility = SoftwareMetaGrid.Visibility = SoftwareStatusBadge.Visibility = Visible(hasSelected);
            if (Model.SelectedSoftware is { } selected)
            {
                SoftwarePublisher.Text = string.IsNullOrWhiteSpace(selected.Publisher) ? T("未提供", "Not provided") : selected.Publisher;
                SoftwareVersion.Text = string.IsNullOrWhiteSpace(selected.Version) ? T("未提供", "Not provided") : selected.Version;
                SoftwareSize.Text = selected.EstimatedBytes > 0 ? "≈ " + WorkspaceFile.FormatSize(selected.EstimatedBytes) : T("未提供", "Not provided");
                var hasLocation = !string.IsNullOrWhiteSpace(selected.InstallLocation);
                LocateSoftware.Content = T("定位安装目录", "Show install folder");
                LocateSoftware.Visibility = Visible(hasLocation);
                SoftwareLocationLabel.Visibility = SoftwareLocation.Visibility = Visible(hasLocation);
                SoftwareLocation.Text = selected.InstallLocation;
                if (!Model.SelectedIsInstalled)
                {
                    SoftwareStatusText.Text = T("登记已移除 · 可检查残留", "Unregistered · Ready to scan leftovers");
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "OpSuccessSoftBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSuccessBrush");
                }
                else if (selected.IsProtected)
                {
                    SoftwareStatusText.Text = T("受保护 · 不可卸载", "Protected · Cannot uninstall");
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "SystemFillColorCautionBrush");
                }
                else if (selected.CanDirectUninstall || selected.CanUninstall)
                {
                    SoftwareStatusText.Text = selected.CanDirectUninstall ? T("双击卸载并清理", "Double-click to uninstall & clean") : T("仅支持手动选择卸载方式", "Manual uninstall only");
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush");
                }
                else
                {
                    SoftwareStatusText.Text = T("未找到卸载入口", "No uninstaller found");
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush");
                }
            }
            ScanResidue.Visibility = Visible(Model.CanScanResidue);
            ScanResidue.IsEnabled = Model.CanScanResidue;
            var showManualWizard = !residue && Model.CanOpenUninstallWizard;
            var showQuietVendor = !residue && Model.CanUninstall && Model.SelectedSoftware?.CanUninstallQuietly == true;
            ManualUninstallWizard.Visibility = Visible(showManualWizard);
            QuietVendorUninstall.Visibility = Visible(showQuietVendor);
            VendorActionsCard.Header = T("官方卸载方式", "Official uninstall options");
            VendorActionsCard.Visibility = Visible(showManualWizard || showQuietVendor);
            if (!busy && vendorSelection != Model.SelectedSoftware?.Id)
            {
                vendorSelection = Model.SelectedSoftware?.Id;
                VendorActionsCard.IsExpanded = !Model.CanDirectUninstall && Model.CanUninstall;
            }
            var fileVerbZh = Model.Method switch
            {
                CleanupMethod.ShredQuick or CleanupMethod.ShredStandard => "彻底粉碎",
                CleanupMethod.Permanent => "永久删除",
                _ => "移入回收站"
            };
            var fileVerbEn = Model.Method switch
            {
                CleanupMethod.ShredQuick or CleanupMethod.ShredStandard => "Shred",
                CleanupMethod.Permanent => "Delete",
                _ => "Recycle"
            };
            Execute.Content = files ? T($"{fileVerbZh} {targetCount:N0} 项…", $"{fileVerbEn} {targetCount:N0} items…")
                : residue ? T($"清理选中的 {ResidueList.SelectedItems.Count} 项…", $"Clean {ResidueList.SelectedItems.Count} selected…")
                : T("卸载并清理…", "Uninstall & clean…");
            Execute.IsEnabled = files ? !busy && targetCount > 0 : residue ? !busy && ResidueList.SelectedItems.Count > 0
                : Model.CanDirectUninstall && SoftwareList.SelectedItem is SoftwareRow;
            Execute.Visibility = Visible(!busy && !results && (files || residue || Model.CanDirectUninstall || !hasSelected));
            var isDanger = (files || residue) && Model.Method != CleanupMethod.Recycle;
            Execute.Style = (Style)Application.Current.Resources[isDanger ? "WorkspaceDangerActionStyle" : "WorkspacePrimaryActionStyle"];
            ContinueSettings.Visibility = Visible(results);
            ContinueSettings.Content = uninstallResult ? T("返回软件信息", "Back to app details") : T("继续设置", "Back to settings");
            ContinueSettings.Style = (Style)Application.Current.Resources[uninstallResult ? "WorkspaceToolbarButtonStyle" : "OpActionStyle"];
            ActionNote.Visibility = Visible(!results);
            var scope = files ? T($"已选 {targetCount:N0} 项", $"{targetCount:N0} selected") + T(" · 含文件夹内全部内容", " · includes folder contents")
                : residue ? T($"已勾选 {ResidueList.SelectedItems.Count:N0} 项残留", $"{ResidueList.SelectedItems.Count:N0} leftovers checked")
                : Model.SelectedSoftware is { } target ? T("卸载 ", "Uninstall ") + target.Name : T("请选择要卸载的软件", "Select an app to uninstall");
            ActionNote.Text = busy && actionScope.Length > 0 ? actionScope : scope;
            ToolTipService.SetToolTip(ActionNote, ActionNote.Text);
        }
        finally { rendering = false; }
    }
    private void Software_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (rendering) return;
        viewingResults = false;
        Model.SelectSoftware((SoftwareList.SelectedItem as SoftwareRow)?.Item);
        Render();
    }
    private void FileSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (rendering || MarqueeSelection.GetIsSelecting(FilesList)) return;
        Files_MarqueeCommitted(sender, EventArgs.Empty);
    }
    private void Files_MarqueeCommitted(object? sender, EventArgs e)
    {
        if (rendering || Model.IsBusy) return;
        var selected = FilesList.SelectedItems.Cast<CleanupFileRow>().ToHashSet();
        foreach (CleanupFileRow row in FilesList.Items) Model.SetChecked(row.Path, selected.Contains(row));
        viewingResults = false;
        Render();
    }
    private void Residue_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!rendering) { viewingResults = false; Render(); } }
    private void Locks_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!rendering) Render(); }
    private async void SoftwareTab_Click(object sender, RoutedEventArgs e) { viewingResults = false; Model.SetMode(false); if (!Model.HasLoaded) await Model.LoadSoftwareAsync(); }
    private void FilesTab_Click(object sender, RoutedEventArgs e) { viewingResults = false; Model.SetMode(true); }
    private async void Refresh_Click(object sender, RoutedEventArgs e) =>
        await Model.LoadSoftwareAsync(preserveResult: UninstallResultCard.Visibility == Visibility.Visible);
    private async void RefreshUninstallResult_Click(object sender, RoutedEventArgs e) =>
        await Model.LoadSoftwareAsync(preserveResult: true);
    private void Back_Click(object sender, RoutedEventArgs e) { viewingResults = false; Model.BackToSoftware(); }
    private void Collapse_Click(object sender, RoutedEventArgs e) => DetailsPane.IsPaneOpen = false;
    private void Expand_Click(object sender, RoutedEventArgs e) => DetailsPane.IsPaneOpen = true;
    private void MethodTile_Click(object sender, RoutedEventArgs e)
    {
        if (rendering || sender is not Button { Tag: string raw } || !int.TryParse(raw, out int value)) return;
        Model.SetOptions((CleanupMethod)value, AdministratorSwitch.IsOn, TakeOwnershipSwitch.IsOn);
    }
    private void PermissionSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!rendering) Model.SetOptions(Model.Method, AdministratorSwitch.IsOn, TakeOwnershipSwitch.IsOn);
    }

    private void RenderMethodCardVisuals(bool files, bool residue)
    {
        bool dark = ActualTheme == ElementTheme.Dark;
        bool recoverable = Model.Method == CleanupMethod.Recycle;
        var dangerFg = new SolidColorBrush(dark ? Color.FromArgb(255, 240, 124, 117) : Color.FromArgb(255, 178, 46, 38));
        var dangerBg = new SolidColorBrush(dark ? Color.FromArgb(46, 209, 76, 68) : Color.FromArgb(24, 198, 59, 50));
        var dangerBorder = new SolidColorBrush(dark ? Color.FromArgb(170, 224, 102, 95) : Color.FromArgb(165, 178, 46, 38));
        var safeFg = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSuccessBrush");
        var safeBg = ResizableDialogShell.ResolveBrush(ActualTheme, "OpSuccessSoftBrush");
        var safeBorder = new SolidColorBrush(dark ? Color.FromArgb(160, 140, 224, 174) : Color.FromArgb(150, 40, 112, 70));
        var restBg = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
        var restBorder = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush");
        var textBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceTextBrush");
        var secondaryBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush");

        RecoverabilityBadge.Background = recoverable ? safeBg : dangerBg;
        RecoverabilityText.Foreground = recoverable ? safeFg : dangerFg;
        RecoverabilityText.Text = recoverable ? T("可恢复", "Recoverable") : T("不可恢复", "Irreversible");

        void StyleTile(Button tile, FontIcon icon, bool selected, bool isDangerTile)
        {
            if (selected)
            {
                tile.Background = isDangerTile ? dangerBg : safeBg;
                tile.BorderBrush = isDangerTile ? dangerBorder : safeBorder;
                tile.BorderThickness = new Thickness(1.5);
                icon.Foreground = isDangerTile ? dangerFg : safeFg;
            }
            else
            {
                tile.Background = restBg;
                tile.BorderBrush = restBorder;
                tile.BorderThickness = new Thickness(1);
                icon.Foreground = isDangerTile ? textBrush : secondaryBrush;
            }
        }

        if (files)
        {
            StyleTile(TileShredQuick, TileShredQuickIcon, Model.Method == CleanupMethod.ShredQuick, isDangerTile: true);
            StyleTile(TileShredStandard, TileShredStandardIcon, Model.Method == CleanupMethod.ShredStandard, isDangerTile: true);
            StyleTile(TilePermanent, TilePermanentIcon, Model.Method == CleanupMethod.Permanent, isDangerTile: true);
            StyleTile(TileRecycle, TileRecycleIcon, Model.Method == CleanupMethod.Recycle, isDangerTile: false);
        }
        else
        {
            StyleTile(TileResidueRecycle, TileResidueRecycleIcon, Model.Method == CleanupMethod.Recycle, isDangerTile: false);
            StyleTile(TileResiduePermanent, TileResiduePermanentIcon, Model.Method == CleanupMethod.Permanent, isDangerTile: true);
        }

        MethodStatusIcon.Glyph = recoverable ? "\uE946" : "\uE7BA";
        MethodStatusIcon.Foreground = recoverable ? safeFg : secondaryBrush;
        MethodNote.Text = Model.Method switch
        {
            CleanupMethod.ShredQuick => T("随机覆写并混淆文件名 · SSD 防常规恢复", "1-pass random overwrite & name scrub · defeats standard recovery"),
            CleanupMethod.ShredStandard => T("3 遍深度覆写并混淆名 · 适合高敏文件", "3-pass overwrite & name scrub · for sensitive files"),
            CleanupMethod.Permanent => T("直接永久移除 · 不经回收站且不可撤销", "Deletes permanently without Recycle Bin"),
            _ => residue
                ? (Model.BackupRegistry ? T("移入回收站 · 注册表项自动备份", "Moves to Recycle Bin · registry backed up") : T("移入回收站 · 注册表备份已关闭", "Moves to Recycle Bin · registry backup off"))
                : T("移入系统回收站 · 可随时还原", "Moves to Recycle Bin · recoverable anytime")
        };
        ToolTipService.SetToolTip(MethodNote, MethodNote.Text);
        MethodHelpDetail.Text = Model.Method switch
        {
            CleanupMethod.ShredQuick => T(
                "执行 1 遍随机数据覆写、截断归零并随机改名混淆后删除，无法恢复。机械硬盘覆写最彻底；固态硬盘（SSD）受磨损均衡特性限制可能保留底层物理页，但可消除常规数据恢复扫描。",
                "Performs a 1-pass random overwrite, zero-truncation, and filename obfuscation before unlinking. Thorough on HDD; SSD wear leveling may retain physical pages, though standard recovery tools are defeated."),
            CleanupMethod.ShredStandard => T(
                "执行 3 遍覆写（随机 → 归零 → 随机）并混淆原文件名后删除，无法恢复。大文件耗时较长；机械硬盘最彻底，固态硬盘（SSD）受磨损均衡限制，但可消除常规恢复扫描。",
                "Performs a 3-pass overwrite (random → zero → random) + filename obfuscation. Slower on large files; thorough on HDD and defeats standard recovery tools on SSD."),
            CleanupMethod.Permanent => T(
                "直接向文件系统发出删除请求，不经回收站，无法常规恢复；但不对磁盘扇区内容进行覆写。",
                "Deletes directly without sending to the Recycle Bin. Fast and non-recoverable via Recycle Bin, without sector overwriting."),
            _ => T(
                "将文件移入 Windows 回收站，可随时还原；若所在卷不支持回收站，会停止并报告，绝不静默降级为永久删除。",
                "Moves items to the Windows Recycle Bin. Stops and reports if unsupported; never silently downgrades to permanent deletion.")
        };
    }

    private async void LockIcon_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Image { Tag: string path } image || path.Length == 0) return;
        await Controls.ShellIconLoader.LoadIntoAsync(image, path, () => Equals(image.Tag, path));
    }
    private async void AddFiles_Click(object sender, RoutedEventArgs e) => await AddAsync(FileInputSources.PickFilesAsync);
    private async void AddFolder_Click(object sender, RoutedEventArgs e) => await AddAsync(FileInputSources.PickFolderAsync);
    private async Task AddAsync(Func<Task<IReadOnlyList<string>>> read) { try { viewingResults = false; Model.AddPaths(await read()); } catch (Exception error) { Model.Feedback(error.Message); } }
    private async Task PasteAsync() => await AddAsync(() => FileInputSources.ReadAsync(Clipboard.GetContent()));
    private async void Paste_Click(object sender, RoutedEventArgs e) => await PasteAsync();
    private void Files_DragOver(object sender, DragEventArgs e)
    {
        if (!Model.FilesMode || !FileInputSources.CanRead(e.DataView)) return;
        e.Handled = true;
        e.AcceptedOperation = Model.IsBusy ? DataPackageOperation.None : DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.Caption = Model.IsBusy ? Settings.InterfaceText.Get("清理正在进行，请完成后再添加", "Wait for cleanup to finish.")
            : Settings.InterfaceText.Get("加入清理清单", "Add to cleanup list");
    }
    private async void Files_Drop(object sender, DragEventArgs e)
    {
        if (!Model.FilesMode || !FileInputSources.CanRead(e.DataView)) return;
        e.Handled = true;
        e.AcceptedOperation = Model.IsBusy ? DataPackageOperation.None : DataPackageOperation.Copy;
        if (Model.IsBusy) return;
        var deferral = e.GetDeferral();
        try { await ImportDropAsync(e.DataView); }
        finally { deferral.Complete(); }
    }
    internal async Task ImportDropAsync(DataPackageView data)
    {
        try
        {
            var paths = await FileInputSources.ReadPathsAsync(data);
            viewingResults = false;
            Model.AddPaths(paths);
        }
        catch (Exception error) { Model.Feedback(error.Message); }
    }
    private void ClearFiles_Click(object sender, RoutedEventArgs e) => Model.RemovePaths(Model.Paths);

    private void File_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Model.IsBusy || sender is not FrameworkElement { DataContext: CleanupFileRow row } target) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        var file = new Core.Features.Search.SearchFile(row.Path, row.IsDirectory, null, null);
        Add(T("快速预览", "Quick Look"), () => Preview.QuickLookDialog.ShowAsync(this, [file]));
        Add(T("定位", "Show in Explorer"), () =>
        {
            new WindowsFileInteraction().Reveal(file);
            return Task.CompletedTask;
        });
        Add(T("复制路径", "Copy path"), () =>
        {
            var data = new DataPackage();
            data.SetText(row.Path);
            Clipboard.SetContent(data);
            return Task.CompletedTask;
        });
        Add(T("移出清单", "Remove from list"), () =>
        {
            Model.RemovePaths([row.Path]);
            return Task.CompletedTask;
        });
        menu.ShowAt(target, e.GetPosition(target));

        void Add(string label, Func<Task> action)
        {
            var item = new MenuFlyoutItem { RequestedTheme = ActualTheme, Text = label };
            item.Click += async (_, _) =>
            {
                try { if (!Model.IsBusy) await action(); }
                catch (Exception error) { Model.Feedback(error.Message); }
            };
            menu.Items.Add(item);
        }
    }

    private void RemoveFiles_Click(object sender, RoutedEventArgs e) => Model.RemovePaths(FilesList.SelectedItems.Cast<CleanupFileRow>().Select(item => item.Path).ToArray());
    private async void FromStaging_Click(object sender, RoutedEventArgs e)
    {
        var bundle = await FileCollectionDialogs.PickFromStagingAsync(App.Workspace, this, "从暂存区导入清理清单", "导入");
        if (bundle is { Files.Count: > 0 }) Model.AddPaths(bundle.Files.Select(file => file.FullPath));
    }
    private void FromStaging_QuickImportRequested(object? sender, StagingQuickImportEventArgs e)
    {
        if (e.Bundle.Files.Count > 0) Model.AddPaths(e.Bundle.Files.Select(file => file.FullPath));
    }
    private async void ScanResidue_Click(object sender, RoutedEventArgs e) { viewingResults = false; await Model.ScanResidueAsync(); }
    private void ContinueSettings_Click(object sender, RoutedEventArgs e) { viewingResults = false; Render(); OptionsPanel.ScrollToTop(); }
    private void Cancel_Click(object sender, RoutedEventArgs e) => Model.Cancel();
    private CleanupLock[] SelectedLocks() => LocksList.SelectedItems.Cast<CleanupLockRow>().Select(item => item.Item).ToArray();
    private async void CloseLocks_Click(object sender, RoutedEventArgs e) => await CloseLocksAsync(false);
    private async void TerminateLocks_Click(object sender, RoutedEventArgs e) => await CloseLocksAsync(true);
    private async Task CloseLocksAsync(bool terminate)
    {
        var selected = SelectedLocks(); if (selected.Length == 0) return;
        var note = terminate ? T("将结束以下进程，未保存的工作可能丢失。退出后会重新核对删除目标，等待你确认。", "Selected processes will be terminated; unsaved work may be lost. Targets will be rechecked afterward.")
            : T("将请求以下程序关闭，请先保存工作。退出后会重新核对删除目标，等待你确认。", "Selected apps will be asked to close gracefully. Targets will be rechecked afterward.");
        if (await ConfirmAsync(terminate ? T("结束占用进程", "End locking processes") : T("关闭占用程序", "Close locking apps"), note,
            selected.Select(item => $"{item.Name} · PID {item.ProcessId}"), terminate ? T("结束进程", "End processes") : T("请求关闭", "Close apps"), danger: terminate, glyph: terminate ? "\uE7BA" : "\uE711"))
        {
            await Model.CloseLocksAsync(selected, terminate);
            if (Model.Results.Length > 0 && Model.Results.All(item => item.Status == CleanupStatus.Succeeded))
            {
                if (Model.FilesMode) await ExecuteFilesAsync();
                else if (Model.CanDirectUninstall) await ShowDirectPlanAsync();
            }
        }
    }
    private async void Execute_Click(object sender, RoutedEventArgs e)
    {
        if (Model.IsBusy) return;
        if (Model.FilesMode) await ExecuteFilesAsync();
        else if (Model.ShowResidues && Model.DirectPlan is null)
        {
            var selected = ResidueList.SelectedItems.Cast<ResidueRow>().Select(row => row.Item).ToArray();
            var uncertain = selected.Count(item => item.Confidence < 5);
            var warning = uncertain > 0 ? T($"其中 {uncertain} 项无法确认归属，可能含个人数据。", $"{uncertain} unverified items may contain personal data. ") : "";
            if (await ConfirmAsync(T("清理选中残留", "Clean selected leftovers"),
                warning + (Model.BackupRegistry ? T("注册表项先备份。文件将", "Registry keys are backed up first. Files will be ") : T("注册表项将直接移除。文件将", "Registry keys will be removed directly. Files will be ")) +
                (Model.Method == CleanupMethod.Recycle ? T("移入回收站。", "moved to the Recycle Bin.") : T("永久删除，无法通过回收站恢复。", "permanently deleted.")),
                selected.Select(item => item.Path + (item.ValueName is null ? "" : " → " + item.ValueName)),
                T("清理选中项", "Clean selected"), danger: uncertain > 0 || Model.Method != CleanupMethod.Recycle))
                await ShowOperationResultAsync(() => Model.RemoveResidueAsync(selected));
        }
        else if (Model.CanDirectUninstall)
            await ShowDirectPlanAsync();
    }

    private void SoftwareSort_Click(object sender, RoutedEventArgs e)
    {
        if (Model.IsBusy) return;
        var size = (string)((Button)sender).Tag == "Size";
        softwareDescending = size == sortSoftwareBySize ? !softwareDescending : size;
        sortSoftwareBySize = size;
        softwareSource = null;
        Render();
    }

    private async void SoftwareList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || SoftwareList.SelectedItem is not SoftwareRow row) return;
        e.Handled = true;
        await ActivateSoftwareRowAsync(row);
    }

    private void LocateSoftware_Click(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedSoftware is not { } software) return;
        try
        {
            if (!Path.IsPathFullyQualified(software.InstallLocation) || !Directory.Exists(software.InstallLocation))
                throw new DirectoryNotFoundException(T("安装目录不存在或不可访问。", "Install folder is missing or inaccessible."));
            new WindowsFileInteraction().Reveal(new Core.Features.Search.SearchFile(software.InstallLocation, true, null, null));
        }
        catch (Exception error) { WorkspaceToast.Show(XamlRoot, ActualTheme, T("无法定位", "Cannot locate folder"), error.Message, InfoBarSeverity.Error); }
    }

    private void SoftwareList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (Model.IsBusy || confirmingUninstall) return;
        var node = args.OriginalSource as DependencyObject;
        while (node is not null && node != SoftwareList && node is not ListViewItem) node = VisualTreeHelper.GetParent(node);
        var row = (node as ListViewItem)?.Content as SoftwareRow ?? (args.TryGetPosition(SoftwareList, out _) ? null : SoftwareList.SelectedItem as SoftwareRow);
        if (row is null) return;
        args.Handled = true;
        SoftwareList.SelectedItem = row;
        var menu = new MenuFlyout();
        void Add(string text, RoutedEventHandler handler, bool enabled)
        {
            var item = new MenuFlyoutItem { Text = text, RequestedTheme = ActualTheme, IsEnabled = enabled };
            item.Click += (s, e) =>
            {
                if (!Model.IsBusy && Model.SelectedSoftware?.Fingerprint == row.Item.Fingerprint && Model.SelectedSoftware.Id == row.Item.Id)
                    handler(s, e);
            };
            menu.Items.Add(item);
        }
        Add(T("定位安装目录", "Show install folder"), LocateSoftware_Click, !string.IsNullOrWhiteSpace(row.Item.InstallLocation));
        Add(T("自主卸载确认…", "Review direct uninstall…"), DirectUninstall_Click, Model.CanDirectUninstall);
        Add(T("打开官方卸载确认…", "Review official uninstall…"), OpenUninstallWizard_Click, Model.CanOpenUninstallWizard);
        if (row.Item.CanUninstallQuietly)
            Add(T("后台卸载确认…", "Review quiet uninstall…"), QuietVendorUninstall_Click, Model.CanUninstall);
        if (args.TryGetPosition(SoftwareList, out var position)) menu.ShowAt(SoftwareList, position);
        else menu.ShowAt(SoftwareList);
    }

    private async void SoftwareList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        var element = e.OriginalSource as DependencyObject;
        while (element is not null && element != SoftwareList && element is not ListViewItem)
            element = VisualTreeHelper.GetParent(element);
        if (element is not ListViewItem { Content: SoftwareRow row }) return;
        e.Handled = true;
        await ActivateSoftwareRowAsync(row);
    }

    private async Task ActivateSoftwareRowAsync(SoftwareRow row)
    {
        if (Model.IsBusy || confirmingUninstall) return;
        SoftwareList.SelectedItem = row;
        Model.SelectSoftware(row.Item);
        if (Model.CanDirectUninstall) await ShowDirectPlanAsync();
        else
        {
            confirmingUninstall = true;
            bool review = false;
            var quiet = !Model.CanOpenUninstallWizard;
            try
            {
                if (Model.CanUninstall && !row.Item.IsProtected && (!quiet || row.Item.CanUninstallQuietly))
                    review = await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
                    {
                        Title = row.Item.Name,
                        Subtitle = T("无法确认可自主卸载。下一步会显示官方卸载确认窗口，核对后才会运行卸载程序。",
                            "Direct uninstall is unavailable. Review the official uninstall details before running the uninstaller."),
                        PrimaryText = T("打开官方卸载确认…", "Review official uninstall…"),
                        Glyph = "\uE946"
                    });
                else await BentoDialog.ShowInfoAsync(this, row.Item.Name, row.Item.IsProtected
                    ? T("此软件受保护，不能在这里卸载。", "This app is protected and cannot be uninstalled here.")
                    : T("未找到可用的卸载入口。", "No uninstaller is available."));
            }
            finally { confirmingUninstall = false; }
            if (review && Model.SelectedSoftware == row.Item) await ConfirmUninstallAsync(row.Item, quiet);
        }
    }

    private async Task ConfirmUninstallAsync(InstalledSoftware software, bool quiet)
    {
        if (confirmingUninstall || !Model.CanUninstall || (quiet ? !software.CanUninstallQuietly : !Model.CanOpenUninstallWizard)) return;
        confirmingUninstall = true;
        try
        {
            if (await new UninstallConfirmation(software, quiet).ShowAsync(this)
                && Model.SelectedSoftware?.Fingerprint == software.Fingerprint && Model.SelectedSoftware.Id == software.Id)
                await ShowOperationResultAsync(async () =>
                {
                    await Model.UninstallAsync(quiet);
                    uninstallOutcome = Model.Message;
                });
        }
        finally { confirmingUninstall = false; }
    }

    private async void OpenUninstallWizard_Click(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedSoftware is { } software)
            await ConfirmUninstallAsync(software, quiet: false);
    }

    private async void QuietVendorUninstall_Click(object sender, RoutedEventArgs e)
    {
        if (Model.SelectedSoftware is { } software) await ConfirmUninstallAsync(software, quiet: true);
    }

    private async void DirectUninstall_Click(object sender, RoutedEventArgs e) => await ShowDirectPlanAsync();

    private async Task ShowDirectPlanAsync()
    {
        if (confirmingUninstall || Model.IsBusy) return;
        viewingResults = false;
        confirmingUninstall = true;
        try
        {
            await Model.PlanDirectUninstallAsync();
            if (!IsLoaded || XamlRoot is null || Model.SelectedSoftware is not { } target) return;
            if (Model.DirectPlan is not { } plan)
            {
                await BentoDialog.ShowInfoAsync(this, target.Name, Model.Message);
                return;
            }
            var dialog = new UninstallConfirmation(target, plan, Model.Residues, Model.UnconfirmedResidues);
            if (await dialog.ShowAsync(this) && Model.DirectPlan == plan)
            {
                var selected = dialog.SelectedResidues;
                await ShowOperationResultAsync(async () =>
                {
                    await Model.RunDirectUninstallAsync(selected, dialog.SelectedMethod);
                    uninstallOutcome = Model.Message;
                });
            }
            else if (Model.DirectPlan == plan)
            {
                Model.BackToSoftware();
            }
        }
        finally { confirmingUninstall = false; }
    }

    private async Task ShowOperationResultAsync(Func<Task> run)
    {
        actionScope = ActionNote.Text;
        OptionsPanel.ScrollToTop();
        await run();
        actionScope = "";
        viewingResults = true;
        Render();
        OptionsPanel.ScrollToTop();
    }
    private async void RebootDelete_Click(object sender, RoutedEventArgs e)
    {
        if (!Model.CanScheduleRebootDelete) return;
        var failed = Model.FailedFilePaths;
        var confirmed = await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
        {
            Title = T("登记重启时删除", "Schedule delete on reboot"),
            Subtitle = T("将向 Windows 登记以下目标，在下次重启系统、绝大多数程序尚未启动前由系统直接移除。",
                "Registers these locked targets with Windows to be deleted on next reboot before most apps start."),
            Glyph = "\uE777",
            Danger = true,
            Badges = [new BentoDialogBadge(T($"{failed.Length:N0} 个目标", $"{failed.Length:N0} targets"), BentoBadgeTone.Caution)],
            Items = failed,
            Footnote = T("需要管理员权限；重启兜底仅执行删除而不覆写内容，不含内核驱动强删。",
                "Requires administrator permission; reboot deletion removes files without overwriting."),
            PrimaryText = T("登记重启时删除", "Schedule on reboot")
        });
        if (confirmed)
            await ShowOperationResultAsync(() => Model.ScheduleRebootDeleteAsync(failed));
    }
    private async Task ExecuteFilesAsync()
    {
        if (Model.IsBusy || Model.Paths.Length == 0) return;
        var targets = FileTargets();
        if (targets.Length == 0) return;
        actionScope = ActionNote.Text;
        OptionsPanel.ScrollToTop();
        await Model.PlanAsync(targets);
        actionScope = "";
        if (!Model.CanRunFiles || Model.Plan is not { } plan) return;
        var method = Model.Method; var elevated = Model.Elevated;
        var totalNodes = plan.Roots.Sum(r => r.Nodes.Count);
        var totalBytes = plan.Roots.Sum(r => r.Bytes);
        bool isDanger = method != CleanupMethod.Recycle;
        var (title, subtitle, footnote, action, glyph) = method switch
        {
            CleanupMethod.ShredQuick => (
                T("确认彻底粉碎（快速 · 1 遍覆写）", "Confirm quick shred (1-pass overwrite)"),
                T("不可撤销，将覆写内容并混淆原名后删除。", "Irreversible. Files will be overwritten once and renamed before deletion."),
                T("机械盘最彻底；SSD 受磨损均衡限制，但可消除常规恢复扫描。", "Thorough on HDD; SSD wear leveling may retain physical pages, though standard recovery is defeated."),
                T("确认粉碎", "Shred now"),
                "\uE945"),
            CleanupMethod.ShredStandard => (
                T("确认彻底粉碎（深度 · 3 遍覆写）", "Confirm deep shred (3-pass overwrite)"),
                T("不可撤销，将执行 3 遍覆写（随机→归零→随机）并混淆原名后删除。", "Irreversible. 3-pass overwrite (random → zero → random) + name obfuscation."),
                T("大文件耗时较长；机械盘最彻底，SSD 可消除常规恢复扫描。", "Larger files take longer; thorough on HDD and defeats standard recovery on SSD."),
                T("确认粉碎", "Shred now"),
                "\uEA18"),
            CleanupMethod.Permanent => (
                T("确认永久删除所列目标", "Confirm permanent deletion"),
                T("此操作无法通过回收站恢复，将直接从磁盘删除所列目标。", "Cannot be recovered from Recycle Bin. Targets will be deleted immediately."),
                T("直接删除不覆写磁盘数据；如需防恢复请切换至彻底粉碎。", "Deletes directly without overwriting; switch to Shred to prevent recovery."),
                T("永久删除", "Delete permanently"),
                "\uE74D"),
            _ => (
                T("确认移入回收站", "Move to Recycle Bin"),
                T("将把以下目标移入系统回收站，可随时还原。", "Moves the listed targets to the Windows Recycle Bin where they can be restored."),
                T("若目标所在卷不支持回收站，会保留并明确报告。", "Targets on volumes without Recycle Bin support are kept and reported."),
                T("移入回收站", "Move to Recycle Bin"),
                "\uE72C")
        };

        var badges = new List<BentoDialogBadge>
        {
            new(T($"{plan.Roots.Count:N0} 个目标", $"{plan.Roots.Count:N0} targets")),
            new(T($"{totalNodes:N0} 项", $"{totalNodes:N0} items")),
            new(WorkspaceFile.FormatSize(totalBytes), isDanger ? BentoBadgeTone.Neutral : BentoBadgeTone.Success)
        };
        if (plan.Issues.Count > 0)
            badges.Add(new(T($"跳过 {plan.Issues.Count:N0} 项", $"{plan.Issues.Count:N0} skipped"), BentoBadgeTone.Caution));

        var confirmed = await BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
        {
            Title = title,
            Subtitle = subtitle,
            Glyph = glyph,
            Danger = isDanger,
            Badges = badges,
            Items = plan.Roots.Select(item => item.Path).ToArray(),
            Footnote = footnote,
            PrimaryText = action,
            AutomationId = "CleanupShredConfirmation"
        });
        if (confirmed && ReferenceEquals(Model.Plan, plan) && Model.Method == method && Model.Elevated == elevated)
            await ShowOperationResultAsync(Model.RunFilesAsync);
    }
    private Task<bool> ConfirmAsync(string title, string note, IEnumerable<string> paths, string action, bool danger = false, string glyph = "\uE74D")
    {
        var list = paths.ToArray();
        return BentoDialog.ConfirmAsync(this, new BentoConfirmOptions
        {
            Title = title,
            Subtitle = note,
            Glyph = glyph,
            Danger = danger,
            Badges = list.Length > 0 ? [new BentoDialogBadge(T($"{list.Length:N0} 项", $"{list.Length:N0} items"))] : null,
            Items = list,
            PrimaryText = action
        });
    }
    private async void Details_Click(object sender, RoutedEventArgs e)
    {
        var lines = Model.Results.Select(item => item.Path + "\n" + item.Message)
            .Concat(Model.Plan?.Issues.Select(item => item.Path + "\n" + item.Message) ?? [])
            .Concat(Model.Warnings)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
        if (ReferenceEquals(sender, UninstallResultDetails) && Model.Results.Length == 0 && !string.IsNullOrWhiteSpace(uninstallOutcome))
            lines.Insert(0, uninstallOutcome);
        await BentoDialog.ShowDetailsAsync(this, T("处理详情", "Operation details"),
            T($"共 {lines.Count:N0} 条处理记录与提示", $"{lines.Count:N0} entries"),
            lines, glyph: "\uE9D5");
    }

    private void UpdateUninstallStepper(bool visible, UninstallStep step)
    {
        if (UninstallStepper is null) return;
        bool show = visible && step != UninstallStep.None;
        UninstallStepper.Visibility = Visible(show);
        if (!show) return;
        bool isResidue = step == UninstallStep.Residue;
        bool isDone = step == UninstallStep.Completed;
        var okBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSuccessBrush");
        var activeBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceAccentBrush");
        var mutedBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush");
        var textBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceTextBrush");
        var secBrush = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush");

        Step1Dot.Background = isResidue || isDone ? okBrush : activeBrush;
        StepLine1.Background = isResidue || isDone ? okBrush : mutedBrush;
        Step2Dot.Background = isDone ? okBrush : isResidue ? activeBrush : mutedBrush;
        StepLine2.Background = isDone ? okBrush : mutedBrush;
        Step3Dot.Background = isDone ? okBrush : mutedBrush;

        Step1Label.Foreground = textBrush;
        Step2Label.Foreground = isResidue || isDone ? textBrush : secBrush;
        Step3Label.Foreground = isDone ? textBrush : secBrush;
    }
}
