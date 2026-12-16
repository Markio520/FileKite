using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.SpaceAnalysis;
using FileAssistant.Infrastructure.FileSystem;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.SpaceAnalysis;

public sealed partial class SpaceAnalysisView
{
    private FolderMigrationEngine? migrationEngine;
    private FolderMigrationEngine MigrationEngine => migrationEngine ??= new FolderMigrationEngine(App.ProfileDirectory);

    private void RefreshMigrationsBadge()
    {
        if (MigrationsLedgerButton is null) return;
        try
        {
            var count = MigrationEngine.LoadRecords().Count;
            MigrationsLedgerButton.Content = count > 0
                ? T($"已迁移 · {count}", $"Migrated · {count}")
                : T("已迁移", "Migrated");
        }
        catch { }
    }

    private async void Migrate_Click(object sender, RoutedEventArgs e)
    {
        if (model.IsBusy || shownSnapshot is not { } snapshot) return;
        var selection = CurrentSelection();
        if (selection.Length != 1) return;
        var id = selection[0];
        if (id == 0 || !snapshot.Entries[id].IsDirectory) return;
        await OpenMigrationWizardAsync(snapshot.PathOf(id));
    }

    private async void MigrationsLedger_Click(object sender, RoutedEventArgs e)
    {
        await ShowMigrationLedgerAsync();
    }

    internal async Task OpenMigrationWizardAsync(string sourcePath)
    {
        if (showingDialog || XamlRoot is null) return;

        var safety = FolderMigrationPolicy.CheckSource(sourcePath);
        if (!safety.Allowed)
        {
            showingDialog = true;
            try
            {
                await BentoDialog.ShowInfoAsync(this,
                    T("此目录受系统保护，不可搬家", "Protected folder cannot be migrated"),
                    safety.Reason,
                    glyph: "\uE7BA");
            }
            finally { showingDialog = false; }
            return;
        }

        if (Directory.Exists(sourcePath) && (File.GetAttributes(sourcePath) & FileAttributes.ReparsePoint) != 0)
        {
            showingDialog = true;
            try
            {
                var target = NtfsJunction.TryReadTarget(sourcePath, out var t) && t is not null
                    ? T($"\n当前已联接至：{t}", $"\nCurrently linked to: {t}")
                    : "";
                await BentoDialog.ShowInfoAsync(this,
                    T("该目录已是目录联接", "Folder is already a junction"),
                    T("该文件夹已经是符号链接或 NTFS 目录联接，无需重复搬家。", "This folder is already a symlink or NTFS junction and does not need migration.") + target,
                    glyph: "\uE71B");
            }
            finally { showingDialog = false; }
            return;
        }

        var drives = FolderMigrationEngine.ListNtfsTargetDrives(sourcePath);
        if (drives.Length == 0)
        {
            showingDialog = true;
            try
            {
                await BentoDialog.ShowInfoAsync(this,
                    T("未找到可用的 NTFS 目标磁盘", "No NTFS target drive available"),
                    T("跨盘无损联接搬家需要本机存在可用的 NTFS 磁盘。", "Lossless NTFS junction migration requires an available local NTFS volume."),
                    glyph: "\uE7BA");
            }
            finally { showingDialog = false; }
            return;
        }

        var defaultDrive = drives[0];
        var suggestedTarget = FolderMigrationPolicy.SuggestTargetPath(sourcePath, defaultDrive.Root);

        var theme = ActualTheme;
        var cardBg = ResizableDialogShell.ResolveBrush(theme, "WorkspaceCardBrush");
        var borderBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceBorderBrush");
        var secondaryBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceSecondaryBrush");
        var accentBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceAccentBrush");
        var successBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceSuccessBrush");
        var dangerBrush = ResizableDialogShell.ResolveBrush(theme, "SystemFillColorCriticalBrush");
        var dangerBg = ResizableDialogShell.ResolveBrush(theme, "SystemFillColorCriticalBackgroundBrush");

        // --- Stage 1 UI ---
        var stage1 = new StackPanel { Spacing = 10 };

        // Visual flow diagram card
        var srcPathText = new TextBlock
        {
            Text = sourcePath,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var flowCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = cardBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = T("源文件夹（将在原位保留 NTFS 目录联接）", "Source folder (NTFS junction stays here)"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = secondaryBrush },
                    srcPathText,
                    new TextBlock
                    {
                        Text = T("搬至目标盘后，原路径会透明指向新位置，依赖该路径的软件、缓存与快捷方式均无感知。",
                            "After moving, the original path transparently points to the new drive so existing apps keep working."),
                        FontSize = 11.5,
                        Foreground = secondaryBrush,
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            }
        };
        stage1.Children.Add(flowCard);

        // Drive & Target selector card
        var driveDropDown = new SelectionDropDown
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = drives.Select((d, idx) => new SelectionOption(
                idx + 1,
                $"{d.Root.TrimEnd('\\')} ({d.Label}) · {T("可用", "Free")} {SpaceLabels.Size(d.FreeBytes)}" + (d.IsSameDriveAsSource ? T(" · 同盘", " · Same drive") : ""),
                $"{d.Root.TrimEnd('\\')} · {SpaceLabels.Size(d.FreeBytes)}")).ToArray(),
            SelectedValue = 1
        };

        var targetBox = new TextBox
        {
            Text = suggestedTarget,
            PlaceholderText = T("输入目标文件夹完整路径", "Enter target folder path"),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12
        };
        var browseBtn = new Button
        {
            Content = T("浏览…", "Browse…"),
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        var targetRow = new Grid { ColumnSpacing = 6 };
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(targetBox, 0);
        Grid.SetColumn(browseBtn, 1);
        targetRow.Children.Add(targetBox);
        targetRow.Children.Add(browseBtn);

        var targetCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = cardBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = T("选择目标盘与落盘位置", "Target NTFS drive & folder"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = secondaryBrush },
                    driveDropDown,
                    targetRow
                }
            }
        };
        stage1.Children.Add(targetCard);

        // Live inspection status card
        var inspectSpinner = new ProgressRing { Width = 16, Height = 16, IsActive = true };
        var inspectTitle = new TextBlock { Text = T("正在核验体积、剩余空间与文件占用…", "Checking size, free space, and file locks…"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var inspectHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { inspectSpinner, inspectTitle } };
        var inspectDetails = new TextBlock { FontSize = 12, Foreground = secondaryBrush, TextWrapping = TextWrapping.Wrap };
        var warningBox = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = dangerBg,
            Padding = new Thickness(10, 8, 10, 8),
            Visibility = Visibility.Collapsed
        };
        var warningText = new TextBlock { FontSize = 12, Foreground = dangerBrush, TextWrapping = TextWrapping.Wrap };
        warningBox.Child = warningText;

        var lockActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
        var openLocksmithBtn = new Button { Content = T("打开占用解锁", "Open File Unlocker"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
        var recheckBtn = new Button { Content = T("重新检测", "Recheck"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
        lockActions.Children.Add(openLocksmithBtn);
        lockActions.Children.Add(recheckBtn);

        var inspectCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = cardBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Child = new StackPanel { Spacing = 6, Children = { inspectHeader, inspectDetails, warningBox, lockActions } }
        };
        stage1.Children.Add(inspectCard);

        // --- Stage 2 UI (Progress) ---
        var stage2 = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        var progressStageText = new TextBlock { Text = T("正在准备搬家…", "Preparing migration…"), FontSize = 13.5, FontWeight = FontWeights.SemiBold };
        var progressBar = new ProgressBar { IsIndeterminate = true, Minimum = 0, Maximum = 100 };
        var progressStatsText = new TextBlock { FontSize = 12, Foreground = secondaryBrush };
        var progressFileText = new TextBlock { FontSize = 11.5, FontFamily = new FontFamily("Consolas"), Foreground = secondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis };
        stage2.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = cardBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Child = new StackPanel { Spacing = 8, Children = { progressStageText, progressBar, progressStatsText, progressFileText } }
        });
        stage2.Children.Add(new TextBlock
        {
            Text = T("跨盘复制完成后会逐文件校验 SHA-256 哈希，校验无误才会在原位切换联接；切换前随时可安全取消。",
                "Every file is SHA-256 verified before switching the junction. You can cancel safely before the switch step."),
            FontSize = 11.5,
            Foreground = secondaryBrush,
            TextWrapping = TextWrapping.Wrap
        });

        // --- Stage 3 UI (Receipt) ---
        var stage3 = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        var receiptIcon = new FontIcon { Glyph = "\uE73E", FontSize = 20, Foreground = successBrush };
        var receiptTitle = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var receiptBody = new TextBlock { FontSize = 12.5, Foreground = secondaryBrush, TextWrapping = TextWrapping.Wrap };
        var receiptWarnings = new TextBlock { FontSize = 12, Foreground = dangerBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var openTargetBtn = new Button { Content = T("定位目标文件夹", "Reveal target folder"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"], Visibility = Visibility.Collapsed };
        var rescanBtn = new Button { Content = T("重新扫描更新空间", "Rescan to refresh usage"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"], Visibility = Visibility.Collapsed };
        var receiptActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { openTargetBtn, rescanBtn } };
        stage3.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = cardBg,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { receiptIcon, receiptTitle } },
                    receiptBody,
                    receiptWarnings,
                    receiptActions
                }
            }
        });

        var rootBody = new StackPanel { Spacing = 8 };
        rootBody.Children.Add(stage1);
        rootBody.Children.Add(stage2);
        rootBody.Children.Add(stage3);

        // Dialog buttons & state
        FolderMigrationPlan? latestPlan = null;
        string? inspectedTargetPath = null;
        CancellationTokenSource? inspectCts = null;
        CancellationTokenSource? debounceCts = null;
        MigrationJob? migration = null;
        bool wizardClosed = false;
        bool running = false;
        bool finished = false;
        bool rescanAfterClose = false;
        FolderMigrationResult? finalResult = null;

        var primaryBtn = new Button
        {
            Content = T("开始无损搬家", "Start lossless migration"),
            Style = (Style)Application.Current.Resources["WorkspacePrimaryActionStyle"],
            IsEnabled = false
        };
        var cancelBtn = new Button
        {
            Content = T("取消", "Cancel"),
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"]
        };

        async Task RunInspectAsync()
        {
            inspectCts?.Cancel();
            inspectCts?.Dispose();
            inspectCts = new CancellationTokenSource();
            var ct = inspectCts.Token;

            latestPlan = null;
            primaryBtn.IsEnabled = false;
            inspectSpinner.IsActive = true;
            inspectSpinner.Visibility = Visibility.Visible;
            inspectTitle.Text = T("正在核验体积、剩余空间与文件占用…", "Checking size, free space, and file locks…");
            inspectDetails.Text = "";
            warningBox.Visibility = Visibility.Collapsed;
            lockActions.Visibility = Visibility.Collapsed;

            var targetText = targetBox.Text.Trim();
            inspectedTargetPath = null;
            try
            {
                var plan = await MigrationEngine.InspectAsync(sourcePath, targetText, ct);
                if (ct.IsCancellationRequested) return;
                latestPlan = plan;
                inspectedTargetPath = targetText;
                inspectSpinner.IsActive = false;
                inspectSpinner.Visibility = Visibility.Collapsed;

                inspectDetails.Text = T(
                    $"共 {plan.FileCount:N0} 个文件 · {plan.DirectoryCount:N0} 个子目录 · 总计 {SpaceLabels.Size(plan.TotalBytes)} · 目标盘剩余 {SpaceLabels.Size(plan.TargetFreeBytes)}",
                    $"{plan.FileCount:N0} files · {plan.DirectoryCount:N0} folders · Total {SpaceLabels.Size(plan.TotalBytes)} · Target free {SpaceLabels.Size(plan.TargetFreeBytes)}");

                if (plan.CanExecute)
                {
                    inspectTitle.Text = T("预检通过，未检测到占用进程，可安全搬家", "Ready to migrate · No file locks detected");
                    inspectTitle.Foreground = successBrush;
                    if (plan.Warnings.Length > 0)
                    {
                        warningText.Text = string.Join("\n", plan.Warnings.Take(5));
                        warningBox.Visibility = Visibility.Visible;
                    }
                    primaryBtn.IsEnabled = true;
                }
                else
                {
                    inspectTitle.Text = T("暂不满足安全搬家条件", "Pre-flight check blocked migration");
                    inspectTitle.Foreground = dangerBrush;
                    var lines = new List<string>(plan.Warnings);
                    if (plan.Locks.Length > 0)
                    {
                        foreach (var l in plan.Locks.Take(4))
                            lines.Add($"• {l.Name} (PID {l.ProcessId})");
                        lockActions.Visibility = Visibility.Visible;
                    }
                    warningText.Text = string.Join("\n", lines);
                    warningBox.Visibility = Visibility.Visible;
                    primaryBtn.IsEnabled = false;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) return;
                inspectSpinner.IsActive = false;
                inspectSpinner.Visibility = Visibility.Collapsed;
                inspectTitle.Text = T("预检未通过", "Pre-flight check failed");
                inspectTitle.Foreground = dangerBrush;
                warningText.Text = ex.Message;
                warningBox.Visibility = Visibility.Visible;
                primaryBtn.IsEnabled = false;
            }
        }

        driveDropDown.SelectionCommitted += (_, _) =>
        {
            var idx = driveDropDown.SelectedValue - 1;
            if (idx >= 0 && idx < drives.Length)
            {
                targetBox.Text = FolderMigrationPolicy.SuggestTargetPath(sourcePath, drives[idx].Root);
                _ = RunInspectAsync();
            }
        };

        browseBtn.Click += async (_, _) =>
        {
            var picked = (await FileInputSources.PickFolderAsync()).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(picked)) return;
            var leaf = Path.GetFileName(FolderMigrationPolicy.Normalize(sourcePath));
            targetBox.Text = Path.Combine(picked, string.IsNullOrWhiteSpace(leaf) ? "MigratedFolder" : leaf);
            await RunInspectAsync();
        };

        targetBox.TextChanged += async (_, _) =>
        {
            if (running || finished) return;
            var current = targetBox.Text.Trim();
            if (!string.Equals(current, inspectedTargetPath, StringComparison.OrdinalIgnoreCase))
            {
                latestPlan = null;
                primaryBtn.IsEnabled = false;
            }
            debounceCts?.Cancel();
            debounceCts?.Dispose();
            debounceCts = new CancellationTokenSource();
            var ct = debounceCts.Token;
            try
            {
                await Task.Delay(350, ct);
                if (!ct.IsCancellationRequested && !running && !finished)
                    await RunInspectAsync();
            }
            catch (OperationCanceledException) { }
        };

        recheckBtn.Click += (_, _) => _ = RunInspectAsync();

        openLocksmithBtn.Click += (_, _) =>
        {
            var win = new Features.Locksmith.LocksmithWindow([sourcePath], App.FileLockService, forMigration: true);
            openLocksmithBtn.IsEnabled = false;
            win.Closed += async (_, _) =>
            {
                if (wizardClosed || running || finished) return;
                openLocksmithBtn.IsEnabled = true;
                await RunInspectAsync();
            };
            win.Activate();
        };

        var dialogBody = new Grid { RowSpacing = 12, MinWidth = 460, MaxWidth = 560 };
        dialogBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        dialogBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scroller = new ScrollViewer
        {
            Content = rootBody,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            MaxHeight = 440
        };
        Grid.SetRow(scroller, 0);
        dialogBody.Children.Add(scroller);

        var footerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        footerRow.Children.Add(cancelBtn);
        footerRow.Children.Add(primaryBtn);
        Grid.SetRow(footerRow, 1);
        dialogBody.Children.Add(footerRow);

        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            XamlRoot = XamlRoot,
            RequestedTheme = theme,
            Background = ResizableDialogShell.ResolveBrush(theme, "WorkspaceDialogBrush"),
            BorderBrush = borderBrush,
            CornerRadius = new CornerRadius(14),
            Title = T("文件夹无损搬家（NTFS 联接）", "Lossless folder migration (NTFS Junction)"),
            Content = dialogBody
        };
        dialog.Closing += (_, args) => { if (running) args.Cancel = true; };
        ResizableDialogShell.Attach(dialog, dialogBody, minWidth: 460, minHeight: 340, dragHeaderHeight: 56);

        openTargetBtn.Click += (_, _) =>
        {
            if (finalResult?.Record?.TargetPath is { } tp)
                new Infrastructure.Windows.WindowsFileInteraction().Reveal(new Core.Features.Search.SearchFile(tp, true, null, null));
        };
        rescanBtn.Click += (_, _) =>
        {
            rescanAfterClose = true;
            dialog.Hide();
        };

        cancelBtn.Click += (_, _) =>
        {
            if (running)
            {
                migration?.Cancel();
                cancelBtn.IsEnabled = false;
                cancelBtn.Content = T("正在取消…", "Cancelling…");
                return;
            }
            inspectCts?.Cancel();
            dialog.Hide();
        };

        primaryBtn.Click += async (_, _) =>
        {
            if (finished)
            {
                dialog.Hide();
                return;
            }
            if (running || latestPlan is not { CanExecute: true }) return;

            var targetPath = targetBox.Text.Trim();
            running = true;
            stage1.Visibility = Visibility.Collapsed;
            stage2.Visibility = Visibility.Visible;
            primaryBtn.Visibility = Visibility.Collapsed;
            cancelBtn.Content = T("取消搬家", "Cancel migration");

            progressStageText.Text = T("等待其他文件任务完成…", "Waiting for other file operations…");
            migration = new MigrationJob(App.Jobs, T("文件夹搬家", "Folder migration"), progressStageText.Text);
            var progress = new Progress<FolderMigrationProgress>(p =>
            {
                progressStageText.Text = p.Stage switch
                {
                    FolderMigrationStage.Scanning => T("1/4 正在扫描源目录…", "1/4 Scanning source folder…"),
                    FolderMigrationStage.Copying => T("2/4 正在跨盘复制文件…", "2/4 Copying files across volumes…"),
                    FolderMigrationStage.Verifying => T("3/4 正在逐文件 SHA-256 完整性校验…", "3/4 Verifying SHA-256 checksums…"),
                    FolderMigrationStage.Switching => T("4/4 正在原子切换为 NTFS 目录联接…", "4/4 Switching to NTFS junction…"),
                    FolderMigrationStage.CleaningBackup => T("正在清理原位暂存目录…", "Cleaning temporary backup…"),
                    _ => T("正在处理…", "Working…")
                };

                migration.Report(progressStageText.Text, p);
                if (p.Stage is FolderMigrationStage.Switching or FolderMigrationStage.CleaningBackup)
                {
                    cancelBtn.IsEnabled = false;
                    progressBar.IsIndeterminate = true;
                }
                else if (p.TotalBytes > 0)
                {
                    progressBar.IsIndeterminate = false;
                    progressBar.Value = Math.Clamp(100.0 * p.CompletedBytes / p.TotalBytes, 0, 100);
                }
                else if (p.TotalFiles > 0)
                {
                    progressBar.IsIndeterminate = false;
                    progressBar.Value = Math.Clamp(100.0 * p.CompletedFiles / p.TotalFiles, 0, 100);
                }

                progressStatsText.Text = p.TotalFiles > 0
                    ? T($"已处理 {p.CompletedFiles:N0} / {p.TotalFiles:N0} 个文件 · {SpaceLabels.Size(p.CompletedBytes)} / {SpaceLabels.Size(p.TotalBytes)}",
                        $"{p.CompletedFiles:N0} / {p.TotalFiles:N0} files · {SpaceLabels.Size(p.CompletedBytes)} / {SpaceLabels.Size(p.TotalBytes)}")
                    : "";
                progressFileText.Text = p.CurrentPath;
            });

            var result = await migration.RunAsync(token => MigrationEngine.MigrateAsync(sourcePath, targetPath, progress, token),
                T("搬家已取消。", "Migration cancelled."));
            finalResult = result;
            running = false;
            finished = true;

            stage2.Visibility = Visibility.Collapsed;
            stage3.Visibility = Visibility.Visible;
            cancelBtn.Visibility = Visibility.Collapsed;
            primaryBtn.Visibility = Visibility.Visible;
            primaryBtn.IsEnabled = true;
            primaryBtn.Content = T("完成", "Done");

            if (result.Succeeded)
            {
                receiptIcon.Glyph = "\uE73E";
                receiptIcon.Foreground = successBrush;
                receiptTitle.Text = T("无损搬家已完成", "Lossless migration complete");
                receiptBody.Text = result.Message + "\n" +
                    T($"原位联接：{sourcePath}\n真实存储：{targetPath}", $"Junction: {sourcePath}\nTarget: {targetPath}");
                openTargetBtn.Visibility = Visibility.Visible;
                rescanBtn.Visibility = Visibility.Visible;
                RefreshMigrationsBadge();
                model.ShowMessage(result.Message);
            }
            else
            {
                receiptIcon.Glyph = "\uE783";
                receiptIcon.Foreground = dangerBrush;
                receiptTitle.Text = result.RolledBack ? T("已安全中止并完整回滚", "Safely stopped and rolled back") : T("搬家未能完成", "Migration failed");
                receiptBody.Text = result.Message;
            }

            if (result.Warnings is { Length: > 0 })
            {
                receiptWarnings.Text = string.Join("\n", result.Warnings);
                receiptWarnings.Visibility = Visibility.Visible;
            }
        };

        showingDialog = true;
        try
        {
            _ = RunInspectAsync();
            await dialog.ShowAsync();
        }
        finally
        {
            debounceCts?.Cancel();
            debounceCts?.Dispose();
            inspectCts?.Cancel();
            inspectCts?.Dispose();
            wizardClosed = true;
            showingDialog = false;
            RefreshMigrationsBadge();
        }
        if (rescanAfterClose && !model.IsBusy)
            await ScanFromInputAsync();
    }

    private async Task ShowMigrationLedgerAsync()
    {
        if (showingDialog || XamlRoot is null) return;
        var theme = ActualTheme;
        var cardBg = ResizableDialogShell.ResolveBrush(theme, "WorkspaceCardBrush");
        var borderBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceBorderBrush");
        var secondaryBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceSecondaryBrush");
        var successBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceSuccessBrush");
        var dangerBrush = ResizableDialogShell.ResolveBrush(theme, "SystemFillColorCriticalBrush");

        var listHost = new StackPanel { Spacing = 8 };
        var statusBanner = new TextBlock { FontSize = 12, Foreground = secondaryBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var bodyStack = new StackPanel { Spacing = 10, Children = { statusBanner, listHost } };
        var scroller = new ScrollViewer
        {
            Content = bodyStack,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled
        };

        bool restoring = false;
        Button? ledgerClose = null;
        void Populate()
        {
            listHost.Children.Clear();
            var records = MigrationEngine.LoadRecords();
            RefreshMigrationsBadge();
            if (records.Count == 0)
            {
                listHost.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = cardBg,
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(16, 22, 16, 22),
                    Child = new TextBlock
                    {
                        Text = T("暂无已迁移目录记录。\n在空间分析中选中任意非系统大文件夹，点击「无损搬家到其他盘」即可将它无损搬移并记录于此。",
                            "No migrated folders yet.\nSelect any non-system folder in Space Analysis and click 'Migrate folder losslessly'."),
                        FontSize = 12.5,
                        Foreground = secondaryBrush,
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
                return;
            }

            foreach (var rec in records)
            {
                var health = FolderMigrationEngine.CheckHealth(rec);
                var (healthText, healthBrush) = health switch
                {
                    FolderMigrationHealth.Healthy => (T("联接正常", "Healthy junction"), successBrush),
                    FolderMigrationHealth.SourceMissing => (T("原位联接缺失", "Junction missing"), dangerBrush),
                    FolderMigrationHealth.LinkBroken => (T("联接指向异常", "Junction broken"), dangerBrush),
                    FolderMigrationHealth.LinkReplaced => (T("原位被普通目录占用", "Replaced by folder"), dangerBrush),
                    _ => (T("目标目录缺失", "Target missing"), dangerBrush)
                };

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
                if (Directory.Exists(rec.TargetPath))
                {
                    var openTarget = new Button { Content = T("定位目标", "Reveal target"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
                    openTarget.Click += (_, _) => new Infrastructure.Windows.WindowsFileInteraction().Reveal(new Core.Features.Search.SearchFile(rec.TargetPath, true, null, null));
                    actions.Children.Add(openTarget);
                }

                if (health is FolderMigrationHealth.SourceMissing or FolderMigrationHealth.LinkBroken)
                {
                    var repairBtn = new Button { Content = T("修复联接", "Repair junction"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
                    repairBtn.Click += (_, _) =>
                    {
                        var res = MigrationEngine.RepairJunction(rec);
                        statusBanner.Text = res.Message;
                        statusBanner.Foreground = res.Succeeded ? successBrush : dangerBrush;
                        statusBanner.Visibility = Visibility.Visible;
                        Populate();
                    };
                    actions.Children.Add(repairBtn);
                }

                StackPanel? inlineConfirmBox = null;
                StackPanel? inlineProgressBox = null;

                if (health == FolderMigrationHealth.Healthy)
                {
                    var restoreBtn = new Button { Content = T("一键迁回原盘", "Restore to original drive"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
                    var confirmRestoreBtn = new Button { Content = T("确认无损迁回", "Confirm restore"), Style = (Style)Application.Current.Resources["WorkspacePrimaryActionStyle"] };
                    var cancelConfirmBtn = new Button { Content = T("取消", "Cancel"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
                    inlineConfirmBox = new StackPanel
                    {
                        Spacing = 6,
                        Visibility = Visibility.Collapsed,
                        Margin = new Thickness(0, 6, 0, 0),
                        Children =
                        {
                            new TextBlock
                            {
                                Text = T("确认将全部文件逐一校验 SHA-256 后迁回原盘并移除目录联接？迁回期间请先关闭占用此目录的程序。",
                                    "Copy all files back with SHA-256 verification and remove the junction? Close any apps using this folder first."),
                                FontSize = 11.5,
                                Foreground = secondaryBrush,
                                TextWrapping = TextWrapping.Wrap
                            },
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { confirmRestoreBtn, cancelConfirmBtn } }
                        }
                    };

                    var restoreBar = new ProgressBar { IsIndeterminate = true, Minimum = 0, Maximum = 100 };
                    var restoreStatus = new TextBlock { FontSize = 11.5, Foreground = secondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis };
                    var cancelRestoreBtn = new Button { Content = T("取消迁回", "Cancel restore"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
                    inlineProgressBox = new StackPanel
                    {
                        Spacing = 6,
                        Visibility = Visibility.Collapsed,
                        Margin = new Thickness(0, 6, 0, 0),
                        Children = { restoreStatus, restoreBar, cancelRestoreBtn }
                    };

                    restoreBtn.Click += (_, _) =>
                    {
                        inlineConfirmBox.Visibility = inlineConfirmBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                    };
                    cancelConfirmBtn.Click += (_, _) => inlineConfirmBox.Visibility = Visibility.Collapsed;

                    confirmRestoreBtn.Click += async (_, _) =>
                    {
                        if (restoring) return;
                        restoring = true;
                        if (ledgerClose != null) ledgerClose.IsEnabled = false;
                        foreach (var card in listHost.Children.OfType<Border>())
                            if (card.Child != inlineProgressBox.Parent) card.Visibility = Visibility.Collapsed;
                        inlineConfirmBox.Visibility = Visibility.Collapsed;
                        inlineProgressBox.Visibility = Visibility.Visible;
                        actions.IsHitTestVisible = false;
                        restoreBtn.IsEnabled = false;

                        restoreStatus.Text = T("等待其他文件任务完成…", "Waiting for other file operations…");
                        var restore = new MigrationJob(App.Jobs, T("迁回原盘", "Restore folder"), restoreStatus.Text);
                        cancelRestoreBtn.Click += (_, _) =>
                        {
                            restore.Cancel();
                            cancelRestoreBtn.IsEnabled = false;
                            cancelRestoreBtn.Content = T("正在取消…", "Cancelling…");
                        };

                        var progress = new Progress<FolderMigrationProgress>(p =>
                        {
                            restoreStatus.Text = p.Stage switch
                            {
                                FolderMigrationStage.Scanning => T("正在扫描目标目录…", "Scanning target folder…"),
                                FolderMigrationStage.CheckingLocks => T("正在检查文件占用…", "Checking file locks…"),
                                FolderMigrationStage.Restoring => T($"正在复制回原盘 {p.CompletedFiles:N0}/{p.TotalFiles:N0}…", $"Copying back {p.CompletedFiles:N0}/{p.TotalFiles:N0}…"),
                                FolderMigrationStage.Verifying => T($"正在 SHA-256 校验 {p.CompletedFiles:N0}/{p.TotalFiles:N0}…", $"Verifying SHA-256 {p.CompletedFiles:N0}/{p.TotalFiles:N0}…"),
                                FolderMigrationStage.Switching => T("正在原子切换回原目录…", "Switching back to original folder…"),
                                _ => T("正在迁回…", "Restoring…")
                            };
                            restore.Report(restoreStatus.Text, p);
                            if (p.Stage == FolderMigrationStage.Switching)
                            {
                                cancelRestoreBtn.IsEnabled = false;
                                restoreBar.IsIndeterminate = true;
                            }
                            else if (p.TotalBytes > 0)
                            {
                                restoreBar.IsIndeterminate = false;
                                restoreBar.Value = Math.Clamp(100.0 * p.CompletedBytes / p.TotalBytes, 0, 100);
                            }
                        });

                        var res = await restore.RunAsync(token => MigrationEngine.RestoreAsync(rec, progress, token),
                            T("迁回已取消。", "Restore cancelled."));
                        restoring = false;
                        if (ledgerClose != null) ledgerClose.IsEnabled = true;
                        statusBanner.Text = res.Message;
                        statusBanner.Foreground = res.Succeeded ? successBrush : dangerBrush;
                        statusBanner.Visibility = Visibility.Visible;
                        if (res.Succeeded) model.ShowMessage(res.Message);
                        Populate();
                    };
                    actions.Children.Add(restoreBtn);
                }
                else
                {
                    var removeBtn = new Button { Content = T("移除记录", "Remove entry"), Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"] };
                    removeBtn.Click += (_, _) =>
                    {
                        MigrationEngine.RemoveRecord(rec.Id);
                        Populate();
                    };
                    actions.Children.Add(removeBtn);
                }

                var headerGrid = new Grid();
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var nameText = new TextBlock
                {
                    Text = $"{Path.GetFileName(rec.SourcePath)}  ·  {SpaceLabels.Size(rec.TotalBytes)} ({rec.FileCount:N0} {T("个文件", "files")})",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var badgeText = new TextBlock { Text = healthText, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = healthBrush, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(nameText, 0);
                Grid.SetColumn(badgeText, 1);
                headerGrid.Children.Add(nameText);
                headerGrid.Children.Add(badgeText);

                var cardStack = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        headerGrid,
                        new TextBlock { Text = T("原位联接：", "Junction: ") + rec.SourcePath, FontSize = 11.5, FontFamily = new FontFamily("Consolas"), Foreground = secondaryBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                        new TextBlock { Text = T("真实目标：", "Target: ") + rec.TargetPath, FontSize = 11.5, FontFamily = new FontFamily("Consolas"), Foreground = secondaryBrush, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                        new TextBlock { Text = T("迁移时间：", "Migrated: ") + rec.MigratedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), FontSize = 11, Foreground = secondaryBrush },
                        actions
                    }
                };
                if (inlineConfirmBox is not null) cardStack.Children.Add(inlineConfirmBox);
                if (inlineProgressBox is not null) cardStack.Children.Add(inlineProgressBox);

                listHost.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Background = cardBg,
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 10, 12, 10),
                    Child = cardStack
                });
            }
        }

        Populate();

        showingDialog = true;
        try
        {
            await BentoDialog.ShowDetailsAsync(
                this,
                title: T("已迁移目录账本", "Migrated folders ledger"),
                subtitle: T("查看所有已通过 NTFS 联接无损搬家的文件夹，随时核验健康状态或一键迁回原盘。",
                    "Inspect folders migrated via NTFS junctions, verify link health, or restore them back to the original drive."),
                entries: null,
                glyph: "\uE8DE",
                customBody: scroller,
                closeText: T("关闭", "Close"),
                configure: (dialog, close) =>
                {
                    ledgerClose = close;
                    dialog.Closing += (_, args) => { if (restoring) args.Cancel = true; };
                });
        }
        finally
        {
            showingDialog = false;
            RefreshMigrationsBadge();
        }
    }
}
