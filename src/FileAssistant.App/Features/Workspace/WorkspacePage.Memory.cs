using System.Diagnostics;
using FileAssistant.App.Bootstrap;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using static FileAssistant.App.Features.Settings.InterfaceText;

namespace FileAssistant.App.Features.Workspace;

public sealed partial class WorkspacePage
{
    private void TitleMemoryRelease_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;
        var menu = new MenuFlyout
        {
            Placement = FlyoutPlacementMode.Bottom,
            MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["ActionDropDownPresenterStyle"]
        };
        void Add(string label, Func<Task> execute, string? unavailable = null)
        {
            var item = new MenuFlyoutItem
            {
                Text = label,
                IsEnabled = unavailable == null,
                Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"]
            };
            if (unavailable != null) ToolTipService.SetToolTip(item, unavailable);
            item.Click += async (_, _) =>
            {
                try { await execute(); }
                catch (OperationCanceledException) when (App.Stopping.IsCancellationRequested) { }
                catch (Exception error) { MemoryError(label, error); }
            };
            menu.Items.Add(item);
        }
        var busy = Get("请等待当前操作完成", "Wait for the current operation to finish");
        var empty = Get("暂无结果", "No results yet");
        Add(Get("安全释放内存", "Free memory safely"), ReleaseWorkspaceMemoryAsync, releasingMemory ? busy : null);
        Add(Get("深度释放内存", "Deep memory cleanup"), () => ReleaseMemoryAsync(true), releasingMemory ? busy : null);
        Add(Get("清理预览缓存", "Clear preview cache"), async () =>
        {
            await SettingsOperations.ClearPreviewAsync();
            Preview.FileThumbnail.ReleaseIdleCache();
            duplicatePanel?.ReleaseIdleCache();
            MemoryFeedback(Get("预览缓存已清理", "Preview cache cleared"));
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(Get("结束空间分析", "End space analysis"), EndSpaceAnalysisAsync, App.LoadedSpace switch
        {
            { IsBusy: true } => busy,
            { Pending.Count: > 0 } => Get("请先处理或移出待处理清单中的项目", "Resolve or remove pending items first"),
            { CanEndAnalysis: true } => null,
            _ => empty
        });
        Add(Get("清空查重结果", "Clear duplicate results"), ClearDuplicateResultsAsync, duplicatePanel switch
        {
            { IsProcessing: true } => busy,
            { HasAnalysisResults: true } => null,
            _ => empty
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(Get("查看资源占用", "View resource usage"), ShowResourceUsageAsync);
        menu.ShowAt(TitleMemoryReleaseButton);
    }

    internal Task ReleaseWorkspaceMemoryAsync() => ReleaseMemoryAsync(false);

    private async Task ReleaseMemoryAsync(bool deep)
    {
        if (releasingMemory) return;
        releasingMemory = true;
        try
        {
            if (!suspended) WorkspaceMotion.PlayPopBounce(TitleMemoryReleaseIcon, 1.24f);
            double? before = MemoryReclaimer.GetPrivateWorkingSetBytes() / 1048576d;
            await ((App)Application.Current).ReleaseUnusedMemoryAsync(deep);
            if (suspended || !IsLoaded) return;
            // After a manual working-set release let visible pages become resident again.
            if (deep) await Task.Delay(320, App.Stopping);
            double? after = MemoryReclaimer.GetPrivateWorkingSetBytes() / 1048576d;
            MemoryFeedback(deep ? Get("深度释放完成", "Deep cleanup complete") : Get("已释放闲置缓存", "Idle caches cleared"),
                before.HasValue && after.HasValue
                    ? Get($"私有工作集 {before:0.0} → {after:0.0} MiB", $"Private working set {before:0.0} → {after:0.0} MiB")
                    : Get("私有工作集暂不可用", "Private working set unavailable"));
        }
        catch (OperationCanceledException) when (App.Stopping.IsCancellationRequested) { }
        catch (Exception error) { MemoryError(Get("释放内存", "Free memory"), error); }
        finally { releasingMemory = false; }
    }

    private async Task EndSpaceAnalysisAsync()
    {
        if (App.LoadedSpace is not { CanEndAnalysis: true } space) return;
        var snapshot = space.Snapshot;
        if (!await ConfirmClearAsync(Get("结束空间分析", "End space analysis"),
            Get("将关闭当前分析结果并清除浏览位置。文件和磁盘索引会保留。", "The current analysis and browsing position will be cleared. Files and the disk index will be kept."))) return;
        if (!space.CanEndAnalysis || !ReferenceEquals(snapshot, space.Snapshot)) return;
        await space.EndAnalysisAsync();
        if (space.Snapshot == null) spacePanel?.ReleaseVisualTreeCache();
        MemoryFeedback(Get("空间分析已结束", "Space analysis ended"));
    }

    private async Task ClearDuplicateResultsAsync()
    {
        if (duplicatePanel is not { IsProcessing: false, HasAnalysisResults: true } panel) return;
        var work = panel.PendingWork;
        if (!await ConfirmClearAsync(Get("清空查重结果", "Clear duplicate results"),
            Get("将清空查重结果、勾选和保留原件标记。不会删除任何文件。", "Results, selections and keep-original marks will be cleared. No files will be deleted."))) return;
        if (panel.IsProcessing || !ReferenceEquals(work, panel.PendingWork)) return;
        if (await panel.ReleaseAnalysisAsync()) MemoryFeedback(Get("查重结果已清空", "Duplicate results cleared"));
    }

    private async Task<bool> ConfirmClearAsync(string title, string detail)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title, Content = detail,
            PrimaryButtonText = title, CloseButtonText = Get("取消", "Cancel"), DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowResourceUsageAsync()
    {
        using var process = Process.GetCurrentProcess();
        string Mb(long bytes) => $"{bytes / 1048576d:0.0} MiB";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = Get("纸鸢主进程资源占用", "FileKite main process"),
            Content = string.Join("\n",
                Get("私有工作集", "Private working set") + "   " +
                    (MemoryReclaimer.GetPrivateWorkingSetBytes() is { } bytes ? Mb(bytes) : Get("暂不可用", "Unavailable")),
                Get("总工作集", "Total working set") + "   " + Mb(process.WorkingSet64),
                Get("私有提交", "Private commit") + "   " + Mb(process.PrivateMemorySize64),
                Get("托管堆估算", "Estimated managed heap") + "   " + Mb(GC.GetTotalMemory(false)),
                Get("句柄数", "Handles") + "   " + process.HandleCount,
                Get("采样时间", "Sampled at") + "   " + DateTime.Now.ToString("T")),
            CloseButtonText = Get("关闭", "Close")
        };
        await dialog.ShowAsync();
    }

    private void MemoryFeedback(string title, string detail = "", InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        if (!suspended && IsLoaded) WorkspaceToast.Show(XamlRoot, ActualTheme, title, detail, severity, durationMs: 2800);
    }

    private void MemoryError(string action, Exception error)
    {
        App.LogWarning("WorkspacePage.Memory", error);
        MemoryFeedback(action + Get("失败", " failed"), error.Message, InfoBarSeverity.Error);
    }
}
