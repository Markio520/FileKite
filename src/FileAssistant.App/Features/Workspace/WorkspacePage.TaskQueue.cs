using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Resources;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Workspace;

public sealed partial class WorkspacePage
{
    private void OutputsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Outputs.TotalCount))
        {
            var next = Outputs.TotalCount;
            if (!suspended && next > lastOutputsCount)
            {
                WorkspaceMotion.PlayPopBounce(LeftOutputsBadge, 1.24f);
                WorkspaceMotion.PlayPopBounce(TopOutputsBadge, 1.24f);
            }
            lastOutputsCount = next;
        }
    }

    private void JobsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (suspended) return;
        if (e.PropertyName == nameof(Jobs.HasRunningJobs))
        {
            var running = Jobs.HasRunningJobs;
            if (wasRunningJobs && !running)
            {
                ShowTaskDoneCheckmark();
            }
            else
            {
                if (running) { isShowingTaskDone = false; taskDoneResetTimer.Stop(); }
                UpdateTaskTriggerVisuals();
            }
            wasRunningJobs = running;
        }
        else if (e.PropertyName == nameof(Jobs.CompactLabel))
        {
            UpdateTaskTriggerVisuals();
        }
    }

    private void ShowTaskDoneCheckmark()
    {
        isShowingTaskDone = true;
        UpdateTaskTriggerVisuals();
        WorkspaceMotion.PlayPopBounce(LeftTasksIdleIcon, 1.28f);
        WorkspaceMotion.PlayPopBounce(TopTasksIdleIcon, 1.28f);
        taskDoneResetTimer.Stop();
        taskDoneResetTimer.Start();
    }

    private void ResetTaskIdleIcons()
    {
        isShowingTaskDone = false;
        UpdateTaskTriggerVisuals();
    }

    private void UpdateTaskTriggerVisuals()
    {
        if (LeftTasksButton is null || TopTasksButton is null) return;

        if (Jobs.HasRunningJobs)
        {
            var softAccent = WorkspaceMaterials.ThemeBrush(ActualTheme, "WorkspaceAccentSoftBrush");
            LeftTasksButton.Background = TopTasksButton.Background = softAccent;
            LeftTasksButton.Foreground = WorkspaceMaterials.ThemeBrush(ActualTheme, "WorkspaceTextBrush");
            LeftTasksLabel.ClearValue(TextBlock.ForegroundProperty);
            LeftTasksLabel.FontWeight = FontWeights.SemiBold;
            WorkspaceLocalization.SetText(LeftTasksLabel, Jobs.CompactLabel);
            LeftTasksBadge.Opacity = TopTasksBadge.Opacity = 1;
            return;
        }

        if (isShowingTaskDone)
        {
            var interrupted = Jobs.HasInterruptedInRun;
            var successBrush = WorkspaceMaterials.ThemeBrush(ActualTheme, interrupted ? "WorkspaceTextBrush" : "WorkspaceSuccessBrush");
            var softSuccess = WorkspaceMaterials.ThemeBrush(ActualTheme, interrupted ? "WorkspaceSubtleBrush" : "OpSuccessSoftBrush");
            LeftTasksButton.Background = TopTasksButton.Background = softSuccess;
            LeftTasksButton.ClearValue(Control.ForegroundProperty);
            LeftTasksIdleIcon.Glyph = TopTasksIdleIcon.Glyph = interrupted ? "\uE7BA" : "\uE73E";
            LeftTasksIdleIcon.Foreground = TopTasksIdleIcon.Foreground = successBrush;
            LeftTasksLabel.Foreground = successBrush;
            LeftTasksLabel.FontWeight = FontWeights.SemiBold;
            WorkspaceLocalization.SetText(LeftTasksLabel, interrupted ? "任务需核对" : "全部已完成");
            LeftTasksBadge.Opacity = TopTasksBadge.Opacity = 0;
            return;
        }

        LeftTasksIdleIcon.Glyph = TopTasksIdleIcon.Glyph = "\uE9D5";
        LeftTasksIdleIcon.ClearValue(IconElement.ForegroundProperty);
        TopTasksIdleIcon.ClearValue(IconElement.ForegroundProperty);
        LeftTasksLabel.ClearValue(TextBlock.ForegroundProperty);
        WorkspaceLocalization.SetText(LeftTasksLabel, Jobs.CompactLabel);
        LeftTasksBadge.Opacity = TopTasksBadge.Opacity = 1;

        if (ViewModel.IsQueueExpanded)
        {
            LeftTasksButton.Background = WorkspaceMaterials.ThemeBrush(ActualTheme, "WorkspaceNavigationSelectedBrush");
            LeftTasksButton.Foreground = WorkspaceMaterials.ThemeBrush(ActualTheme, "WorkspaceNavigationTextBrush");
            LeftTasksLabel.FontWeight = FontWeights.SemiBold;
            TopTasksButton.Background = WorkspaceMaterials.ThemeBrush(ActualTheme, "WorkspaceSubtleBrush");
        }
        else
        {
            LeftTasksButton.ClearValue(Control.BackgroundProperty);
            LeftTasksButton.ClearValue(Control.ForegroundProperty);
            LeftTasksLabel.FontWeight = FontWeights.Normal;
            TopTasksButton.ClearValue(Control.BackgroundProperty);
        }
    }

    private void Input_SearchRequested(object? sender, EventArgs e) => NavigateTo("search");

    public async Task OpenSettingsAsync(bool selectEngines = false, string? initialPage = null)
    {
        if (settingsDialog is null) await App.RetireTrayBeforeSettingsAsync();
        if (settingsDialog is not null)
        {
            if (initialPage is not null || selectEngines) settingsDialog.SelectCategory(initialPage ?? "engines");
            return;
        }
        ViewModel.IsQueueExpanded = false;
        TaskCenterDialog.HideActive();
        settingsDialog = new SettingsDialog(this, selectEngines, initialPage);
        try { await settingsDialog.ShowAsync(); }
        finally
        {
            settingsDialog = null;
            App.RetireTrayAfterSettings();
        }
    }

    private async void Input_FilesForCopyRequested(object? sender, FileInputTransferEventArgs e)
    {
        var report = await FileCollectionDialogs.ImportAsync(CopyViewModel, e.Bundle, this);
        if (report is not null) NavigateTo("organize");
    }

    private async void Input_FilesForConversionRequested(object? sender, FileInputTransferEventArgs e)
    {
        var report = await FileCollectionDialogs.ImportAsync(App.Conversion.Input, e.Bundle, this);
        if (report is not null) NavigateTo("convert");
    }

    private async void Input_FilesForNamingRequested(object? sender, FileInputTransferEventArgs e)
    {
        var report = await FileCollectionDialogs.ImportAsync(App.Naming.Input, e.Bundle, this);
        if (report is not null)
        {
            if (!App.Naming.IsExecuting) App.Naming.ModeValue = 0;
            NavigateTo("naming");
        }
    }

    private async void TaskQueue_Click(object sender, RoutedEventArgs e)
    {
        taskHoverOpenTimer.Stop();
        taskHoverCloseTimer.Stop();
        isPointerOverTaskTrigger = false;
        isPointerOverTaskFlyout = false;
        ViewModel.IsQueueExpanded = false;
        TaskQueueFlyout.Hide();
        await TaskCenterDialog.ShowAsync(this, ViewModel);
    }

    private bool HasNestedFlyoutOpenAboveTaskQueue()
    {
        if (XamlRoot is null) return false;
        var openLightDismiss = VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)
            .Count(p => p.IsOpen && p.IsLightDismissEnabled);
        return openLightDismiss > 1;
    }

    private void QueueStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceViewModel.IsQueueExpanded))
        {
            UpdateTaskTriggerVisuals();
            UpdateTaskQueue();
        }
        if (e.PropertyName == nameof(WorkspaceViewModel.TotalReferenceCount))
        {
            var next = ViewModel.TotalReferenceCount;
            if (!suspended && next > lastStagingCount)
            {
                WorkspaceMotion.PlayPopBounce(LeftWorkspaceBadge, 1.24f);
                WorkspaceMotion.PlayPopBounce(TopWorkspaceBadge, 1.24f);
            }
            lastStagingCount = next;
        }
    }

    private void UpdateTaskQueue()
    {
        if (!IsLoaded) return;
        if (!ViewModel.IsQueueExpanded) { TaskQueueFlyout.Hide(); return; }
        UpdateQueueLayout();
        var topMode = Appearance.Navigation == NavigationPlacement.Top;
        var target = topMode ? TopTasksButton : LeftTasksButton;
        var options = new FlyoutShowOptions
        {
            Placement = topMode ? FlyoutPlacementMode.BottomEdgeAlignedRight : FlyoutPlacementMode.RightEdgeAlignedBottom,
            ShowMode = FlyoutShowMode.Transient
        };
        TaskQueueFlyout.ShowAt(target, options);
    }

    private void UpdateQueueLayout()
    {
        if (TaskQueuePanel is null) return;
        TaskQueuePanel.RequestedTheme = ActualTheme;
        TaskQueueScroll.Width = Math.Clamp(ActualWidth - 72, 300, 376);
        TaskQueueScroll.MaxHeight = Math.Max(140, ActualHeight - 96);
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, ActualTheme));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 392d));
        TaskQueueFlyout.FlyoutPresenterStyle = style;
    }

    private void TaskQueueFlyout_Closed(object? sender, object e) => ViewModel.IsQueueExpanded = false;
}
