using FileAssistant.App.Controls;
using FileAssistant.App.Features.Cleanup;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Search;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    private static async Task CheckStagingImport(FrameworkElement root, WorkspacePage workspace)
    {
        string path = Path.Combine(profile, "staged-file.txt");
        File.WriteAllText(path, "staging acceptance fixture");
        Workspace.AddSearchFiles([new SearchFile(path, false, new FileInfo(path).Length, DateTimeOffset.Now)]);
        Naming.ModeValue = 0;

        CollectionSourcePicker? OpenPicker() => VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
            .Select(p => p.Child).OfType<ContentDialog>().Select(d => d.Content).OfType<CollectionSourcePicker>().FirstOrDefault();

        async Task PickOne(StagingImportButton control, string page, WorkspaceViewModel? target = null)
        {
            var button = Elements(control).OfType<Button>().Single(b => Equals(b.Content, "从暂存区导入"));
            SelectionButtonAtCenter(root, button).Invoke();
            try { await Until(() => OpenPicker() is not null, $"{page} did not open its staging picker.", 3); }
            catch (TimeoutException e) { throw new InvalidDataException(e.Message + " " + target?.InputFeedback, e); }
            var picker = OpenPicker()!;
            var files = (ListView)picker.FindName("Files");
            Require(files.Items.Count == 1 && picker.PreserveFolders, $"{page} did not show staged input with the default folder option.");
            files.SelectedItems.Add(files.Items[0]);
            var confirm = (Button)picker.FindName("ConfirmButton");
            Require(confirm.IsEnabled, $"{page} did not enable import after selecting a staged file.");
            if (page == "convert") await SaveWorkspacePhoto("staging-picker");
            InvokeButton(confirm);
            await Until(() => OpenPicker() is null, $"{page} did not close its staging picker.");
        }

        foreach (var (page, target) in new[] { ("convert", Conversion.Input), ("organize", CopyInput), ("naming", Naming.Input) })
        {
            typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, [page]);
            await Settle(root);
            var input = Elements(workspace).OfType<FileInputView>().Single(view => ReferenceEquals(view.ViewModel, target));
            var control = Elements(input).OfType<StagingImportButton>().First(c => c.ActualWidth > 0);
            await PickOne(control, page, target);
            await Until(() => target.CollectionSnapshot.Entries.Any(item => item.File.FullPath == path), $"{page} did not import the selected file.");
            evidence.Add(new { page, opened = true, imported = true });
        }
        Cleanup.SetMode(true);
        typeof(WorkspacePage).GetMethod("NavigateTo", InstancePrivate)!.Invoke(workspace, ["cleanup"]);
        await Settle(root);
        var cleanup = Elements(workspace).OfType<CleanupView>().Single();
        await PickOne((StagingImportButton)cleanup.FindName("FromStaging"), "cleanup");
        await Until(() => Cleanup.Paths.SequenceEqual([path]), "Cleanup did not receive the staged file.");
        evidence.Add(new { page = "cleanup", opened = true, imported = true });
        Require(Workspace.CollectionSnapshot.Entries.Count == 1 && File.Exists(path), "Import changed the staging source.");
    }
}
