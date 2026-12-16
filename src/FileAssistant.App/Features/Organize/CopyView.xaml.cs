using FileAssistant.App.Features.FileInput;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

using Microsoft.UI.Xaml.Controls.Primitives;

namespace FileAssistant.App.Features.Organize;

public sealed partial class CopyView : UserControl
{
    public CopyViewModel ViewModel => App.Copy;
    public event EventHandler? SearchRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForCopyRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForConversionRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForNamingRequested;

    public CopyView()
    {
        InitializeComponent();
        InputView.ShowListView();
    }

    public void FocusQuery() => InputView.FocusQuery();
    public void SetActive(bool active) => OptionsPanel.SetActive(active);
    private void ShowFileList_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        ViewModel.ShowTargetFoldersView = false;
    }
    private void ShowTargetFolders_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        ViewModel.ShowTargetFoldersView = true;
    }
    private void Input_SearchRequested(object? sender, EventArgs e) => SearchRequested?.Invoke(this, e);
    private void Input_FilesForCopyRequested(object? sender, FileInputTransferEventArgs e) => FilesForCopyRequested?.Invoke(this, e);
    private void Input_FilesForConversionRequested(object? sender, FileInputTransferEventArgs e) => FilesForConversionRequested?.Invoke(this, e);
    private void Input_FilesForNamingRequested(object? sender, FileInputTransferEventArgs e) => FilesForNamingRequested?.Invoke(this, e);
}
