using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using FileAssistant.App.Controls;
using FileAssistant.Core.Features.Search;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace FileAssistant.App.Features.Preview;

/// <summary>Loads only realized file tiles with subtle breathing skeleton shimmer and fade-in.</summary>
public sealed partial class FileThumbnail : UserControl
{
    private CancellationTokenSource? loading;
    private bool suspended;
    internal void SetSuspended(bool value)
    {
        if (suspended == value) return;
        suspended = value;
        if (!value) { Refresh(); return; }
        loading?.Cancel();
        StopShimmer(); ThumbnailImage.Source = null;
    }

    internal static void ReleaseIdleCache() => PngImageSizing.ReleaseIdleCache();
    private bool shimmerAnimating;

    public static readonly DependencyProperty FileProperty = DependencyProperty.Register(nameof(File), typeof(SearchFile), typeof(FileThumbnail),
        new PropertyMetadata(null, (owner, _) => ((FileThumbnail)owner).Refresh()));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(FileThumbnail),
        new PropertyMetadata("\uE8A5", (owner, args) => ((FileThumbnail)owner).FallbackIcon.Glyph = (string)args.NewValue));
    public SearchFile? File { get => (SearchFile?)GetValue(FileProperty); set => SetValue(FileProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    public FileThumbnail()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            suspended = false;
            Workspace.WorkspacePage.RegisterPreview(this);
            Refresh();
        };
        Unloaded += (_, _) => { Workspace.WorkspacePage.UnregisterPreview(this); StopShimmer(); loading?.Cancel(); ThumbnailImage.Source = null; };
    }

    private void StartShimmer()
    {
        SkeletonOverlay.Visibility = Visibility.Visible;
        if (!WorkspaceMotion.Enabled)
        {
            SkeletonOverlay.Opacity = 0.28;
            return;
        }
        SkeletonOverlay.Opacity = 1;
        var visual = ElementCompositionPreview.GetElementVisual(SkeletonOverlay);
        var compositor = visual.Compositor;
        var animation = compositor.CreateScalarKeyFrameAnimation();
        var ease = compositor.CreateCubicBezierEasingFunction(new(0.42f, 0f), new(0.58f, 1f));
        animation.InsertKeyFrame(0f, 0.22f, ease);
        animation.InsertKeyFrame(0.5f, 0.50f, ease);
        animation.InsertKeyFrame(1f, 0.22f, ease);
        animation.Duration = TimeSpan.FromMilliseconds(1200);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", animation);
        shimmerAnimating = true;
    }

    private void StopShimmer()
    {
        if (SkeletonOverlay is null) return;
        if (shimmerAnimating)
        {
            var visual = ElementCompositionPreview.GetElementVisual(SkeletonOverlay);
            visual.StopAnimation("Opacity");
            visual.Opacity = 0f;
            shimmerAnimating = false;
        }
        SkeletonOverlay.Visibility = Visibility.Collapsed;
        SkeletonOverlay.Opacity = 0;
    }

    private async void Refresh()
    {
        loading?.Cancel();
        loading = null;
        StopShimmer();
        if (!IsLoaded || suspended) return;
        ThumbnailImage.Source = null;
        FallbackIcon.Visibility = Visibility.Visible;
        if (File is null || File.IsFolder) return;
        using var request = new CancellationTokenSource();
        loading = request;
        StartShimmer();
        try
        {
            var file = File;
            await Task.Delay(60, request.Token);
            var edge = PngImageSizing.DisplayEdge(ActualWidth, ActualHeight, XamlRoot?.RasterizationScale ?? 1, 300);
            var preview = await App.FileProcessing.PreviewAsync(file.FullPath, edge, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (preview.Png is not { } png) return;
            var (bitmap, _) = await PngImageSizing.DecodeBitmapAsync(png, edge, request.Token);
            request.Token.ThrowIfCancellationRequested();
            StopShimmer();
            ThumbnailImage.Source = bitmap;
            FallbackIcon.Visibility = Visibility.Collapsed;
            WorkspaceMotion.PlayFadeScaleSettle(ThumbnailImage, 180);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { App.LogWarning("FileThumbnail.Load", error); }
        finally
        {
            if (ReferenceEquals(loading, request))
            {
                loading = null;
                StopShimmer();
            }
        }
    }
}
