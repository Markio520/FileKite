using System.Numerics;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FileAssistant.App.Features.FloatingShelf;

internal enum FloatingShelfSurface { Hand, Dock, Expanded, Indicator }
internal enum FloatingShelfAction { Expand, Collapse, Pin, Close, Rename, Convert, Copy, Preset, Store, Clear, OpenFolder, Remove }

/// <summary>The native, nonactivating view of a shelf. The controller owns references and window lifetime.</summary>
internal sealed partial class FloatingShelfWindow : IDisposable
{
    private readonly Window window;
    private readonly OverlappedPresenter presenter;
    private readonly Border frame = new() { AllowDrop = true };
    private readonly FloatingShelfThumbnailCache thumbnails;
    private readonly Func<IReadOnlyList<string>, string?, Task> receive;
    private readonly Func<IReadOnlyList<string>, Task<IReadOnlyList<string>>> validateDrag;
    private readonly Action<IReadOnlyList<string>> dropped;
    private readonly Action<FloatingShelfAction, string?> action;
    private readonly Action interact;
    private readonly Action<int, int, int, bool> moveDock;
    private readonly Action indicatorChanged;
    private readonly Action<string> reportFeedback;
    private bool positioning, moved, showCount, fixedEdge, synchronized;
    private int startX, startY, pointerOffset;
    public IReadOnlySet<string> SelectedPaths => selection;
    public void RestoreSelection(IEnumerable<string> paths) => selection.UnionWith(paths);
    private readonly HashSet<string> selection = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Path, Border Row)> rows = [];
    private readonly Dictionary<string, Brush> brushes = new(StringComparer.Ordinal);
    private FloatingShelfSurface surface;
    private IReadOnlyList<FloatingShelfEntry> entries = [];
    private ElementTheme theme;
    private (AppearanceMode Mode, string Palette, InterfaceLanguage Language, bool HighContrast)? appearance;
    private string? feedback;
    private string? selectionAnchor;
    private TextBlock? statusText;
    private Border? statusBanner;
    private ScrollViewer? scroll;
    private bool left, pinned, receiving, dragging, hoveringDrop, disposed, fading, entering, skipEntranceAnimation;
    private bool pointerInside, shown, dragNear, indicatorQueued;
    private float handOpacity = 0.42f;
    private int animationVersion;

    public FloatingShelfWindow(FloatingShelfSurface surface, FloatingShelfThumbnailCache thumbnails,
        Func<IReadOnlyList<string>, string?, Task> receive,
        Func<IReadOnlyList<string>, Task<IReadOnlyList<string>>> validateDrag,
        Action<IReadOnlyList<string>> dropped,
        Action<FloatingShelfAction, string?> action, Action interact, Action<int, int, int, bool> moveDock,
        Action indicatorChanged, Action<string> reportFeedback)
    {
        this.surface = surface;
        this.thumbnails = thumbnails;
        this.receive = receive;
        this.validateDrag = validateDrag;
        this.dropped = dropped;
        this.action = action;
        this.interact = interact;
        this.moveDock = moveDock;
        this.indicatorChanged = indicatorChanged;
        this.reportFeedback = reportFeedback;

        window = new Window { Title = T("悬浮文件筐", "Floating File Shelf"), Content = frame };
        presenter = (OverlappedPresenter)window.AppWindow.Presenter;
        presenter.SetBorderAndTitleBar(false, false);
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        NativeWindowChrome.ApplyBorderlessToolWindow(Hwnd);
        // The Windows Composition brush needs the legacy system queue in addition to WinUI's queue.
        // A private desktop can lack it. The window region still provides the rounded silhouette.
        if (surface == FloatingShelfSurface.Hand && Windows.System.DispatcherQueue.GetForCurrentThread() is not null)
            window.SystemBackdrop = new ShelfBackdrop();
        window.AppWindow.Closing += (_, e) =>
        {
            if (disposed) return;
            e.Cancel = true;
            RequestAction(FloatingShelfAction.Close);
        };
        frame.Loaded += (_, _) => PlayEntrance();
        frame.PointerEntered += (_, _) =>
        {
            pointerInside = true;
            interact();
            QueueIndicatorUpdate();
        };
        frame.PointerExited += (_, _) => { pointerInside = false; interact(); QueueIndicatorUpdate(); };
        frame.PointerWheelChanged += (_, _) => interact();
        frame.DragOver += OnDragOver;
        frame.DragLeave += (_, _) => SetDropHover(false);
        frame.Drop += OnDrop;
    }

    public bool IsDropHovering => hoveringDrop;
    private bool IndicatorDropping => hoveringDrop || dragNear;

    public void MoveToEdge(RectInt32 bounds, bool dockLeft)
    {
        if (surface == FloatingShelfSurface.Indicator && left != dockLeft)
        {
            left = dockLeft;
            UpdateFrameCorners();
        }
        Show(bounds, animate: false);
    }

    public (int Width, int Height) IndicatorSize(int count, bool showCount)
    {
        var state = FloatingShelfIndicator.Resolve(count, showCount, pointerInside, IndicatorDropping);
        return (state.Width, state.Height);
    }

    public void SetIndicatorDrag(bool active)
    {
        if (disposed || surface != FloatingShelfSurface.Indicator || dragNear == active) return;
        dragNear = active;
        QueueIndicatorUpdate();
    }

    private void QueueIndicatorUpdate()
    {
        if (disposed || surface != FloatingShelfSurface.Indicator || indicatorQueued || positioning) return;
        indicatorQueued = frame.DispatcherQueue.TryEnqueue(() =>
        {
            indicatorQueued = false;
            if (disposed || positioning || surface != FloatingShelfSurface.Indicator) return;
            CancelIndicatorResize();
            UpdateIndicator();
            UpdateFrameBrushes();
            indicatorChanged();
        });
    }

    private void EnablePositioning(FrameworkElement handle)
    {
        if (!fixedEdge && surface != FloatingShelfSurface.Expanded) return;
        ToolTipService.SetToolTip(handle, T("拖动调整停靠高度和屏幕侧边", "Drag to adjust height and screen edge"));
        handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed ||
                !NativeWindowChrome.TryGetCursorPoint(out startX, out startY)) return;
            pointerOffset = startY - (Bounds.Y + Bounds.Height / 2);
            positioning = handle.CapturePointer(e.Pointer);
            if (positioning) CancelIndicatorResize();
            moved = false;
        };
        handle.PointerMoved += (_, _) =>
        {
            if (!positioning || !NativeWindowChrome.TryGetCursorPoint(out int x, out int y)) return;
            if (!moved && Math.Abs(x - startX) + Math.Abs(y - startY) < 5) return;
            moved = true;
            moveDock(x, y, pointerOffset, false);
        };
        void Finish()
        {
            if (!positioning) return;
            positioning = false;
            if (moved && NativeWindowChrome.TryGetCursorPoint(out int x, out int y)) moveDock(x, y, pointerOffset, true);
            QueueIndicatorUpdate();
            interact();
        }
        handle.PointerReleased += (_, e) => { Finish(); handle.ReleasePointerCapture(e.Pointer); };
        handle.PointerCaptureLost += (_, _) => Finish();
    }

    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(window);
    public bool IsBusy => positioning || receiving || dragging || hoveringDrop;
    public bool IsPointerInside => pointerInside;
    public RectInt32 Bounds { get; private set; }

    public bool Contains(int x, int y) => shown && !disposed &&
        ContainsPoint(x - Bounds.X, y - Bounds.Y);

    public void SetTopmost(bool enabled)
    {
        if (!disposed && presenter.IsAlwaysOnTop != enabled) presenter.IsAlwaysOnTop = enabled;
    }

    public void Present(FloatingShelfSurface surface, IReadOnlyList<FloatingShelfEntry> entries, bool left,
        bool pinned, double handOpacity, string? feedback)
    {
        if (disposed) return;
        bool modeChanged = this.surface != surface;
        bool contentsChanged = !this.entries.SequenceEqual(entries);
        bool rebuild = modeChanged || contentsChanged || this.left != left || this.pinned != pinned;
        var config = App.Preferences.Current.FloatingShelf;
        rebuild |= fixedEdge != config.FixedEdge || showCount != config.ShowCount || synchronized != config.SyncWithStaging;
        fixedEdge = config.FixedEdge;
        showCount = config.ShowCount;
        synchronized = config.SyncWithStaging;
        entering |= modeChanged;
        if (modeChanged) dragNear = false;
        if (rebuild) CancelIndicatorResize();
        this.surface = surface;
        this.left = left;
        this.pinned = pinned;
        this.feedback = feedback;
        if (contentsChanged || entries.Count == 0 && selection.Count != 0)
        {
            this.entries = entries.ToArray();
            selection.IntersectWith(this.entries.Select(item => item.Path));
            if (selectionAnchor is not null && !this.entries.Any(item => PathEquals(item.Path, selectionAnchor)))
                selectionAnchor = null;
        }
        if (surface != FloatingShelfSurface.Indicator && (contentsChanged || modeChanged)) thumbnails.Keep(this.entries);
        var preferences = App.Preferences.Current;
        var nextAppearance = (preferences.Mode, preferences.Palette, preferences.Language, NativeWindowChrome.IsHighContrastEnabled());
        if (appearance != nextAppearance)
        {
            UpdateTheme();
            rebuild = true;
        }
        if (rebuild || frame.Child is null) BuildView(preserveScroll: !modeChanged);
        UpdateStatus();
        float newOpacity = (float)Math.Clamp(handOpacity, 0, 1);
        if (surface == FloatingShelfSurface.Hand && this.handOpacity != newOpacity)
        {
            this.handOpacity = newOpacity;
            if (window.AppWindow.IsVisible && frame.IsLoaded && !hoveringDrop) AnimateToRest();
        }
    }

    public void RefreshTheme()
    {
        if (disposed) return;
        UpdateTheme();
        BuildView(preserveScroll: true);
        UpdateStatus();
    }

    public void Show(RectInt32 bounds, bool animate = true)
    {
        if (disposed) return;
        if (animate && shown && !entering && !positioning && surface == FloatingShelfSurface.Indicator &&
            Bounds.Width != bounds.Width &&
            (left ? Bounds.X == bounds.X : Bounds.X + Bounds.Width == bounds.X + bounds.Width) &&
            Math.Abs(Bounds.Y - bounds.Y) <= Math.Abs(Bounds.Height - bounds.Height))
        {
            ResizeIndicator(bounds);
            return;
        }
        CancelIndicatorResize();
        SetBounds(bounds);
        if (fading)
        {
            fading = false;
            frame.IsHitTestVisible = true;
            AnimateToRest();
        }
        if (!window.AppWindow.IsVisible)
        {
            entering = true;
            skipEntranceAnimation = !animate;
            window.AppWindow.Show(activateWindow: false);
            shown = true;
        }
        if (frame.IsLoaded) PlayEntrance();
    }

    public void FadeOut(Action completed)
    {
        if (disposed || fading) return;
        fading = true;
        frame.IsHitTestVisible = false;
        Animate(0, 1, fromOpacity: null, slide: 0, completed);
    }

    private void PlayEntrance()
    {
        if (disposed || fading || !entering || !window.AppWindow.IsVisible) return;
        entering = false;
        if (skipEntranceAnimation)
        {
            skipEntranceAnimation = false;
            AnimateToRest();
        }
        else
        {
            float distance = surface switch
            {
                FloatingShelfSurface.Expanded => 56,
                FloatingShelfSurface.Dock => 32,
                FloatingShelfSurface.Indicator => 4,
                _ => 0
            };
            Animate(RestOpacity, RestScale, surface == FloatingShelfSurface.Indicator ? .55f : 0, left ? -distance : distance);
        }
    }

    private float RestOpacity => surface == FloatingShelfSurface.Hand && !hoveringDrop ? handOpacity : 1;
    private float RestScale => surface == FloatingShelfSurface.Hand && RestOpacity < 1 ? 0.96f : 1;

    private void AnimateToRest() => Animate(RestOpacity, RestScale, fromOpacity: null, slide: 0);

    private void Animate(float opacity, float scale, float? fromOpacity, float slide, Action? completed = null)
    {
        int revision = ++animationVersion;
        if (!frame.IsLoaded)
        {
            frame.Opacity = opacity;
            completed?.Invoke();
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(frame);
        bool openingPanel = fromOpacity.HasValue && surface == FloatingShelfSurface.Expanded;
        // The first layout pass can still report the collapsed handle's size.
        double dpi = frame.XamlRoot.RasterizationScale;
        visual.CenterPoint = openingPanel
            ? new(left ? 0 : (float)(Bounds.Width / dpi), (float)(Bounds.Height / dpi / 2), 0)
            : new((float)frame.ActualWidth / 2, (float)frame.ActualHeight / 2, 0);
        var targetScale = new Vector3(scale, scale, 1);
        if (!WorkspaceMotion.Enabled)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Scale");
            visual.StopAnimation("Translation");
            visual.Opacity = opacity;
            visual.Scale = targetScale;
            frame.Translation = Vector3.Zero;
            completed?.Invoke();
            return;
        }

        ElementCompositionPreview.SetIsTranslationEnabled(frame, true);
        var compositor = visual.Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new(0.22f, 1), new(0.36f, 1));
        var duration = TimeSpan.FromMilliseconds(openingPanel ? 230 : 120);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        if (fromOpacity is float start) fade.InsertKeyFrame(0, start);
        fade.InsertKeyFrame(1, opacity, easing);
        fade.Duration = TimeSpan.FromMilliseconds(120);
        var zoom = compositor.CreateVector3KeyFrameAnimation();
        if (openingPanel)
        {
            zoom.InsertKeyFrame(0, new(.91f, .965f, 1));
            zoom.InsertKeyFrame(.74f, new(1.008f, 1.004f, 1), easing);
        }
        if (fromOpacity is not null && surface == FloatingShelfSurface.Hand) zoom.InsertKeyFrame(0, new(0.96f, 0.96f, 1));
        zoom.InsertKeyFrame(1, targetScale, easing);
        zoom.Duration = duration;
        var batch = completed is null ? null : compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        if (batch is not null) batch.Completed += (_, _) =>
        {
            batch.Dispose();
            if (!disposed && revision == animationVersion) completed?.Invoke();
        };
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Scale", zoom);
        if (slide != 0)
        {
            var movement = compositor.CreateVector3KeyFrameAnimation();
            movement.InsertKeyFrame(0, new(slide, 0, 0));
            movement.InsertKeyFrame(1, Vector3.Zero, easing);
            movement.Duration = duration;
            visual.StartAnimation("Translation", movement);
        }
        else
        {
            visual.StopAnimation("Translation");
            frame.Translation = Vector3.Zero;
        }
        batch?.End();
    }

    private void UpdateTheme()
    {
        var settings = App.Preferences.Current;
        appearance = (settings.Mode, settings.Palette, settings.Language, NativeWindowChrome.IsHighContrastEnabled());
        window.Title = T("悬浮文件筐", "Floating File Shelf");
        theme = WorkspaceMaterials.IsActiveLightTheme(settings) ? ElementTheme.Light : ElementTheme.Dark;
        frame.RequestedTheme = theme;
        brushes.Clear();
        NativeWindowChrome.SetDwmDarkMode(Hwnd, theme == ElementTheme.Dark);
    }

    private Brush Brush(string key)
    {
        if (brushes.TryGetValue(key, out var brush)) return brush;
        if (appearance?.HighContrast == true)
        {
            foreach (var dictionary in Application.Current.Resources.MergedDictionaries.Reverse())
            {
                if (dictionary.ThemeDictionaries.TryGetValue("HighContrast", out var themed) && themed is ResourceDictionary resources &&
                    resources.TryGetValue(key, out var value) && value is Brush accessibleBrush)
                    return brushes[key] = accessibleBrush;
            }
        }
        return brushes[key] = WorkspaceMaterials.ThemeBrush(theme, key);
    }

    private void RequestAction(FloatingShelfAction command, string? path = null)
    {
        // Moving/destroying a WinUI input HWND is deferred past its pointer or closing callback.
        frame.DispatcherQueue.TryEnqueue(() =>
        {
            if (disposed) return;
            interact();
            action(command, path);
        });
    }

    private static string T(string chinese, string english) => InterfaceText.Get(chinese, english);
    private static bool PathEquals(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CancelIndicatorResize();
        CancelTransfers();
        if (window.SystemBackdrop is ShelfBackdrop) window.SystemBackdrop = null;
        window.Close();
        rows.Clear();
        selection.Clear();
        entries = [];
        brushes.Clear();
    }

    private sealed class ShelfBackdrop : SystemBackdrop
    {
        private Windows.UI.Composition.Compositor? systemCompositor;
        private Windows.UI.Composition.CompositionColorBrush? transparent;

        protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
        {
            base.OnTargetConnected(target, root);
            try
            {
                // The desktop-backdrop target uses Windows Composition. WinUI's XAML visual uses Microsoft.UI.Composition.
                systemCompositor = new Windows.UI.Composition.Compositor();
                transparent = systemCompositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
                target.SystemBackdrop = transparent;
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                App.LogWarning("FloatingShelf.Backdrop", error);
            }
        }

        // The brush is permanently transparent. The default WinUI implementation tries to
        // update previously detached targets during theme changes on a re-opened shelf.
        protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root) { }

        protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
        {
            target.SystemBackdrop = null;
            transparent?.Dispose();
            transparent = null;
            systemCompositor?.Dispose();
            systemCompositor = null;
            base.OnTargetDisconnected(target);
        }
    }
}
