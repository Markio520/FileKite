using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace FileAssistant.App.Controls;

public sealed partial class BatchProgressCard : UserControl
{
    // StrokeDashArray is in stroke-thickness units: circumference = pi * 36 = 113.097; 113.097 / 3 = 37.699
    private const double RingCircumferenceUnits = 37.7;
    private bool sheenRunning;

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(BatchProgressCard),
        new PropertyMetadata(0d, (d, _) => ((BatchProgressCard)d).UpdateVisual()));

    public static readonly DependencyProperty IsIndeterminateProperty = DependencyProperty.Register(
        nameof(IsIndeterminate), typeof(bool), typeof(BatchProgressCard),
        new PropertyMetadata(false, (d, _) => ((BatchProgressCard)d).UpdateVisual()));

    public bool IsIndeterminate { get => (bool)GetValue(IsIndeterminateProperty); set => SetValue(IsIndeterminateProperty, value); }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(BatchProgressCard),
        new PropertyMetadata("正在处理…", (d, e) => WorkspaceLocalization.SetText(((BatchProgressCard)d).TitleLabel, e.NewValue as string ?? "")));

    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
        nameof(Status), typeof(string), typeof(BatchProgressCard),
        new PropertyMetadata("", (d, e) => WorkspaceLocalization.SetText(((BatchProgressCard)d).StatusLabel, e.NewValue as string ?? "")));

    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Status { get => (string)GetValue(StatusProperty); set => SetValue(StatusProperty, value); }

    public BatchProgressCard()
    {
        InitializeComponent();
        Loaded += (_, _) => { UpdateVisual(); SyncSheen(true); };
        Unloaded += (_, _) => SyncSheen(false);
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => SyncSheen(Visibility == Visibility.Visible));
    }

    private void BarTrack_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVisual();

    private void UpdateVisual()
    {
        var pct = Math.Clamp(Progress, 0d, 100d);
        BusyRing.IsActive = BusyBar.IsIndeterminate = IsIndeterminate;
        BusyRing.Visibility = BusyBar.Visibility = IsIndeterminate ? Visibility.Visible : Visibility.Collapsed;
        KnownRing.Visibility = PercentLabel.Visibility = BarFill.Visibility = IsIndeterminate ? Visibility.Collapsed : Visibility.Visible;
        SyncSheen(true);
        PercentLabel.Text = $"{Math.Round(pct):0}%";
        RingArc.StrokeDashOffset = RingCircumferenceUnits * (1d - pct / 100d);
        BarFill.Width = Math.Min(BarTrack.ActualWidth, Math.Max(pct > 0 ? 6 : 0, BarTrack.ActualWidth * pct / 100d));
        SheenClip.Rect = new Windows.Foundation.Rect(0, 0, BarFill.Width, 5);
    }

    private void SyncSheen(bool active)
    {
        bool shouldRun = active && !IsIndeterminate && IsLoaded && Visibility == Visibility.Visible && WorkspaceMotion.Enabled;
        if (sheenRunning == shouldRun) return;
        sheenRunning = shouldRun;
        if (Resources["SheenStoryboard"] is Storyboard board)
        {
            if (shouldRun) board.Begin(); else board.Stop();
        }
    }
}
