using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FileAssistant.App.Features.Preview;

/// <summary>
/// Shared media-player lifecycle, folder summary, and metadata helpers for QuickLookDialog and GlobalQuickLookWindow.
/// </summary>
internal static class QuickLookShared
{
    internal static bool HandlesNavigation(object source, bool enter)
    {
        for (var node = source as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is MediaPlayerElement or MediaTransportControls or Slider ||
                enter && node is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return true;
        return false;
    }

    internal static string ImageMeta(string? message, int width, int height)
    {
        var label = message switch
        {
            "PDF 首页" => InterfaceText.Get(message, "First PDF page"),
            "视频首帧" => InterfaceText.Get(message, "First video frame"),
            "PSD 合成层" => InterfaceText.Get(message, "PSD composite"),
            "PSB 合成层" => InterfaceText.Get(message, "PSB composite"),
            "AI 预览" => InterfaceText.Get(message, "AI preview"),
            _ => message
        };
        var size = width > 0 && height > 0 ? $"{width} × {height}" : "";
        if (string.IsNullOrWhiteSpace(label)) return size;
        return size.Length > 0 ? $"{label} · {size}" : label;
    }

    internal static string RetryLabel => InterfaceText.Get("重试 (F5)", "Retry (F5)");
    internal static string PlaybackFailure => InterfaceText.Get(
        "无法播放此媒体。请检查格式和解码器，或用默认应用打开。",
        "Unable to play this media. Check the format and codecs or open it in the default app.");

    internal static ScrollViewer ZoomViewer(FrameworkElement content)
    {
        // Keep the initial fit bounded by the stage while still allowing zoomed content to pan.
        var viewer = new ScrollViewer
        {
            Content = content,
            Visibility = Visibility.Collapsed,
            ZoomMode = ZoomMode.Enabled,
            MinZoomFactor = 1,
            MaxZoomFactor = 8,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        viewer.SizeChanged += (_, e) =>
        {
            content.MaxWidth = e.NewSize.Width;
            content.MaxHeight = e.NewSize.Height;
        };
        void ZoomAt(Windows.Foundation.Point point, float zoom)
        {
            double ratio = zoom / viewer.ZoomFactor;
            viewer.ChangeView(Math.Max(0, (viewer.HorizontalOffset + point.X) * ratio - point.X),
                Math.Max(0, (viewer.VerticalOffset + point.Y) * ratio - point.Y), zoom, disableAnimation: true);
        }
        content.PointerWheelChanged += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return;
            var pointer = e.GetCurrentPoint(viewer);
            float factor = pointer.Properties.MouseWheelDelta > 0 ? 1.25f : 0.8f;
            ZoomAt(pointer.Position, Math.Clamp(viewer.ZoomFactor * factor, viewer.MinZoomFactor, viewer.MaxZoomFactor));
            e.Handled = true;
        };
        viewer.DoubleTapped += (_, e) =>
        {
            var point = e.GetPosition(viewer);
            float zoom = viewer.ZoomFactor > 1 ? 1 : 2;
            ZoomAt(point, zoom);
            e.Handled = true;
        };
        ToolTipService.SetToolTip(viewer, InterfaceText.Get("Ctrl + 滚轮或双击缩放", "Ctrl + wheel or double-click to zoom"));
        return viewer;
    }

    internal sealed class PreviewMediaSession
    {
        private readonly Border host;
        private readonly string logPrefix;
        private Windows.Media.Playback.MediaPlayer? player;
        private Windows.Foundation.TypedEventHandler<Windows.Media.Playback.MediaPlayer, Windows.Media.Playback.MediaPlayerFailedEventArgs>? mediaFailed;
        private Windows.Media.Core.MediaSource? mediaSource;
        private MediaPlayerElement? element;

        public PreviewMediaSession(Border host, string logPrefix)
        {
            this.host = host;
            this.logPrefix = logPrefix;
        }

        public void SetMaxHeight(double maxHeight)
        {
            if (element is not null)
                element.MaxHeight = maxHeight;
        }

        public void Start(
            string fullPath,
            double? maxHeight,
            VerticalAlignment verticalAlignment,
            DispatcherQueue dispatcherQueue,
            Func<bool> isAlive,
            Action<string> onFailed)
        {
            Cleanup();
            var el = new MediaPlayerElement
            {
                AreTransportControlsEnabled = true,
                AutoPlay = false,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = verticalAlignment
            };
            if (maxHeight is { } mh)
                el.MaxHeight = mh;
            if (el.TransportControls is { } tc)
            {
                tc.IsCompact = true;
                tc.IsZoomButtonVisible = false;
            }

            element = el;
            host.Child = el;
            host.Visibility = Visibility.Visible;
            host.UpdateLayout();

            var playback = App.Preferences.Current.Playback;
            mediaSource = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(fullPath));
            var mp = new Windows.Media.Playback.MediaPlayer
            {
                AutoPlay = false,
                IsMuted = playback == MediaPlayback.Muted
            };
            player = mp;
            mediaFailed = (_, failure) => dispatcherQueue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(player, mp) || !isAlive()) return;
                Cleanup();
                onFailed(PlaybackFailure);
            });
            mp.MediaFailed += mediaFailed;
            el.SetMediaPlayer(mp);
            mp.Source = mediaSource;
            if (playback != MediaPlayback.Paused)
                mp.Play();
        }

        /// <summary>
        /// Always detach MediaPlayerElement BEFORE disposing MediaPlayer so WinUI 3's MediaTransportControls
        /// never calls into a disposed WinRT MediaPlayer during popup/window teardown.
        /// </summary>
        public void Cleanup()
        {
            var p = player;
            var failed = mediaFailed;
            var src = mediaSource;
            var el = element;
            player = null;
            mediaFailed = null;
            mediaSource = null;
            element = null;
            try { p?.Pause(); } catch (Exception error) { App.LogWarning($"{logPrefix}.MediaPause", error); }
            try { el?.SetMediaPlayer(null); } catch (Exception error) { App.LogWarning($"{logPrefix}.MediaDetach", error); }
            host.Child = null;
            host.Visibility = Visibility.Collapsed;
            if (p is not null)
            {
                try { if (failed is not null) p.MediaFailed -= failed; }
                catch (Exception error) { App.LogWarning($"{logPrefix}.MediaUnsubscribe", error); }
                try { p.Source = null; } catch (Exception error) { App.LogWarning($"{logPrefix}.MediaSourceDetach", error); }
                try { p.Dispose(); } catch (Exception error) { App.LogWarning($"{logPrefix}.MediaDispose", error); }
            }
            try { src?.Dispose(); } catch (Exception error) { App.LogWarning($"{logPrefix}.MediaSourceDispose", error); }
        }
    }

    public static string SummarizeFolder(string path, CancellationToken token)
    {
        int dirs = 0, files = 0;
        long bytes = 0;
        bool capped = false;
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if (entry is DirectoryInfo) dirs++;
            else if (entry is FileInfo fi) { files++; bytes += fi.Length; }
            if (dirs + files >= 2000) { capped = true; break; }
        }
        var plus = capped ? "+" : "";
        return InterfaceText.Get(
            $"直接包含 {files:N0}{plus} 个文件、{dirs:N0}{plus} 个子文件夹 · 直接文件大小 {WorkspaceFile.FormatSize(bytes)}\n按 Enter 在资源管理器中打开",
            $"Contains {files:N0}{plus} files, {dirs:N0}{plus} subfolders · Direct files {WorkspaceFile.FormatSize(bytes)}\nPress Enter to open in Explorer");
    }

    public static string FormatMetaText(SearchFile file, string? extraDimension = null, string separator = "  ·  ")
    {
        var sizeStr = file.IsFolder
            ? InterfaceText.Get("文件夹", "Folder")
            : (file.Size is { } s ? WorkspaceFile.FormatSize(s) : InterfaceText.Get("大小未知", "Unknown size"));
        var ext = file.IsFolder ? "" : Path.GetExtension(file.Name).TrimStart('.').ToUpperInvariant();
        if (!string.IsNullOrEmpty(extraDimension))
            return $"{extraDimension}{separator}{sizeStr}";
        return ext.Length > 0 ? $"{sizeStr}{separator}{ext}" : sizeStr;
    }

    public static StackPanel BuildKeycapHints(
        bool includeSwitchArrows,
        Brush cardBrush,
        Brush borderBrush,
        Brush textBrush,
        Brush secondaryBrush)
    {
        Border Keycap(string text) => new()
        {
            CornerRadius = new CornerRadius(5),
            Background = cardBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = textBrush }
        };
        TextBlock HintText(string text) => new()
        {
            Text = text,
            FontSize = 11,
            Foreground = secondaryBrush,
            VerticalAlignment = VerticalAlignment.Center
        };

        var hintsStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var shortcut = App.Preferences.Current.Shortcuts.QuickLook;
        hintsStack.Children.Add(Keycap(string.IsNullOrWhiteSpace(shortcut) ? "Space" : shortcut));
        hintsStack.Children.Add(HintText(InterfaceText.Get("关闭", "Close")));
        if (includeSwitchArrows)
        {
            hintsStack.Children.Add(HintText("·"));
            hintsStack.Children.Add(Keycap("←"));
            hintsStack.Children.Add(Keycap("→"));
            hintsStack.Children.Add(HintText(InterfaceText.Get("切换", "Switch")));
        }
        hintsStack.Children.Add(HintText("·"));
        hintsStack.Children.Add(Keycap("Enter"));
        hintsStack.Children.Add(HintText(InterfaceText.Get("打开", "Open")));
        return hintsStack;
    }
}
