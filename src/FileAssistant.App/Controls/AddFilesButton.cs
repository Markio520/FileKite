using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FileAssistant.App.Controls;

/// <summary>Shared file/folder entry point; the owning feature supplies the import operation.</summary>
public sealed class AddFilesButton : UserControl
{
    public static readonly DependencyProperty FolderOnlyProperty = DependencyProperty.Register(nameof(FolderOnly), typeof(bool), typeof(AddFilesButton),
        new PropertyMetadata(false, (owner, _) => ((AddFilesButton)owner).UpdateMode()));
    public bool FolderOnly { get => (bool)GetValue(FolderOnlyProperty); set => SetValue(FolderOnlyProperty, value); }
    private readonly TextBlock labelText = new();
    private readonly Button primary = new();
    private readonly Button more = new();
    private readonly Border shell = new();
    public event RoutedEventHandler? FilesRequested;
    public event RoutedEventHandler? FolderRequested;

    public AddFilesButton()
    {
        VerticalAlignment = VerticalAlignment.Center;
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        label.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 14 });
        label.Children.Add(labelText);
        primary.Content = label;
        var menu = new MenuFlyout
        {
            Placement = FlyoutPlacementMode.Bottom,
            MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["ActionDropDownPresenterStyle"]
        };
        var files = new MenuFlyoutItem { Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"] };
        var folder = new MenuFlyoutItem { Style = files.Style };
        WorkspaceLocalization.SetText(files, "添加文件…");
        WorkspaceLocalization.SetText(folder, "添加文件夹…");
        files.Click += (_, args) => FilesRequested?.Invoke(this, args);
        folder.Click += (_, args) => FolderRequested?.Invoke(this, args);
        menu.Items.Add(files); menu.Items.Add(folder);
        primary.Click += (_, args) =>
        {
            if (FolderOnly) FolderRequested?.Invoke(this, args);
            else FilesRequested?.Invoke(this, args);
        };
        more.Style = (Style)Application.Current.Resources["WorkspaceSplitSegmentButtonStyle"];
        more.Content = new FontIcon { Glyph = "\uE70D", FontSize = 9 };
        more.Width = 28;
        more.Height = primary.Height = 30;
        more.Padding = new Thickness(0);
        more.CornerRadius = new CornerRadius(0, 5, 5, 0);
        more.Flyout = menu;
        WorkspaceLocalization.SetName(more, "添加文件或文件夹");
        WorkspaceLocalization.SetTip(more, "添加文件或文件夹");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(primary);
        row.Children.Add(more);
        shell.Child = row;
        Content = shell;
        UpdateMode();
    }
    private void UpdateMode()
    {
        WorkspaceLocalization.SetText(labelText, FolderOnly ? "添加文件夹" : "添加文件");
        WorkspaceLocalization.SetName(this, FolderOnly ? "添加文件夹" : "添加文件或文件夹");
        WorkspaceLocalization.SetTip(this, FolderOnly ? "添加目标文件夹" : "添加文件或文件夹");
        WorkspaceLocalization.SetName(primary, FolderOnly ? "添加文件夹" : "添加文件");
        more.Visibility = FolderOnly ? Visibility.Collapsed : Visibility.Visible;
        primary.Style = (Style)Application.Current.Resources[FolderOnly ? "WorkspaceToolbarButtonStyle" : "WorkspaceSplitSegmentButtonStyle"];
        shell.Style = FolderOnly ? null : (Style)Application.Current.Resources["WorkspaceSplitButtonShellStyle"];
        primary.CornerRadius = FolderOnly ? new CornerRadius(5) : new CornerRadius(5, 0, 0, 5);
    }
}
