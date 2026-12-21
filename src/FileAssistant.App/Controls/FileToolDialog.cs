using FileAssistant.App.Features.Settings;
using FileAssistant.App.Resources;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Controls;

public sealed record FileToolTarget(string Source, string Target)
{
    public override string ToString() => Source + "\n" + Target;
}

internal sealed class FileToolDialog
{
    public Grid Layout { get; } = new() { Padding = new Thickness(18, 12, 18, 18), RowSpacing = 10 };
    public StackPanel Header { get; } = new() { Spacing = 8 };
    public StackPanel Footer { get; } = new() { Spacing = 8 };
    public TextBlock Status { get; } = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 3, IsTextSelectionEnabled = true };
    public ContentDialog Dialog { get; }
    public Button Close { get; } = new() { Content = InterfaceText.Get("关闭", "Close"), HorizontalAlignment = HorizontalAlignment.Right };

    public FileToolDialog(FrameworkElement owner, string title, ListView body)
    {
        body.ItemTemplate = EntryTemplate;
        var root = owner.XamlRoot;
        Layout.Width = Math.Min(760, root.Size.Width - 36);
        Layout.Height = Math.Min(560, root.Size.Height - 36);
        var bar = new Grid();
        bar.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
        bar.Children.Add(Close);
        foreach (var child in new FrameworkElement[] { bar, Header, body, Footer, Status })
        {
            Grid.SetRow(child, Layout.RowDefinitions.Count);
            Layout.RowDefinitions.Add(new RowDefinition { Height = child == body ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Layout.Children.Add(child);
        }
        Dialog = ResizableDialogShell.CreateFramelessDialog(root, owner.ActualTheme, Layout, 12);
        ResizableDialogShell.Attach(Dialog, Layout, 510, 420, dragHeaderHeight: 48);
        Close.Click += (_, _) => Dialog.Hide();
        Status.Foreground = WorkspaceMaterials.ThemeBrush(owner.ActualTheme, "WorkspaceSecondaryBrush");
    }

    public static DataTemplate EntryTemplate => (DataTemplate)Application.Current.Resources["FileToolEntryTemplate"];
    public static Style PrimaryStyle => (Style)Application.Current.Resources["WorkspacePrimaryActionStyle"];

    public static StackPanel Row(params UIElement[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in controls) row.Children.Add(item);
        return row;
    }
}
