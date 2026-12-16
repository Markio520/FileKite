using System;
using System.IO;
using System.Linq;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;

namespace FileAssistant.App.Features.Workspace;

public sealed partial class WorkspacePage
{
    private void NavTarget_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string target || !FileInputSources.CanRead(e.DataView))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        if (target == "cleanup" && RejectBusyCleanup(e)) return;
        var label = target switch
        {
            "convert" => InterfaceText.Get("加入格式转换并打开", "Add to Convert & open"),
            "naming" => InterfaceText.Get("加入批量改名并打开", "Add to Rename & open"),
            "organize" => InterfaceText.Get("加入复制与整理并打开", "Add to Copy & organize"),
            "duplicates" => InterfaceText.Get("在文件查重中打开并扫描", "Scan in Duplicate Finder"),
            "cleanup" => InterfaceText.Get("加入清理清单并打开", "Add to Cleanup & open"),
            _ => InterfaceText.Get("加入文件暂存区并打开", "Add to Staging & open")
        };
        e.DragUIOverride.Caption = label;
        e.DragUIOverride.IsCaptionVisible = true;
        navDropHighlight.Show(button);
        if (!ReferenceEquals(hoveredDropNav, button))
        {
            if (hoveredDropNav is not null) WorkspaceMotion.AnimateScale(hoveredDropNav, 1f, 140);
            hoveredDropNav = button;
            WorkspaceMotion.AnimateScale(button, 1.055f, 140);
        }
        e.Handled = true;
    }

    private void NavTarget_DragLeave(object sender, DragEventArgs e)
    {
        navDropHighlight.Clear();
        if (sender is UIElement el)
        {
            WorkspaceMotion.AnimateScale(el, 1f, 150);
            if (ReferenceEquals(hoveredDropNav, el)) hoveredDropNav = null;
        }
    }

    private async void NavTarget_Drop(object sender, DragEventArgs e)
    {
        navDropHighlight.Clear();
        if (hoveredDropNav is not null) { WorkspaceMotion.AnimateScale(hoveredDropNav, 1f, 150); hoveredDropNav = null; }
        if (sender is UIElement sEl) WorkspaceMotion.AnimateScale(sEl, 1f, 150);
        if (sender is not ToggleButton button || button.Tag is not string target || !FileInputSources.CanRead(e.DataView)) return;
        var token = App.InputStopping;
        var deferral = e.GetDeferral();
        e.Handled = true;
        try
        {
            var paths = await FileInputSources.ReadAsync(e.DataView);
            if (paths.Count == 0 || target == "cleanup" && RejectBusyCleanup(e)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            WorkspaceMotion.PlayPopBounce(button, 1.09f);
            switch (target)
            {
                case "convert":
                    NavigateTo("convert");
                    await App.Conversion.Input.QueueImportPathsAsync(paths, token);
                    break;
                case "naming":
                    if (!App.Naming.IsExecuting) App.Naming.ModeValue = 0;
                    NavigateTo("naming");
                    await App.Naming.Input.QueueImportPathsAsync(paths, token);
                    break;
                case "organize":
                    NavigateTo("organize");
                    await CopyViewModel.QueueImportPathsAsync(paths, token);
                    break;
                case "duplicates":
                    var firstDir = paths.FirstOrDefault(Directory.Exists);
                    var firstFile = firstDir is null ? paths.FirstOrDefault(File.Exists) : null;
                    if (firstDir is not null || firstFile is not null)
                        OpenDuplicates(firstDir, firstFile);
                    else
                        NavigateTo("duplicates");
                    break;
                case "cleanup":
                    if (!App.Cleanup.IsBusy) App.Cleanup.AddPaths(paths, navigate: true);
                    break;
                default:
                    NavigateTo("workspace");
                    await ViewModel.QueueImportPathsAsync(paths, token);
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { App.ReportFailure(error); }
        finally { deferral.Complete(); }
    }
}
