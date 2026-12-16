using FileAssistant.App.Controls;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.Duplicates;

public sealed partial class DuplicateToolbar : UserControl
{
    internal SelectionDropDown ModeControl => Mode;
    internal Slider SimilarityControl => Similarity;
    internal StackPanel SimilarityPanelControl => SimilarityPanel;
    internal TextBlock PercentControl => Percent;
    internal TextBox ScopeControl => Scope;
    internal Button BrowseControl => Browse;
    internal Button StartControl => Start;
    public DuplicateToolbar()
    {
        InitializeComponent();
        Scope.TextChanged += (_, _) => UpdatePath();
        ScopeBadge.SizeChanged += (_, _) => UpdatePath();
        Scope.LostFocus += (_, _) => EndEdit();
        Scope.KeyDown += (_, e) => { if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape) { e.Handled = true; EndEdit(); } };
        Scope.RegisterPropertyChangedCallback(IsEnabledProperty, (_,_) => ScopeBadge.IsEnabled = Scope.IsEnabled);
        UpdatePath();
    }
    private void UpdatePath()
    {
        ShortScope.Text = Scope.Text.Length == 0 ? Settings.InterfaceText.Get("目录或磁盘路径", "Folder or drive path") : FloatingSearch.LauncherWindow.CompactPath(Scope.Text,Math.Max(18,(int)((ScopeBadge.ActualWidth-45)/7)));
        ToolTipService.SetToolTip(ScopeBadge, Scope.Text);
    }
    private void EditScope(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        ScopeBadge.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        Scope.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        Scope.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        Scope.SelectAll();
    }
    private void EndEdit()
    {
        Scope.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        ScopeBadge.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        UpdatePath();
    }
}
