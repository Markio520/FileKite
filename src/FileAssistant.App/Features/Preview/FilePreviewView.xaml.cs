using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.Search;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace FileAssistant.App.Features.Preview;

public sealed partial class FilePreviewView : UserControl
{
    private CancellationTokenSource? loading;
    public static readonly DependencyProperty FileProperty = DependencyProperty.Register(nameof(File), typeof(SearchFile),
        typeof(FilePreviewView), new PropertyMetadata(null, (owner, _) => ((FilePreviewView)owner).Refresh()));
    public SearchFile? File { get => (SearchFile?)GetValue(FileProperty); set => SetValue(FileProperty, value); }
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string),
        typeof(FilePreviewView), new PropertyMetadata("\uE8A5", (owner, e) => ((FilePreviewView)owner).FallbackIcon.Glyph = (string)e.NewValue));
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public static readonly DependencyProperty PreviewHeightProperty = DependencyProperty.Register(nameof(PreviewHeight), typeof(double),
        typeof(FilePreviewView), new PropertyMetadata(240d, (owner, _) => ((FilePreviewView)owner).UpdatePreviewHeight()));
    public double PreviewHeight { get => (double)GetValue(PreviewHeightProperty); set => SetValue(PreviewHeightProperty, value); }

    private void UpdatePreviewHeight()
    {
        if (PreviewFrame is null) return;
        var height = double.IsFinite(PreviewHeight) ? Math.Max(80, PreviewHeight) : 240;
        PreviewFrame.MinHeight = Math.Min(168, height);
        PreviewFrame.MaxHeight = height;
        PreviewImage.MaxHeight = TextViewport.MaxHeight = height - 24;
    }

    public FilePreviewView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => { SetSkeleton(false); loading?.Cancel(); PreviewImage.Source = null; };
    }

    private bool skeletonRunning;
    private void SetSkeleton(bool active)
    {
        if (PreviewSkeleton is null) return;
        PreviewSkeleton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (skeletonRunning == active) return;
        skeletonRunning = active;
        if (Resources["PreviewShimmerStoryboard"] is Microsoft.UI.Xaml.Media.Animation.Storyboard board)
        {
            if (active && Controls.WorkspaceMotion.Enabled) board.Begin(); else board.Stop();
        }
    }

    private async void Refresh()
    {
        loading?.Cancel();
        loading = null;
        if (!IsLoaded) return;
        PreviewImage.Source = null; TextPreview.Text = string.Empty;
        TextViewport.Visibility = StatusPanel.Visibility = Visibility.Collapsed;
        FallbackIcon.Visibility = Visibility.Visible;
        if (File is null) { SetSkeleton(false); return; }
        using var cancellation = new CancellationTokenSource();
        loading = cancellation;
        FallbackIcon.Visibility = Visibility.Collapsed;
        SetSkeleton(true);
        try
        {
            var result = await App.FileProcessing.PreviewAsync(File.FullPath, 700, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (result.Png is { } png)
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(png.AsBuffer()); stream.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                cancellation.Token.ThrowIfCancellationRequested();
                SetSkeleton(false);
                PreviewImage.Source = bitmap; FallbackIcon.Visibility = Visibility.Collapsed;
                Controls.WorkspaceMotion.PlayFadeScaleSettle(PreviewImage, 180);
            }
            else if (result.Kind == PreviewKind.Text)
            {
                SetSkeleton(false);
                TextPreview.Text = result.Text; TextViewport.Visibility = Visibility.Visible; FallbackIcon.Visibility = Visibility.Collapsed;
                Controls.WorkspaceMotion.PlayFadeScaleSettle(TextViewport, 180);
            }
            else
            {
                FallbackIcon.Visibility = Visibility.Visible;
            }
            if (!string.IsNullOrEmpty(result.Message)) ShowStatus(result.Message);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is FileProcessingException or IOException)
        { if (!cancellation.IsCancellationRequested) { FallbackIcon.Visibility = Visibility.Visible; ShowStatus(error.Message); } }
        catch (Exception)
        { if (!cancellation.IsCancellationRequested) { FallbackIcon.Visibility = Visibility.Visible; ShowStatus("暂时无法显示此预览，可打开原文件查看。"); } }
        finally
        {
            if (ReferenceEquals(loading, cancellation))
            { loading = null; SetSkeleton(false); }
        }
    }
    private void ShowStatus(string message) { StatusText.Text = message; StatusPanel.Visibility = Visibility.Visible; }
}
