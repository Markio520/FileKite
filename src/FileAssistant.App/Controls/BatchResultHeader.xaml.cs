using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace FileAssistant.App.Controls;

public sealed partial class BatchResultHeader : UserControl
{
    public static readonly DependencyProperty SummaryProperty = DependencyProperty.Register(
        nameof(Summary), typeof(string), typeof(BatchResultHeader),
        new PropertyMetadata("", (d, e) =>
        {
            var ctrl = (BatchResultHeader)d;
            var text = e.NewValue as string ?? "";
            ctrl.SummaryText.Text = text;
            if (!string.IsNullOrEmpty(text)) ctrl.PlayPop();
        }));

    public string Summary { get => (string)GetValue(SummaryProperty); set => SetValue(SummaryProperty, value); }

    public BatchResultHeader()
    {
        InitializeComponent();
        Loaded += (_, _) => PlayPop();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility == Visibility.Visible) PlayPop(); });
    }

    private void PlayPop()
    {
        if (!IsLoaded || Visibility != Visibility.Visible || !WorkspaceMotion.Enabled) return;
        if (Resources["PopCheckStoryboard"] is Storyboard board) board.Begin();
    }
}
