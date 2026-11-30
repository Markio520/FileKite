using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Cleanup;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace FileAssistant.App.Features.Cleanup;

public sealed partial class CleanupView : UserControl
{
    private CleanupViewModel Model => App.Cleanup;
    private bool rendering;
    private bool viewingResults;
    private bool confirmingUninstall;
    private string uninstallOutcome = "";
    private string actionScope = "";
    private object? softwareSource, pathsSource, planSource, resultsSource, residuesSource, locksSource;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? radarTimer;
    private long radarStartTicks;
    private long lastAnimatedBytes = -1;
    public CleanupView()
    {
        InitializeComponent();
        SoftwareList.AddHandler(DoubleTappedEvent, new DoubleTappedEventHandler(SoftwareList_DoubleTapped), handledEventsToo: true);
        preferredFoldersWidth = App.PaneWidths.GetWidth("Cleanup.Folders");
        Search.RegisterPropertyChangedCallback(FilterSearchBox.TextProperty, Search_Changed);
        Search.RegisterPropertyChangedCallback(FilterSearchBox.SelectedValueProperty, Search_Changed);
        Method.ItemsSource = new[] { new SelectionOption(0, "移入回收站"), new SelectionOption(1, "永久删除") };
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
        Loaded += (_, _) => { Model.Changed += Model_Changed; Render(); };
        Unloaded += (_, _) => { radarTimer?.Stop(); Model.Changed -= Model_Changed; };
        var paste = new KeyboardAccelerator { Key = Windows.System.VirtualKey.V, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        paste.Invoked += async (_, e) => { if (!Model.FilesMode || Model.IsBusy || FocusManager.GetFocusedElement(XamlRoot) is TextBox) return; e.Handled = true; await PasteAsync(); };
        KeyboardAccelerators.Add(paste);
        Render();
    }
    public async void SetActive(bool active) { if (active && !Model.HasLoaded && !Model.FilesMode && !Model.IsBusy) await Model.LoadSoftwareAsync(); }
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
        if (Status is null) return;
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
            SoftwareTab.IsEnabled = FilesTab.IsEnabled = Refresh.IsEnabled = !busy;
            Refresh.Visibility = Visible(!files); SoftwareArea.Visibility = Visible(!files && !residue);
            FilesArea.Visibility = Visible(files); ResidueArea.Visibility = Visible(residue);
            SoftwareOptions.Visibility = Visible(!busy && !files && !results && !residue);
            CleanupOptions.Visibility = Visible(!busy && !results && (files || residue));
            OptionsTitle.Text = busy ? "正在处理" : results ? "本次处理结果" : files || residue ? "清理设置" : "卸载设置";
            FilesList.IsEnabled = SoftwareList.IsEnabled = ResidueList.IsEnabled = Back.IsEnabled = !busy;
            Method.IsEnabled = Administrator.IsEnabled = !busy; Method.SelectedValue = (int)Model.Method; Administrator.IsChecked = Model.Elevated;
            MethodNote.Text = Model.Method == CleanupMethod.Recycle ? "文件移入回收站，不支持时会停止并报告。" : "永久删除无法通过回收站恢复。";
            if (residue) MethodNote.Text += Model.BackupRegistry ? "注册表项会备份后移除。" : "注册表备份已关闭。";
            ResidueReviewHint.Text = "勾选要清理的残留；个人设置和数据也可能包含在内，请逐项核对。";
            Status.Text = busy ? Model.ProgressText : string.Empty;
            var hideIdleStatus = (!files && !residue && !results && Model.SelectedSoftware is not null &&
                (Model.Message == Model.SoftwareSelectionHint || Model.Message.EndsWith("大小来自安装登记，可能不完整。", StringComparison.Ordinal)))
                || direct;
            IdleStatusText.Text = busy || hideIdleStatus ? string.Empty : Model.Message;
            IdleStatusBanner.Visibility = Visible(!busy && !uninstallResult && !hideIdleStatus && Model.Message.Length > 0);
            RadarScanBanner.Visibility = Progress.Visibility = Cancel.Visibility = Visible(busy);
            if (busy) { if (radarTimer is { IsRunning: false }) { radarStartTicks = System.Diagnostics.Stopwatch.GetTimestamp(); radarTimer.Start(); } }
            else radarTimer?.Stop();

            var estimatedBytes = files && Model.Plan is { } plan ? plan.Roots.Sum(r => r.Bytes) : 0;
            FreedBytesCard.Visibility = Visible(!busy && !uninstallResult && files && estimatedBytes > 0);
            if (!busy && files && estimatedBytes > 0 && estimatedBytes != lastAnimatedBytes)
            {
                lastAnimatedBytes = estimatedBytes;
                WorkspaceMotion.AnimateRollingBytes(FreedBytesValue, estimatedBytes, WorkspaceFile.FormatSize);
            }
            else if (estimatedBytes <= 0) lastAnimatedBytes = -1;

            Cancel.IsEnabled = !Model.IsCancelling;
            Cancel.Content = !files && !residue ? "停止等待 / 检查" : "停止";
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
                    ? uninstallOutcome + (Model.CanDirectUninstall ? " 可核对自主卸载清单。"
                        : Model.CanOpenUninstallWizard ? " 可打开官方卸载向导重试。" : " 可刷新列表核对登记。")
                    : uninstallOutcome + " 可以扫描关联的文件和注册表残留，再逐项核对。";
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
            var targets = FileTargets();
            RemoveFiles.IsEnabled = !busy && FilesList.SelectedItems.Count > 0;
            if (!ReferenceEquals(residuesSource, Model.Residues)) { residuesSource = Model.Residues; ResidueList.ItemsSource = Model.Residues.Select(item => new ResidueRow(item)).ToArray(); }
            if (!ReferenceEquals(locksSource, Model.Locks)) { locksSource = Model.Locks; LocksList.ItemsSource = Model.Locks.Select(item => new CleanupLockRow(item)).ToArray(); }
            LocksPanel.Visibility = Visible(!busy && Model.Locks.Length > 0); LocksList.IsEnabled = !busy;
            CloseLocks.IsEnabled = TerminateLocks.IsEnabled = !busy && SelectedLocks().Length > 0 && LocksList.SelectedItems.Cast<CleanupLockRow>().All(row => row.Item.CanClose);
            SoftwareName.Text = Model.SelectedSoftware?.Name ?? "选择一个软件";
            var hasSelected = Model.SelectedSoftware is not null;
            SoftwareEmptyHint.Visibility = Visible(!hasSelected);
            SoftwareMetaDivider.Visibility = SoftwareMetaGrid.Visibility = SoftwareStatusBadge.Visibility = Visible(hasSelected);
            if (Model.SelectedSoftware is { } selected)
            {
                SoftwarePublisher.Text = string.IsNullOrWhiteSpace(selected.Publisher) ? "未提供" : selected.Publisher;
                SoftwareVersion.Text = string.IsNullOrWhiteSpace(selected.Version) ? "未提供" : selected.Version;
                SoftwareSize.Text = selected.EstimatedBytes > 0 ? WorkspaceFile.FormatSize(selected.EstimatedBytes) : "未提供";
                var hasLocation = !string.IsNullOrWhiteSpace(selected.InstallLocation);
                SoftwareLocationLabel.Visibility = SoftwareLocation.Visibility = Visible(hasLocation);
                SoftwareLocation.Text = selected.InstallLocation;
                if (!Model.SelectedIsInstalled)
                {
                    SoftwareStatusText.Text = "登记已移除 · 可检查残留";
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "OpSuccessSoftBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSuccessBrush");
                }
                else if (selected.IsProtected)
                {
                    SoftwareStatusText.Text = "受保护 · 不可卸载";
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "SystemFillColorCautionBrush");
                }
                else if (selected.CanDirectUninstall || selected.CanUninstall)
                {
                    SoftwareStatusText.Text = selected.CanDirectUninstall ? "支持自主卸载与官方入口" : "支持官方卸载";
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush");
                }
                else
                {
                    SoftwareStatusText.Text = "未找到卸载入口";
                    SoftwareStatusBadge.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSubtleBrush");
                    SoftwareStatusText.Foreground = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceSecondaryBrush");
                }
            }
            ScanResidue.Visibility = Visible(Model.CanScanResidue);
            ScanResidue.IsEnabled = Model.CanScanResidue;
            var showManualWizard = !residue && Model.CanOpenUninstallWizard &&
                (Model.CanDirectUninstall || Model.SelectedSoftware?.CanUninstallQuietly == true);
            var showQuietVendor = !residue && Model.CanDirectUninstall && Model.SelectedSoftware?.CanUninstallQuietly == true;
            ManualUninstallWizard.Visibility = Visible(showManualWizard);
            QuietVendorUninstall.Visibility = Visible(showQuietVendor);
            VendorActionsCard.Visibility = Visible(showManualWizard || showQuietVendor);
            Execute.Content = files ? $"{(Model.Method == CleanupMethod.Recycle ? "移入回收站" : "永久删除")} {targets.Length:N0} 项…"
                : residue ? $"清理选中的 {ResidueList.SelectedItems.Count} 项…"
                : Model.CanDirectUninstall ? "卸载软件…"
                : Model.SelectedSoftware is { CanUninstall: true, CanUninstallQuietly: false } ? "打开官方卸载向导" : "卸载所选软件…";
            Execute.IsEnabled = files ? !busy && targets.Length > 0 : residue ? !busy && ResidueList.SelectedItems.Count > 0
                : (Model.CanUninstall || Model.CanDirectUninstall) && SoftwareList.SelectedItem is SoftwareRow;
            Execute.Visibility = Visible(!busy && !results);
            Execute.Style = (Style)Application.Current.Resources[(files || residue) && Model.Method == CleanupMethod.Permanent ? "WorkspaceDangerActionStyle" : "WorkspacePrimaryActionStyle"];
            ContinueSettings.Visibility = Visible(results);
            ContinueSettings.Content = uninstallResult ? "返回软件信息" : "继续设置";
            ContinueSettings.Style = (Style)Application.Current.Resources[uninstallResult ? "WorkspaceToolbarButtonStyle" : "OpActionStyle"];
            ActionNote.Visibility = Visible(!results);
            var scope = files ? (FilesList.SelectedItems.Count > 0 ? $"已选 {targets.Length:N0} 项" : $"当前筛选列表 · {targets.Length:N0} 项") + " · 含文件夹内全部内容"
                : residue ? $"已勾选 {ResidueList.SelectedItems.Count:N0} 项残留"
                : Model.SelectedSoftware is { } target ? "卸载 " + target.Name : "请选择要卸载的软件";
            ActionNote.Text = busy && actionScope.Length > 0 ? actionScope : scope;
            ToolTipService.SetToolTip(ActionNote, ActionNote.Text);
        }
        finally { rendering = false; }
    }
    private string FileDetail(string path)
    {
        if (Model.Results.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } result) return result.Message;
        if (Model.Plan?.Issues.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } issue) return issue.Message;
        if (Model.Plan?.Roots.FirstOrDefault(item => item.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } root) return $"可处理 · {WorkspaceFile.FormatSize(root.Bytes)} · {root.Nodes.Count:N0} 个项目";
        if (Model.Plan?.Roots.Any(root => path.StartsWith(root.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) == true) return "已包含在上级目标中";
        return Model.Method == CleanupMethod.Recycle ? "拟移入回收站" : "拟永久删除";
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
        if (!Model.IsBusy) viewingResults = false;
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
    private void Options_Changed(object? sender, EventArgs e) { if (!rendering) Model.SetOptions((CleanupMethod)Method.SelectedValue, Administrator.IsChecked == true); }
    private void Options_Checked(object sender, RoutedEventArgs e) => Options_Changed(sender, EventArgs.Empty);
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
        var note = terminate ? "将结束以下进程，未保存的工作可能丢失。退出后会重新核对删除目标，等待你确认。" : "将请求以下程序关闭，请先保存工作。退出后会重新核对删除目标，等待你确认。";
        if (await ConfirmAsync(terminate ? "结束占用进程" : "关闭占用程序", note, selected.Select(item => $"{item.Name} · PID {item.ProcessId}"), terminate ? "结束进程" : "请求关闭"))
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
            if (await ConfirmAsync("清理选中残留", (Model.BackupRegistry ? "注册表项先备份。文件将" : "注册表项将直接移除。文件将") + (Model.Method == CleanupMethod.Recycle ? "移入回收站。" : "永久删除，无法通过回收站恢复。"), selected.Select(item => item.Path + (item.ValueName is null ? "" : " → " + item.ValueName)), "清理选中项"))
                await ShowOperationResultAsync(() => Model.RemoveResidueAsync(selected));
        }
        else if (Model.CanDirectUninstall)
            await ShowDirectPlanAsync();
        else if (Model.SelectedSoftware is { } software)
            await ConfirmUninstallAsync(software, software.CanUninstallQuietly);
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
        else if (Model.CanUninstall) await ConfirmUninstallAsync(row.Item, row.Item.CanUninstallQuietly);
        else
        {
            confirmingUninstall = true;
            try
            {
                var dialog = CleanupDialog(new ContentDialog { Title = row.Item.Name, Content = Model.SoftwareSelectionHint, CloseButtonText = "知道了" });
                await dialog.ShowAsync();
            }
            finally { confirmingUninstall = false; }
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
        await Model.PlanDirectUninstallAsync();
        if (Model.DirectPlan is not { } plan || Model.SelectedSoftware is not { } target) return;
        confirmingUninstall = true;
        try
        {
            var dialog = new UninstallConfirmation(target, plan, Model.Residues, Model.Method);
            if (await dialog.ShowAsync(this) && Model.DirectPlan == plan)
            {
                if (Model.Method != dialog.SelectedMethod)
                    Model.SetOptions(dialog.SelectedMethod, Model.Elevated);
                var selected = dialog.SelectedResidues;
                await ShowOperationResultAsync(async () =>
                {
                    await Model.RunDirectUninstallAsync(selected);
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
        var permanent = method == CleanupMethod.Permanent;
        var note = permanent ? "此操作无法通过回收站恢复。将删除以下目标。" : "将把以下目标移入回收站；不支持回收时会保留并报告。";
        if (plan.Issues.Count > 0) note += $"\n另有 {plan.Issues.Count} 个目标无法处理，将保留，可在详情中查看原因。";
        if (await ConfirmAsync(permanent ? "永久删除所列目标" : "移入回收站", note, plan.Roots.Select(item => item.Path), permanent ? "永久删除" : "移入回收站") &&
            ReferenceEquals(Model.Plan, plan) && Model.Method == method && Model.Elevated == elevated)
            await ShowOperationResultAsync(Model.RunFilesAsync);
    }
    private async Task<bool> ConfirmAsync(string title, string note, IEnumerable<string> paths, string action)
    {
        var panel = new StackPanel { Spacing = 12, MaxWidth = 620 };
        panel.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new ScrollViewer { MaxHeight = 320, Content = new TextBlock { Text = string.Join("\n", paths), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } });
        var dialog = CleanupDialog(new ContentDialog { Title = title, Content = panel, PrimaryButtonText = action,
            CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close });
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    private async void Details_Click(object sender, RoutedEventArgs e)
    {
        var lines = Model.Results.Select(item => item.Path + "\n" + item.Message).Concat(Model.Plan?.Issues.Select(item => item.Path + "\n" + item.Message) ?? []).Concat(Model.Warnings);
        if (ReferenceEquals(sender, UninstallResultDetails) && Model.Results.Length == 0) lines = new[] { uninstallOutcome }.Concat(lines);
        var dialog = CleanupDialog(new ContentDialog { Title = "处理详情", CloseButtonText = "关闭",
            Content = new ScrollViewer { MaxHeight = 480, Content = new TextBlock { Text = string.Join("\n\n", lines), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxWidth = 620 } } });
        await dialog.ShowAsync();
    }

    private ContentDialog CleanupDialog(ContentDialog dialog)
    {
        dialog.XamlRoot = XamlRoot;
        dialog.RequestedTheme = ActualTheme;
        dialog.Background = ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceDialogBrush");
        dialog.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        return DialogDismiss.Attach(dialog);
    }
}
