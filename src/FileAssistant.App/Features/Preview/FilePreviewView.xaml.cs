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
    private string? loadedText;
    private string? loadedTextPath;
    private IReadOnlyList<string>? loadedTerms;
    public static readonly DependencyProperty FileProperty = DependencyProperty.Register(nameof(File), typeof(SearchFile),
        typeof(FilePreviewView), new PropertyMetadata(null, (owner, _) => ((FilePreviewView)owner).Refresh()));
    public SearchFile? File { get => (SearchFile?)GetValue(FileProperty); set => SetValue(FileProperty, value); }
    public static readonly DependencyProperty ContentQueryProperty = DependencyProperty.Register(nameof(ContentQuery), typeof(ContentPreviewQuery),
        typeof(FilePreviewView), new PropertyMetadata(null, (owner, _) => ((FilePreviewView)owner).Refresh()));
    public ContentPreviewQuery? ContentQuery { get => (ContentPreviewQuery?)GetValue(ContentQueryProperty); set => SetValue(ContentQueryProperty, value); }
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
        Unloaded += (_, _) => { SetSkeleton(false); loading?.Cancel(); ClearPreview(); };
        ActualThemeChanged += (_, _) =>
        {
            if (loadedText is not null && TextViewport.Visibility == Visibility.Visible)
                SearchTextPreview.Render(TextPreview, TextViewport, loadedText, loadedTextPath!, ActualTheme, 12, loadedTerms);
        };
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
        ClearPreview();
        TextViewport.Visibility = StatusPanel.Visibility = Visibility.Collapsed;
        FallbackIcon.Visibility = Visibility.Visible;
        if (File is not { } file) { SetSkeleton(false); return; }
        var contentQuery = ContentQuery;
        using var cancellation = new CancellationTokenSource();
        loading = cancellation;
        FallbackIcon.Visibility = Visibility.Collapsed;
        SetSkeleton(true);
        try
        {
            var matchText = await SearchTextPreview.ReadAsync(file, contentQuery, cancellation.Token);
            var result = matchText is not null ? new PreviewResult(PreviewKind.Text, Text: matchText)
                : await App.FileProcessing.PreviewAsync(file.FullPath, 700, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (result.Png is { } png)
            {
                var (bitmap, _) = await PngImageSizing.DecodeBitmapAsync(png, 640, cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                SetSkeleton(false);
                PreviewImage.Source = bitmap; FallbackIcon.Visibility = Visibility.Collapsed;
                Controls.WorkspaceMotion.PlayFadeScaleSettle(PreviewImage, 180);
            }
            else if (result.Kind == PreviewKind.Text)
            {
                SetSkeleton(false);
                loadedText = result.Text ?? string.Empty;
                loadedTextPath = file.FullPath;
                loadedTerms = matchText is not null ? contentQuery!.Terms : null;
                TextViewport.Visibility = Visibility.Visible; FallbackIcon.Visibility = Visibility.Collapsed;
                SearchTextPreview.Render(TextPreview, TextViewport, loadedText, file.FullPath, ActualTheme, 12, loadedTerms);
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

    private void ClearPreview()
    {
        PreviewImage.Source = null;
        TextPreview.TextHighlighters.Clear();
        TextPreview.Blocks.Clear();
        loadedText = loadedTextPath = null;
        loadedTerms = null;
    }

    private void ShowStatus(string message) { StatusText.Text = message; StatusPanel.Visibility = Visibility.Visible; }
}
