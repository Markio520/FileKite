using FileAssistant.App.Features.Outputs;
using FileAssistant.Core.Abstractions;
using FileAssistant.Core.Features.Search;

namespace FileAssistant.App.Tests;

public sealed class OutputSelectionTests
{
    private static OutputsViewModel Create() => new(new Interaction());

    [Fact]
    public void Inspector_tracks_single_multiple_and_cleared_output_rows()
    {
        var vm = Create();
        vm.Add(1, "Batch", [new(@"D:\a.txt", 12, default, []), new(@"D:\b.txt", 14, default, [])]);
        vm.SetSelection([vm.VisibleFiles[0]]);
        Assert.True(vm.Inspector.HasSingleSelection);
        Assert.Equal(@"D:\a.txt", vm.Inspector.SelectedFile?.FullPath);
        vm.SetSelection(vm.VisibleFiles.ToArray());
        Assert.True(vm.Inspector.HasMultipleSelection);
        Assert.Equal(2, vm.Inspector.SelectionCount);
        vm.SetSelection([]);
        Assert.False(vm.Inspector.HasSelection);
        Assert.Equal(0, vm.Inspector.SelectionCount);
    }

    [Fact]
    public void Output_filters_match_task_names_and_distinguish_empty_history()
    {
        var vm = Create();
        Assert.True(vm.IsEmpty);
        vm.Add(1, "Export graphics", [new(@"D:\a.png", 12, default, [])]);
        vm.Add(2, "Convert", [new(@"D:\b.png", 14, default, [])]);
        vm.SearchText = "GRAPHICS";
        Assert.Equal(1, Assert.Single(vm.VisibleFiles).TaskId);
        vm.TaskId = 2;
        Assert.False(vm.IsEmpty);
        Assert.True(vm.HasNoMatches);
        vm.ClearRecordsCommand.Execute(null);
        Assert.False(vm.HasNoMatches);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.SearchText);
        Assert.Equal(0, vm.TaskId);
    }

    private sealed class Interaction : IFileInteraction
    {
        public void Open(SearchFile file) { }
        public void Reveal(SearchFile file) { }
        public void CopyText(string text) { }
    }
}
