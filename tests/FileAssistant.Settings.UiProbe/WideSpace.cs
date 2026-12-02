using FileAssistant.App.Features.SpaceAnalysis;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.SpaceAnalysis;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckWideSpace(WorkspacePage workspace)
    {
        string fixture = Path.Join(profile, "wide-folder");
        const int folders = 363, files = 6000;
        await Task.Run(() =>
        {
            Directory.CreateDirectory(fixture);
            for (int i = 0; i < folders; i++) Directory.CreateDirectory(Path.Join(fixture, $"folder-{i:D3}"));
            for (int i = 0; i < files; i++) File.WriteAllText(Path.Join(fixture, $"data-{i:D5}.txt"), "fixture");
        });
        typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["space"]);
        var view = (SpaceAnalysisView)((ContentPresenter)workspace.FindName("SpaceHost")).Content;
        await Space.ScanAsync(fixture);
        var tree = (TreeView)view.FindName("Folders");
        int ActualFolders() => tree.RootNodes.Single().Children.Count(n => n.Content is SpaceFolderRow { More: false });
        await Until(() => tree.RootNodes.Count == 1 && ActualFolders() == 180, "First child batch did not display.");
        Require(Space.Snapshot is { Entries: IIndexedSpaceView } && tree.RootNodes.Single().Children[^1].Content is SpaceFolderRow { More: true },
            "The large folder should have a lazy directory page and a more entry.");
        var toggle = (Button)view.FindName("MapToggle");
        await Until(() => toggle.IsEnabled && toggle.ActualWidth > 0, "Treemap header missing.");
        InvokeButton(toggle);
        await Settle(view);
        var header = (Grid)toggle.Content;
        var offset = header.TransformToVisual(toggle).TransformPoint(new Windows.Foundation.Point()).X;
        var centerError = Math.Abs(offset + header.ActualWidth / 2 - toggle.ActualWidth / 2);
        var region = (Grid)view.FindName("MapRegion");
        Require(view.FindName("MapResize") == null && centerError < 1 && region.ActualHeight <= 26 &&
            ((TextBlock)view.FindName("MapToggleLabel")).Text == "展开空间矩形图", "Treemap header alignment, height or toggle state is incorrect.");
        await SaveWorkspacePhoto("space-collapsed-center");
        evidence.Add(new { collapsedHeight = region.ActualHeight, centerError });
        InvokeButton(toggle);
        await Until(() => region.ActualHeight > 26, "Treemap did not reopen.");
        var load = typeof(SpaceAnalysisView).GetMethod("LoadChildren", InstancePrivate)!;
        load.Invoke(view, [Space.Snapshot, 0]);
        await Until(() => ActualFolders() == 360, "The second tree batch did not display.");
        var last = Space.Snapshot!.Find(Path.Join(fixture, "folder-362"))!.Value;
        Space.Browse(last);
        await Until(() => tree.SelectedNode?.Content is SpaceFolderRow { Name: "folder-362", More: false },
            "A directory beyond the loaded pages could not be selected by ID.");
        load.Invoke(view, [Space.Snapshot, 0]);
        await Until(() => ActualFolders() == folders && tree.RootNodes.Single().Children.Count == folders,
            "The last tree batch duplicated or lost a folder.");
        Require(tree.SelectedNode?.Content is SpaceFolderRow { Name: "folder-362" }, "Loading the last batch changed the selected directory.");
        await SaveWorkspacePhoto("wide-space-tree");
        evidence.Add(new { files, folders, firstBatch = 180, secondBatch = 360, total = ActualFolders(), offPageSelectionRetained = true });
    }
}
