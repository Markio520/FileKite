using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace FileAssistant.App.Controls;

/// <summary>
/// GPU-accelerated WinUI 3 Composition motion and micro-interaction helpers.
/// All methods degrade safely when elements are unloaded or running in headless unit tests.
/// </summary>
internal static class WorkspaceMotion
{
    private static readonly Windows.UI.ViewManagement.UISettings SystemSettings = new();
    public static bool Enabled => (App.Preferences?.Current.Animations ?? true) && SystemSettings.AnimationsEnabled;

    // A cached operation panel can be loaded multiple times with the same buttons.
    private static readonly ConditionalWeakTable<FrameworkElement, object> tactileElements = new();
    private static readonly ConditionalWeakTable<FrameworkElement, object> hoverElements = new();
    private static readonly ConditionalWeakTable<object, DispatcherQueueTimer> activeWidthTimers = new();
    private static readonly object attached = new();
    public static void PlayStageEntrance(UIElement? element, int direction = 1)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(fe, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var offsetAnim = compositor.CreateVector3KeyFrameAnimation();
            offsetAnim.InsertKeyFrame(0f, new Vector3(0f, direction >= 0 ? 9f : -9f, 0f));
            offsetAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
            offsetAnim.Duration = TimeSpan.FromMilliseconds(185);

            var fadeAnim = compositor.CreateScalarKeyFrameAnimation();
            fadeAnim.InsertKeyFrame(0f, 0.08f);
            fadeAnim.InsertKeyFrame(1f, 1f, ease);
            fadeAnim.Duration = TimeSpan.FromMilliseconds(185);

            visual.StartAnimation("Translation", offsetAnim);
            visual.StartAnimation("Opacity", fadeAnim);
        }
        catch (Exception) { }
    }

    public static void PlayThemeCrossfade(UIElement? element)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0.84f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(220);
            visual.StartAnimation("Opacity", fade);
        }
        catch (Exception) { }
    }

    public static void SetOrAnimateRotation(UIElement? element, float targetDegrees, bool animate, int durationMs = 240)
    {
        if (element is not FrameworkElement fe) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            EnsureIconCenterPoint(fe, visual);
            if (!animate || !Enabled || !fe.IsLoaded)
            {
                visual.StopAnimation("RotationAngleInDegrees");
                visual.RotationAngleInDegrees = targetDegrees;
                return;
            }
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
            var rot = compositor.CreateScalarKeyFrameAnimation();
            rot.InsertKeyFrame(1f, targetDegrees, ease);
            rot.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("RotationAngleInDegrees", rot);
        }
        catch (Exception) { }
    }

    public static void PlayIconFlip90(UIElement? element, bool clockwise, int durationMs = 300)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            EnsureIconCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var rot = compositor.CreateScalarKeyFrameAnimation();
            rot.InsertKeyFrame(0f, clockwise ? -90f : 90f);
            rot.InsertKeyFrame(1f, 0f, ease);
            rot.Duration = TimeSpan.FromMilliseconds(durationMs);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.82f, 0.82f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(durationMs);

            visual.StartAnimation("RotationAngleInDegrees", rot);
            visual.StartAnimation("Scale", scale);
        }
        catch (Exception) { }
    }

    public static void PlayIconSwapSpin(UIElement? element, int durationMs = 380)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            EnsureIconCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var rot = compositor.CreateScalarKeyFrameAnimation();
            rot.InsertKeyFrame(0f, -180f);
            rot.InsertKeyFrame(1f, 0f, ease);
            rot.Duration = TimeSpan.FromMilliseconds(durationMs);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.68f, 0.68f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(durationMs);

            visual.StartAnimation("RotationAngleInDegrees", rot);
            visual.StartAnimation("Scale", scale);
        }
        catch (Exception) { }
    }

    public static void PlaySpinOnce(UIElement? element, float degrees = 360f, int durationMs = 440)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            EnsureIconCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var rot = compositor.CreateScalarKeyFrameAnimation();
            rot.InsertKeyFrame(0f, 0f);
            rot.InsertKeyFrame(1f, degrees, ease);
            rot.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("RotationAngleInDegrees", rot);
        }
        catch (Exception) { }
    }

    private static void EnsureIconCenterPoint(FrameworkElement fe, Microsoft.UI.Composition.Visual visual)
    {
        var w = fe.ActualWidth > 0 ? (float)fe.ActualWidth : 14f;
        var h = fe.ActualHeight > 0 ? (float)fe.ActualHeight : 14f;
        visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);
    }

    public static void PlayCascadeItemEntrance(UIElement? container, int index)
    {
        if (!Enabled || container is not FrameworkElement fe || index < 0 || index >= 12) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(fe, true);
            var visual = ElementCompositionPreview.GetElementVisual(container);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
            var delay = TimeSpan.FromMilliseconds(Math.Min(index, 10) * 18);

            visual.Opacity = 0f;
            var offset = compositor.CreateVector3KeyFrameAnimation();
            offset.InsertKeyFrame(0f, new Vector3(0f, 10f, 0f));
            offset.InsertKeyFrame(1f, Vector3.Zero, ease);
            offset.DelayTime = delay;
            offset.Duration = TimeSpan.FromMilliseconds(210);

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.DelayTime = delay;
            fade.Duration = TimeSpan.FromMilliseconds(210);

            visual.StartAnimation("Translation", offset);
            visual.StartAnimation("Opacity", fade);
        }
        catch (Exception) { }
    }

    public static void PlayPopBounce(UIElement? element, float peakScale = 1.18f)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            UpdateCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 1.25f), new Vector2(0.32f, 1f));

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.86f, 0.86f, 1f));
            scale.InsertKeyFrame(0.55f, new Vector3(peakScale, peakScale, 1f), ease);
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(230);
            visual.StartAnimation("Scale", scale);
        }
        catch (Exception) { }
    }

    public static void AnimateScale(UIElement? element, float targetScale, int durationMs = 150)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            UpdateCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var anim = compositor.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(1f, new Vector3(targetScale, targetScale, 1f), ease);
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Scale", anim);
        }
        catch (Exception) { }
    }

    public static void AttachTactilePress(UIElement? element, float pressedScale = 0.968f)
    {
        if (element is not FrameworkElement fe || !tactileElements.TryAdd(fe, attached)) return;
        fe.SizeChanged += (_, _) =>
        {
            try { UpdateCenterPoint(fe, ElementCompositionPreview.GetElementVisual(fe)); } catch (Exception) { }
        };
        fe.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => AnimateScale(fe, pressedScale, 95)), handledEventsToo: true);
        fe.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => AnimateScale(fe, 1f, 175)), handledEventsToo: true);
        fe.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => AnimateScale(fe, 1f, 160)), handledEventsToo: true);
        fe.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => AnimateScale(fe, 1f, 160)), handledEventsToo: true);
    }

    public static void AttachButtonsInSubtree(DependencyObject? root, float pressedScale = 0.97f)
    {
        if (root is null) return;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase btn)
                AttachTactilePress(btn, pressedScale);
            else
                AttachButtonsInSubtree(child, pressedScale);
        }
    }

    public static void AttachHoverLift(UIElement? element, float liftY = -2.5f)
    {
        // Virtualized file tiles reuse the same container on each scroll.
        if (element is not FrameworkElement fe || !hoverElements.TryAdd(fe, attached)) return;
        ElementCompositionPreview.SetIsTranslationEnabled(fe, true);
        fe.PointerEntered += (_, _) => AnimateTranslationY(fe, liftY, 170);
        fe.PointerExited += (_, _) => AnimateTranslationY(fe, 0f, 180);
    }

    public static void AnimateTranslationY(UIElement? element, float targetY, int durationMs = 170)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(fe, true);
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(1f, targetY, ease);
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Translation.Y", anim);
        }
        catch (Exception) { }
    }

    public static void AnimateSpringIsland(FrameworkElement? island, bool show)
    {
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (island is null || island.Visibility == visibility) return;
        try
        {
            Microsoft.UI.Composition.CompositionAnimationGroup? group = null;
            if (Enabled && island.IsLoaded)
            {
                ElementCompositionPreview.SetIsTranslationEnabled(island, true);
                var visual = ElementCompositionPreview.GetElementVisual(island);
                UpdateCenterPoint(island, visual);
                var compositor = visual.Compositor;
                group = compositor.CreateAnimationGroup();
                var ease = show
                    ? compositor.CreateCubicBezierEasingFunction(new Vector2(0.18f, 1.24f), new Vector2(0.32f, 1f))
                    : compositor.CreateCubicBezierEasingFunction(new Vector2(0.32f, 0f), new Vector2(0.67f, 0f));
                var lift = compositor.CreateScalarKeyFrameAnimation();
                lift.Target = "Translation.Y";
                lift.InsertKeyFrame(0f, show ? 24f : 0f);
                lift.InsertKeyFrame(1f, show ? 0f : 18f, ease);
                lift.Duration = TimeSpan.FromMilliseconds(show ? 260 : 160);
                group.Add(lift);

                if (show)
                {
                    var scale = compositor.CreateVector3KeyFrameAnimation();
                    scale.Target = "Scale";
                    scale.InsertKeyFrame(0f, new Vector3(0.92f, 0.92f, 1f));
                    scale.InsertKeyFrame(1f, Vector3.One, ease);
                    scale.Duration = lift.Duration;
                    group.Add(scale);
                }

                var fade = compositor.CreateScalarKeyFrameAnimation();
                fade.Target = "Opacity";
                fade.InsertKeyFrame(0f, show ? 0f : 1f);
                fade.InsertKeyFrame(1f, show ? 1f : 0f);
                fade.Duration = TimeSpan.FromMilliseconds(show ? 180 : 150);
                group.Add(fade);
            }
            // XAML owns visibility and can interrupt a pending hide as soon as the user reselects.
            if (show) ElementCompositionPreview.SetImplicitShowAnimation(island, group);
            else ElementCompositionPreview.SetImplicitHideAnimation(island, group);
        }
        catch (System.Runtime.InteropServices.COMException) { }
        island.Visibility = visibility;
    }

    public static void AnimateTreemapDrill(UIElement? element, bool zoomIn)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            UpdateCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var scale = compositor.CreateVector3KeyFrameAnimation();
            var start = zoomIn ? 0.94f : 1.05f;
            scale.InsertKeyFrame(0f, new Vector3(start, start, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(220);

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0.28f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(200);

            visual.StartAnimation("Scale", scale);
            visual.StartAnimation("Opacity", fade);
        }
        catch (Exception) { }
    }

    public static void AnimateFadeIn(UIElement? element, int durationMs = 200)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Opacity", fade);
        }
        catch (Exception) { }
    }

    public static void PlayFadeScaleSettle(UIElement? element, int durationMs = 180)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            UpdateCenterPoint(fe, visual);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(durationMs);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.965f, 0.965f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(durationMs);

            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Scale", scale);
        }
        catch (Exception) { }
    }

    public static void PlayWheelPageTurn(UIElement? ring, UIElement? hub, int direction, int durationMs = 260)
    {
        if (!Enabled || ring is not FrameworkElement ringFe || !ringFe.IsLoaded) return;
        try
        {
            var ringVisual = ElementCompositionPreview.GetElementVisual(ringFe);
            UpdateCenterPoint(ringFe, ringVisual);
            var compositor = ringVisual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.30f, 1f));

            var rot = compositor.CreateScalarKeyFrameAnimation();
            rot.InsertKeyFrame(0f, direction >= 0 ? -22f : 22f);
            rot.InsertKeyFrame(1f, 0f, ease);
            rot.Duration = TimeSpan.FromMilliseconds(durationMs);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(0.91f, 0.91f, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, ease);
            scale.Duration = TimeSpan.FromMilliseconds(durationMs);

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0.22f);
            fade.InsertKeyFrame(1f, 1f, ease);
            fade.Duration = TimeSpan.FromMilliseconds((int)(durationMs * 0.78));

            ringVisual.StartAnimation("RotationAngleInDegrees", rot);
            ringVisual.StartAnimation("Scale", scale);
            ringVisual.StartAnimation("Opacity", fade);

            if (hub is FrameworkElement hubFe && hubFe.IsLoaded)
            {
                var hubVisual = ElementCompositionPreview.GetElementVisual(hubFe);
                UpdateCenterPoint(hubFe, hubVisual);
                var pulse = compositor.CreateVector3KeyFrameAnimation();
                pulse.InsertKeyFrame(0f, Vector3.One);
                pulse.InsertKeyFrame(0.32f, new Vector3(0.955f, 0.955f, 1f), ease);
                pulse.InsertKeyFrame(1f, Vector3.One, ease);
                pulse.Duration = TimeSpan.FromMilliseconds(210);
                hubVisual.StartAnimation("Scale", pulse);
            }
        }
        catch (Exception) { }
    }

    public static void PlayHorizontalShake(UIElement? element, int durationMs = 340)
    {
        if (!Enabled || element is not FrameworkElement fe || !fe.IsLoaded) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(fe, true);
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            var compositor = visual.Compositor;
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0f, 0f);
            anim.InsertKeyFrame(0.2f, -4.5f);
            anim.InsertKeyFrame(0.45f, 4.5f);
            anim.InsertKeyFrame(0.7f, -2.5f);
            anim.InsertKeyFrame(0.88f, 2f);
            anim.InsertKeyFrame(1f, 0f);
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Translation.X", anim);
        }
        catch (Exception) { }
    }

    public static void AnimateGlideY(UIElement? element, float targetY, int durationMs = 190)
    {
        if (element is not FrameworkElement fe) return;
        try
        {
            ElementCompositionPreview.SetIsTranslationEnabled(fe, true);
            var visual = ElementCompositionPreview.GetElementVisual(fe);
            if (!Enabled || !fe.IsLoaded)
            {
                visual.StopAnimation("Translation.Y");
                fe.Translation = new Vector3(0f, targetY, 0f);
                return;
            }
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(1f, targetY, ease);
            anim.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Translation.Y", anim);
        }
        catch (Exception) { }
    }

    private sealed class CopyButtonState
    {
        public object? OriginalContent;
        public Microsoft.UI.Xaml.Media.Brush? OriginalBackground;
        public Microsoft.UI.Xaml.Media.Brush? OriginalBorder;
        public Microsoft.UI.Xaml.Media.Brush? OriginalForeground;
        public DispatcherQueueTimer? Timer;
    }

    private static readonly ConditionalWeakTable<Button, CopyButtonState> copyButtonStates = new();

    public static readonly DependencyProperty DiffFlashKeyProperty = DependencyProperty.RegisterAttached(
        "DiffFlashKey", typeof(string), typeof(WorkspaceMotion),
        new PropertyMetadata(null, OnDiffFlashKeyChanged));

    public static string? GetDiffFlashKey(DependencyObject obj) => (string?)obj.GetValue(DiffFlashKeyProperty);
    public static void SetDiffFlashKey(DependencyObject obj, string? value) => obj.SetValue(DiffFlashKeyProperty, value);

    private static void OnDiffFlashKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (!Enabled || d is not Border border || !border.IsLoaded) return;
        if (e.OldValue is not string oldStr || string.IsNullOrEmpty(oldStr) || e.NewValue is not string newStr || string.IsNullOrEmpty(newStr) || oldStr == newStr) return;
        bool light = border.ActualTheme == ElementTheme.Light;
        var baseColor = light ? Windows.UI.Color.FromArgb(46, 0x28, 0x70, 0x46) : Windows.UI.Color.FromArgb(56, 0x8C, 0xE0, 0xAE);
        var brush = new Microsoft.UI.Xaml.Media.SolidColorBrush(baseColor);
        border.Background = brush;
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 1d, To = 0d, Duration = TimeSpan.FromMilliseconds(460),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, brush);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        sb.Children.Add(anim);
        sb.Completed += (_, _) => { if (ReferenceEquals(border.Background, brush)) border.Background = null; };
        sb.Begin();
    }

    public static readonly DependencyProperty ConflictShakeKeyProperty = DependencyProperty.RegisterAttached(
        "ConflictShakeKey", typeof(Visibility), typeof(WorkspaceMotion),
        new PropertyMetadata(Visibility.Collapsed, OnConflictShakeKeyChanged));

    public static Visibility GetConflictShakeKey(DependencyObject obj) => (Visibility)obj.GetValue(ConflictShakeKeyProperty);
    public static void SetConflictShakeKey(DependencyObject obj, Visibility value) => obj.SetValue(ConflictShakeKeyProperty, value);

    private static void OnConflictShakeKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (!Enabled || d is not FrameworkElement fe || !fe.IsLoaded) return;
        if (e.OldValue is Visibility.Collapsed && e.NewValue is Visibility.Visible)
            PlayHorizontalShake(fe);
    }

    /// <summary>
    /// In-place emerald checkmark morph for "复制路径" buttons (auto-reverts after 1.45s).
    /// </summary>
    public static void FlashCopied(Button? button, string? copiedText = null)
    {
        if (button is null || button.DispatcherQueue is not { } queue) return;
        if (!copyButtonStates.TryGetValue(button, out var state))
        {
            state = new CopyButtonState
            {
                OriginalContent = button.Content,
                OriginalBackground = button.Background,
                OriginalBorder = button.BorderBrush,
                OriginalForeground = button.Foreground
            };
            copyButtonStates.Add(button, state);
        }
        state.Timer?.Stop();

        bool light = button.ActualTheme == ElementTheme.Light;
        var okColor = light ? Windows.UI.Color.FromArgb(255, 0x28, 0x70, 0x46) : Windows.UI.Color.FromArgb(255, 0x8C, 0xE0, 0xAE);
        var okSoft = Windows.UI.Color.FromArgb(light ? (byte)32 : (byte)38, okColor.R, okColor.G, okColor.B);
        var okBorder = Windows.UI.Color.FromArgb(light ? (byte)78 : (byte)90, okColor.R, okColor.G, okColor.B);
        var okBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(okColor);

        var checkPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            Width = 11,
            Height = 9,
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            Data = (Microsoft.UI.Xaml.Media.Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
                typeof(Microsoft.UI.Xaml.Media.Geometry), "M 1,4.6 L 4.0,7.6 L 10.0,1.2"),
            Stroke = okBrush,
            StrokeThickness = 1.8,
            StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Round,
            StrokeLineJoin = Microsoft.UI.Xaml.Media.PenLineJoin.Round,
            VerticalAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock
        {
            Text = copiedText ?? Features.Settings.InterfaceText.Get("已复制", "Copied"),
            Foreground = okBrush,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        panel.Children.Add(checkPath);
        panel.Children.Add(label);

        button.Content = panel;
        button.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(okSoft);
        button.BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(okBorder);
        button.Foreground = okBrush;
        PlayPopBounce(checkPath, 1.22f);

        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1450);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            button.Content = state.OriginalContent;
            button.Background = state.OriginalBackground;
            button.BorderBrush = state.OriginalBorder;
            button.Foreground = state.OriginalForeground;
        };
        state.Timer = timer;
        timer.Start();
    }

    public static void CancelWidthAnimation(object? tokenOwner)
    {
        if (tokenOwner is null) return;
        if (activeWidthTimers.TryGetValue(tokenOwner, out var existing))
        {
            existing.Stop();
            activeWidthTimers.Remove(tokenOwner);
        }
    }

    public static void AnimateWidth(DispatcherQueue? queue, double from, double to, double durationMs, Action<double> step, Action? completed = null) =>
        AnimateWidth(queue, tokenOwner: null, from, to, durationMs, step, completed);

    public static void AnimateWidth(DispatcherQueue? queue, object? tokenOwner, double from, double to, double durationMs, Action<double> step, Action? completed = null)
    {
        CancelWidthAnimation(tokenOwner);
        if (queue is null || Math.Abs(to - from) < 0.5 || !Enabled)
        {
            step(to);
            completed?.Invoke();
            return;
        }
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(8);
        timer.IsRepeating = true;
        if (tokenOwner is not null) activeWidthTimers.AddOrUpdate(tokenOwner, timer);
        var startTicks = Stopwatch.GetTimestamp();
        timer.Tick += (_, _) =>
        {
            if (tokenOwner is not null && (!activeWidthTimers.TryGetValue(tokenOwner, out var active) || !ReferenceEquals(active, timer)))
            {
                timer.Stop();
                return;
            }
            var raw = Math.Clamp(Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds / durationMs, 0, 1);
            var eased = 1.0 - Math.Pow(1.0 - raw, 4);
            step(from + (to - from) * eased);
            if (raw >= 1.0)
            {
                timer.Stop();
                if (tokenOwner is not null) activeWidthTimers.Remove(tokenOwner);
                step(to);
                completed?.Invoke();
            }
        };
        timer.Start();
    }

    /// <summary>
    /// Shared smooth width + opacity transition for left sidebar drawers (分组目录 / 创建位置 / 软件分类).
    /// Safe against rapid re-toggling and respects Windows animation accessibility settings.
    /// </summary>
    public static void AnimateSidePaneToggle(
        FrameworkElement owner,
        ColumnDefinition paneColumn,
        ColumnDefinition gapColumn,
        FrameworkElement paneSurface,
        FrameworkElement collapsedRail,
        FrameworkElement resizeHandle,
        FrameworkElement mainContent,
        bool opening,
        double expandedWidth,
        double collapsedWidth,
        Action applyRestingGeometry,
        double durationMs = 200)
    {
        var targetWidth = opening ? expandedWidth : collapsedWidth;
        var visualGap = ResizeHandle.PaneSpacing;
        var prevOverlap = gapColumn.Width.IsAbsolute && gapColumn.Width.Value > visualGap
            ? (gapColumn.Width.Value - visualGap) * 0.5
            : 0;
        var currentWidth = paneColumn.Width.IsAbsolute
            ? paneColumn.Width.Value + prevOverlap
            : (opening ? collapsedWidth : expandedWidth);

        if (!owner.IsLoaded || owner.ActualWidth <= 0 || Math.Abs(targetWidth - currentWidth) < 0.5 || !Enabled)
        {
            CancelWidthAnimation(owner);
            paneSurface.Opacity = 1;
            applyRestingGeometry();
            return;
        }

        var startGap = gapColumn.Width.IsAbsolute ? Math.Min(gapColumn.Width.Value, visualGap) : (opening && collapsedWidth <= 0 ? 0 : visualGap);
        var endGap = opening || collapsedWidth > 0 ? visualGap : 0;

        resizeHandle.Visibility = Visibility.Collapsed;
        collapsedRail.Visibility = Visibility.Collapsed;
        gapColumn.Width = new GridLength(startGap);
        Grid.SetColumn(paneSurface, 0);
        Grid.SetColumnSpan(paneSurface, 1);
        paneSurface.Margin = new Thickness(0);
        Grid.SetColumn(mainContent, 2);
        Grid.SetColumnSpan(mainContent, 1);
        mainContent.Margin = new Thickness(0);
        paneSurface.Visibility = Visibility.Visible;

        var totalDelta = targetWidth - currentWidth;
        var opacitySpan = Math.Max(1, expandedWidth - collapsedWidth);
        AnimateWidth(owner.DispatcherQueue, owner, currentWidth, targetWidth, durationMs, w =>
        {
            paneColumn.Width = new GridLength(Math.Max(0, w));
            var progress = Math.Clamp((w - currentWidth) / totalDelta, 0, 1);
            gapColumn.Width = new GridLength(Math.Max(0, startGap + (endGap - startGap) * progress));
            paneSurface.Opacity = Math.Clamp((w - collapsedWidth) / opacitySpan, 0, 1);
        }, () =>
        {
            paneSurface.Opacity = 1;
            applyRestingGeometry();
        });
    }

    public static void UpdateLeftSidePane(
        FrameworkElement owner,
        double hostActualWidth,
        ColumnDefinition paneColumn,
        ColumnDefinition gapColumn,
        FrameworkElement paneSurface,
        FrameworkElement collapsedRail,
        FrameworkElement resizeHandle,
        FrameworkElement mainContent,
        bool open,
        ref bool? lastOpen,
        double expandedWidth,
        double collapsedWidth = 48,
        bool showCollapsedRail = true)
    {
        var toggled = lastOpen is not null && lastOpen != open;
        lastOpen = open;
        var effectiveCollapsedWidth = showCollapsedRail ? collapsedWidth : 0;

        if (toggled && owner.IsLoaded && hostActualWidth > 0)
        {
            AnimateSidePaneToggle(
                owner,
                paneColumn,
                gapColumn,
                paneSurface,
                collapsedRail,
                resizeHandle,
                mainContent,
                opening: open,
                expandedWidth: expandedWidth,
                collapsedWidth: effectiveCollapsedWidth,
                applyRestingGeometry: () => ApplyLeftSidePaneRestingGeometry(
                    paneColumn, gapColumn, paneSurface, collapsedRail, resizeHandle, mainContent,
                    open, expandedWidth, effectiveCollapsedWidth, showCollapsedRail));
            return;
        }

        CancelWidthAnimation(owner);
        paneSurface.Opacity = 1;
        ApplyLeftSidePaneRestingGeometry(
            paneColumn, gapColumn, paneSurface, collapsedRail, resizeHandle, mainContent,
            open, expandedWidth, effectiveCollapsedWidth, showCollapsedRail);
    }

    public static void ApplyLeftSidePaneRestingGeometry(
        ColumnDefinition paneColumn,
        ColumnDefinition gapColumn,
        FrameworkElement paneSurface,
        FrameworkElement collapsedRail,
        FrameworkElement resizeHandle,
        FrameworkElement mainContent,
        bool open,
        double expandedWidth,
        double collapsedWidth = 48,
        bool showCollapsedRail = true)
    {
        paneSurface.Visibility = resizeHandle.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        collapsedRail.Visibility = !open && showCollapsedRail ? Visibility.Visible : Visibility.Collapsed;

        if (open)
        {
            gapColumn.Width = new GridLength(ResizeHandle.HitTargetThickness);
            paneColumn.Width = new GridLength(Math.Max(0, expandedWidth - ResizeHandle.HitTargetOverlap));
            Grid.SetColumn(paneSurface, 0);
            Grid.SetColumnSpan(paneSurface, 2);
            paneSurface.Margin = new Thickness(0, 0, ResizeHandle.HitTargetOverlap, 0);
            Grid.SetColumn(mainContent, 1);
            Grid.SetColumnSpan(mainContent, 2);
            mainContent.Margin = new Thickness(ResizeHandle.HitTargetOverlap, 0, 0, 0);
        }
        else
        {
            gapColumn.Width = new GridLength(0);
            paneColumn.Width = new GridLength(showCollapsedRail ? collapsedWidth : 0);
            Grid.SetColumn(paneSurface, 0);
            Grid.SetColumnSpan(paneSurface, 1);
            paneSurface.Margin = new Thickness(0);
            Grid.SetColumn(mainContent, 2);
            Grid.SetColumnSpan(mainContent, 1);
            mainContent.Margin = new Thickness(0);
        }
    }

    public static void AnimateRollingBytes(TextBlock? label, long targetBytes, Func<long, string> formatter, double durationMs = 420)
    {
        if (label is null) return;
        if (!Enabled || !label.IsLoaded || label.DispatcherQueue is not { } queue || targetBytes <= 0)
        {
            label.Text = formatter(targetBytes);
            return;
        }
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.IsRepeating = true;
        var startTicks = Stopwatch.GetTimestamp();
        timer.Tick += (_, _) =>
        {
            var raw = Math.Clamp(Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds / durationMs, 0, 1);
            var eased = 1.0 - Math.Pow(1.0 - raw, 3);
            var val = (long)Math.Round(targetBytes * eased);
            label.Text = formatter(val);
            if (raw >= 1.0)
            {
                timer.Stop();
                label.Text = formatter(targetBytes);
            }
        };
        timer.Start();
    }

    private sealed class AlignedInputState
    {
        public bool Applied;
        public double LeftPad;
        public double RightPad;
    }

    private static readonly ConditionalWeakTable<DependencyObject, AlignedInputState> AlignedInputRegistry = new();

    /// <summary>
    /// Ensures WinUI 3 single-line TextBox, NumberBox, ComboBox, and AutoSuggestBox controls vertically center
    /// their internal ContentElement and PlaceholderTextContentPresenter (which WinUI defaults to Top).
    /// </summary>
    public static void AlignSingleLineInputs(DependencyObject? root)
    {
        if (root is null) return;
        if (root is TextBox tb)
        {
            if (!tb.AcceptsReturn) AttachSingleLineCentering(tb);
            return;
        }
        if (root is NumberBox or ComboBox or AutoSuggestBox && root is FrameworkElement composite)
        {
            if (!AlignedInputRegistry.TryGetValue(composite, out var state))
            {
                state = new AlignedInputState();
                AlignedInputRegistry.Add(composite, state);
                composite.Loaded += (s, _) => { state.Applied = false; if (AlignVisualDescendants((DependencyObject)s)) state.Applied = true; };
                composite.SizeChanged += (s, _) => { if (!state.Applied && AlignVisualDescendants((DependencyObject)s)) state.Applied = true; };
            }
            if (!state.Applied && AlignVisualDescendants(composite))
                state.Applied = true;
            return;
        }

        switch (root)
        {
            case Panel panel:
                foreach (var child in panel.Children) AlignSingleLineInputs(child);
                break;
            case Border { Child: { } borderChild }:
                AlignSingleLineInputs(borderChild);
                break;
            case ScrollViewer { Content: DependencyObject scrollContent }:
                AlignSingleLineInputs(scrollContent);
                break;
            case ContentPresenter { Content: DependencyObject presenterContent }:
                AlignSingleLineInputs(presenterContent);
                break;
            case ContentControl { Content: DependencyObject controlContent }:
                AlignSingleLineInputs(controlContent);
                break;
            case UserControl uc:
                var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(uc);
                for (var i = 0; i < count; i++)
                    AlignSingleLineInputs(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(uc, i));
                break;
        }
    }

    private static bool AlignVisualDescendants(DependencyObject parent)
    {
        var any = false;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is TextBox innerTb && !innerTb.AcceptsReturn)
                any |= ApplyTextBoxVerticalCenter(innerTb);
            else
                any |= AlignVisualDescendants(child);
        }
        return any;
    }

    private static void AttachSingleLineCentering(TextBox tb)
    {
        if (!AlignedInputRegistry.TryGetValue(tb, out var state))
        {
            state = new AlignedInputState();
            AlignedInputRegistry.Add(tb, state);
            tb.Loaded += (s, _) =>
            {
                var box = (TextBox)s;
                if (ApplyTextBoxVerticalCenter(box))
                {
                    state.Applied = true;
                    state.LeftPad = box.Padding.Left;
                    state.RightPad = box.Padding.Right;
                }
            };
            tb.SizeChanged += (s, _) =>
            {
                var box = (TextBox)s;
                if (state.Applied && state.LeftPad == box.Padding.Left && state.RightPad == box.Padding.Right)
                    return;
                if (ApplyTextBoxVerticalCenter(box))
                {
                    state.Applied = true;
                    state.LeftPad = box.Padding.Left;
                    state.RightPad = box.Padding.Right;
                }
            };
        }
        if (state.Applied && state.LeftPad == tb.Padding.Left && state.RightPad == tb.Padding.Right)
            return;
        if (ApplyTextBoxVerticalCenter(tb))
        {
            state.Applied = true;
            state.LeftPad = tb.Padding.Left;
            state.RightPad = tb.Padding.Right;
        }
    }

    private static bool ApplyTextBoxVerticalCenter(TextBox tb)
    {
        if (tb.AcceptsReturn || Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(tb) == 0) return false;
        return CenterTextBoxTemplateParts(tb, tb.Padding.Left, tb.Padding.Right);
    }

    private static bool CenterTextBoxTemplateParts(DependencyObject node, double leftPad, double rightPad)
    {
        var found = false;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i);
            if (child is ScrollViewer { Name: "ContentElement" } scroller)
            {
                scroller.VerticalAlignment = VerticalAlignment.Center;
                scroller.Margin = new Thickness(0);
                scroller.Padding = new Thickness(leftPad, 0, rightPad, 0);
                found = true;
            }
            else if (child is TextBlock { Name: "PlaceholderTextContentPresenter" } placeholderTb)
            {
                placeholderTb.VerticalAlignment = VerticalAlignment.Center;
                placeholderTb.Margin = new Thickness(0);
                placeholderTb.Padding = new Thickness(leftPad, 0, rightPad, 0);
                found = true;
            }
            else if (child is ContentControl { Name: "PlaceholderTextContentPresenter" } placeholderCc)
            {
                placeholderCc.VerticalAlignment = VerticalAlignment.Center;
                placeholderCc.VerticalContentAlignment = VerticalAlignment.Center;
                placeholderCc.Margin = new Thickness(0);
                placeholderCc.Padding = new Thickness(leftPad, 0, rightPad, 0);
                found = true;
            }
            else
            {
                found |= CenterTextBoxTemplateParts(child, leftPad, rightPad);
            }
        }
        return found;
    }

    private static void UpdateCenterPoint(FrameworkElement fe, Microsoft.UI.Composition.Visual visual)
    {
        if (fe.ActualWidth > 0 && fe.ActualHeight > 0)
            visual.CenterPoint = new Vector3((float)(fe.ActualWidth * 0.5), (float)(fe.ActualHeight * 0.5), 0f);
    }
}
