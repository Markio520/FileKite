using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckCleanupDrop(FrameworkElement root, WorkspacePage workspace)
    {
        await Preferences.UpdateAsync(s => s with { DropTarget = DropDestination.Staging });
        Cleanup.SetMode(true);
        typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["cleanup"]);
        await Until(() => Elements(workspace).OfType<CleanupView>().Any(), "Cleanup view did not load");
        var view = Elements(workspace).OfType<CleanupView>().Single();
        await Until(() => view.FindName("FilesArea") is FrameworkElement { ActualWidth: > 0 }, "Cleanup area missing");
        var area = (FrameworkElement)view.FindName("FilesArea");
        var center = area.TransformToVisual(root).TransformPoint(new Point(area.ActualWidth / 2, area.ActualHeight / 2));
        var hit = VisualTreeHelper.FindElementsInHostCoordinates(center, root).First();
        while (hit is not null && !(hit is FrameworkElement { Name: "FileDropSurface", AllowDrop: true }))
            hit = VisualTreeHelper.GetParent(hit) as UIElement;
        Require(hit is not null, "The empty state has no active cleanup drop surface");

        string path = Path.Join(profile, "dropped.txt");
        File.WriteAllText(path, "sample");
        var data = new DataPackage();
        data.SetStorageItems([await StorageFile.GetFileFromPathAsync(path)]);
        await (Task)typeof(CleanupView).GetMethod("ImportDropAsync", InstancePrivate)!.Invoke(view, [data.GetView()])!;

        string folder = Directory.CreateDirectory(Path.Join(profile, "dropped-folder")).FullName;
        var second = new DataPackage();
        second.SetStorageItems([await StorageFolder.GetFolderFromPathAsync(folder)]);
        // Cover the bubbling window fallback as well as a drop directly on the module.
        await (Task)typeof(WorkspacePage).GetMethod("ImportWindowDropAsync", InstancePrivate)!.Invoke(workspace, [second.GetView()])!;
        Require((string?)typeof(WorkspacePage).GetField("currentPage", InstancePrivate)!.GetValue(workspace) == "cleanup", "Drop switched to staging");
        Require(Cleanup.Paths.SequenceEqual(new[]{path, folder}) && Workspace.VisibleFiles.Count == 0 &&
            File.Exists(path) && Directory.Exists(folder), "Unexpected destinations or source changes");
        evidence.Add(new { hitEmptyState = true, storageFile = true, storageFolder = true, windowFallback = true,
            savedDestination = "Staging", page = "cleanup", cleanupCount = Cleanup.Paths.Length, stagingCount = Workspace.VisibleFiles.Count });
    }
}
