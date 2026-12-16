using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace FileAssistant.App.Features.Workspace;

public sealed partial class WorkspacePage
{
    private void UpdateSlidingIndicators(bool animate)
    {
        if (!IsLoaded) return;
        var leftTarget = new[] { LeftWorkspaceNav, LeftSearchNav, LeftConversionNav, LeftNamingNav, LeftCopyNav, LeftSpaceNav, LeftDuplicateNav, LeftCleanupNav, LeftOutputsNav }
            .FirstOrDefault(b => Equals(b.Tag, currentPage));
        var topTarget = new[] { TopWorkspaceNav, TopSearchNav, TopConversionNav, TopNamingNav, TopCopyNav, TopSpaceNav, TopDuplicateNav, TopCleanupNav }
            .FirstOrDefault(b => Equals(b.Tag, currentPage));

        LeftSlidingPill.Opacity = leftTarget is not null && leftTarget.ActualHeight > 0 ? 1 : 0;
        OutputIndicator.Visibility = currentPage == "outputs" ? Visibility.Visible : Visibility.Collapsed;
        FrameworkElement? visibleTarget = topTarget?.Visibility == Visibility.Collapsed ? TopOverflow : topTarget;
        TopSlidingBar.Opacity = visibleTarget is not null && visibleTarget.ActualWidth > 0 ? 1 : 0;

        var nextLeftY = toLeftIndicatorY;
        if (leftTarget is not null && leftTarget.ActualHeight > 0)
        {
            var pt = leftTarget.TransformToVisual(LeftIndicatorLayer).TransformPoint(new Point(0, 0));
            nextLeftY = pt.Y + (leftTarget.ActualHeight - LeftSlidingPill.Height) * 0.5;
            if (leftTarget != LeftOutputsNav && (nextLeftY < 0 || nextLeftY + LeftSlidingPill.Height > LeftNavigationScroll.ActualHeight))
                LeftSlidingPill.Opacity = 0;
        }

        var nextTopX = toTopIndicatorX;
        var nextTopW = Math.Max(14, toTopIndicatorW);
        if (visibleTarget is not null && visibleTarget.ActualWidth > 0)
        {
            var pt = visibleTarget.TransformToVisual(TopMainNavigation).TransformPoint(new Point(0, 0));
            nextTopW = Math.Clamp(visibleTarget.ActualWidth * 0.36, 14, 26);
            nextTopX = pt.X + (visibleTarget.ActualWidth - nextTopW) * 0.5;
        }

        if (!animate || !WorkspaceMotion.Enabled)
        {
            indicatorTimer.Stop();
            LeftSlidingTransform.Y = fromLeftIndicatorY = toLeftIndicatorY = nextLeftY;
            TopSlidingTransform.X = fromTopIndicatorX = toTopIndicatorX = nextTopX;
            TopSlidingBar.Width = fromTopIndicatorW = toTopIndicatorW = nextTopW;
            return;
        }

        fromLeftIndicatorY = LeftSlidingTransform.Y;
        toLeftIndicatorY = nextLeftY;
        fromTopIndicatorX = TopSlidingTransform.X;
        toTopIndicatorX = nextTopX;
        fromTopIndicatorW = TopSlidingBar.Width > 0 ? TopSlidingBar.Width : nextTopW;
        toTopIndicatorW = nextTopW;
        indicatorStartTicks = Stopwatch.GetTimestamp();
        indicatorTimer.Start();
    }

    private void IndicatorTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        var raw = Math.Clamp(Stopwatch.GetElapsedTime(indicatorStartTicks).TotalMilliseconds / 220.0, 0, 1);
        // Subtle spring overshoot curve
        var t = raw - 1.0;
        var eased = 1.0 + 2.1 * t * t * t + 1.1 * t * t;
        LeftSlidingTransform.Y = Lerp(fromLeftIndicatorY, toLeftIndicatorY, eased);
        TopSlidingTransform.X = Lerp(fromTopIndicatorX, toTopIndicatorX, eased);
        TopSlidingBar.Width = Math.Max(8, Lerp(fromTopIndicatorW, toTopIndicatorW, Math.Clamp(eased, 0, 1.1)));
        if (raw >= 1.0)
        {
            indicatorTimer.Stop();
            LeftSlidingTransform.Y = toLeftIndicatorY;
            TopSlidingTransform.X = toTopIndicatorX;
            TopSlidingBar.Width = toTopIndicatorW;
        }
    }

    public void ToggleLeftRail()
    {
        if (Appearance.Navigation == NavigationPlacement.Top) return;
        if (modeBatch is not null) UpdateNavigationLayout(animate: false);
        var wasCompact = IsLeftRailCompact();
        var nextCompact = !wasCompact;
        userLeftRailCollapsed = nextCompact;
        AnimateLeftRailWidth(nextCompact);
    }

    private bool IsLeftRailCompact() => userLeftRailCollapsed ?? (ActualWidth > 0 && ActualWidth < 980);

    internal void ApplyBrand(Core.Settings.AppSettings settings)
    {
        AppIconAssets.SetImage(TitleBarAppIcon, settings.AppIcon);
        ToolTipService.SetToolTip(TitleBarAppIcon, InterfaceText.Brand);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(TitleBarAppIcon, InterfaceText.Brand);
        TitleBarBrandSubtitle.Visibility = InterfaceText.Get("FileKite", "", settings.Language).Length == 0
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyTopResponsiveChrome()
    {
        var compactBrand = Appearance.Navigation == NavigationPlacement.Top && ActualWidth is > 0 and < 1180;
        TitleBarBrandLockup.Visibility = compactBrand ? Visibility.Collapsed : Visibility.Visible;
        TitleBarCompactBrand.Visibility = compactBrand ? Visibility.Visible : Visibility.Collapsed;
        var budget = ActualWidth - (InterfaceText.IsEnglish ? 515 : 477);
        var buttons = TopMainNavigation.Children.OfType<ToggleButton>().ToArray();
        var shown = 0;
        foreach (var button in buttons)
        {
            if (button.Content is StackPanel panel && panel.Children.FirstOrDefault() is FontIcon icon)
                icon.Visibility = compactBrand ? Visibility.Collapsed : Visibility.Visible;
            button.Visibility = Visibility.Visible;
            button.Measure(new Size(double.PositiveInfinity, 40));
            budget -= button.DesiredSize.Width + 5;
            if (shown > 0 && budget < 0) button.Visibility = Visibility.Collapsed;
            else shown++;
        }
        TopOverflow.Visibility = shown < buttons.Length ? Visibility.Visible : Visibility.Collapsed;
        int position = 0;
        foreach (var child in TopMainNavigation.Children)
        {
            if (child is ToggleButton) position++;
            if (child is Border line) line.Visibility = position < shown ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void TopOverflow_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["ActionDropDownPresenterStyle"] };
        foreach (var tab in TopMainNavigation.Children.OfType<ToggleButton>().Where(b => b.Visibility == Visibility.Collapsed))
        {
            var item = new MenuFlyoutItem
            {
                Text = Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(tab),
                RequestedTheme = ActualTheme,
                Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"]
            };
            item.Click += (_, _) => NavigateTo((string)tab.Tag);
            menu.Items.Add(item);
        }
        menu.ShowAt(TopOverflow);
    }

    private void ApplyTitleBarModeChrome(bool topMode)
    {
        NavModeGlyph.Glyph = topMode ? "\uE745" : "\uE8A9";
        Controls.WorkspaceLocalization.SetTip(NavModeToggleButton, topMode ? "切换回左侧工作区导航" : "切换为单行融合顶栏");
    }

    private void ApplyLeftRailLabels(bool compact, double labelOpacity = 1.0)
    {
        var labelVisibility = compact ? Visibility.Collapsed : Visibility.Visible;
        LeftWorkspaceHeaderTitle.Visibility = labelVisibility;
        LeftGroupCollect.Visibility = labelVisibility;
        LeftGroupProcess.Visibility = labelVisibility;
        LeftGroupSystem.Visibility = labelVisibility;
        LeftWorkspaceHeaderTitle.Opacity = LeftGroupCollect.Opacity = LeftGroupProcess.Opacity = LeftGroupSystem.Opacity = labelOpacity;

        LeftWorkspaceHeader.Padding = compact ? new Thickness(0, 2, 0, 2) : new Thickness(10, 2, 2, 2);
        LeftWorkspaceHeader.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(RailCollapseButton, compact ? 0 : 1);
        Grid.SetColumnSpan(RailCollapseButton, compact ? 2 : 1);
        RailCollapseButton.HorizontalAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        Controls.WorkspaceLocalization.SetTip(RailCollapseButton, compact ? "展开工作区侧栏" : "收起工作区侧栏");

        foreach (var button in new ButtonBase[] { LeftWorkspaceNav, LeftSearchNav, LeftConversionNav, LeftNamingNav, LeftCopyNav, LeftSpaceNav, LeftDuplicateNav, LeftCleanupNav, LeftOutputsNav, LeftTasksButton })
        {
            button.Padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(10, 6, 10, 6);
            button.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            if (button.Content is Grid row)
            {
                foreach (var child in row.Children.OfType<FrameworkElement>().Where(el => Equals(el.Tag, "RailLabel")))
                {
                    child.Visibility = labelVisibility;
                    child.Opacity = labelOpacity;
                }
            }
        }
    }

    private double DefaultExpandedRailWidth => InterfaceText.IsEnglish ? EnglishExpandedRailWidth : ExpandedRailWidth;

    private double AvailableExpandedRailWidth
        => ActualWidth > 0 ? Math.Clamp(ActualWidth - 620, MinimumExpandedRailWidth, MaximumExpandedRailWidth) : MaximumExpandedRailWidth;

    private double CurrentExpandedRailWidth
        => Math.Clamp(preferredRailWidth ?? DefaultExpandedRailWidth, MinimumExpandedRailWidth, AvailableExpandedRailWidth);

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        ApplyBrand(App.Preferences.Current);
        DispatcherQueue.TryEnqueue(() => { ApplyTopResponsiveChrome(); UpdateSlidingIndicators(false); });
        if (preferredRailWidth is null && Appearance.Navigation != NavigationPlacement.Top && !IsLeftRailCompact())
        {
            ApplyRestingRailGeometry(topMode: false, compact: false);
            DispatcherQueue.TryEnqueue(() => UpdateSlidingIndicators(animate: false));
        }
    }

    private double PrepareRailForTransition()
    {
        var visualWidth = LeftNavigationColumn.Width.Value + (LeftRailHandleColumn.Width.Value > 0 ? ResizeHandle.HitTargetOverlap : 0);
        LeftRailResizeHandle.Visibility = Visibility.Collapsed;
        LeftRailHandleColumn.Width = new GridLength(0);
        LeftNavigationColumn.Width = new GridLength(Math.Max(0, visualWidth));
        Grid.SetColumn(LeftNavigationRail, 0);
        Grid.SetColumnSpan(LeftNavigationRail, 1);
        LeftNavigationRail.Margin = new Thickness(0);
        Grid.SetColumn(WorkbenchSheet, 2);
        Grid.SetColumnSpan(WorkbenchSheet, 1);
        var currentLeftMargin = WorkbenchSheet.Margin.Left == ResizeHandle.HitTargetOverlap ? 0 : WorkbenchSheet.Margin.Left;
        WorkbenchSheet.Margin = new Thickness(currentLeftMargin, 0, 8, 8);
        return visualWidth;
    }

    private void ApplyRestingRailGeometry(bool topMode, bool compact)
    {
        if (topMode || compact)
        {
            LeftRailResizeHandle.Visibility = Visibility.Collapsed;
            LeftRailHandleColumn.Width = new GridLength(0);
            LeftNavigationColumn.Width = new GridLength(topMode ? 0 : CompactRailWidth);
            Grid.SetColumn(LeftNavigationRail, 0);
            Grid.SetColumnSpan(LeftNavigationRail, 1);
            LeftNavigationRail.Margin = new Thickness(0);
            Grid.SetColumn(WorkbenchSheet, 2);
            Grid.SetColumnSpan(WorkbenchSheet, 1);
            WorkbenchSheet.Margin = topMode ? new Thickness(8, 0, 8, 8) : new Thickness(0, 0, 8, 8);
            return;
        }

        var width = CurrentExpandedRailWidth;
        LeftRailHandleColumn.Width = new GridLength(ResizeHandle.HitTargetThickness);
        LeftNavigationColumn.Width = new GridLength(Math.Max(0, width - ResizeHandle.HitTargetOverlap));
        Grid.SetColumn(LeftNavigationRail, 0);
        Grid.SetColumnSpan(LeftNavigationRail, 2);
        LeftNavigationRail.Margin = new Thickness(0, 0, ResizeHandle.HitTargetOverlap, 0);
        Grid.SetColumn(WorkbenchSheet, 1);
        Grid.SetColumnSpan(WorkbenchSheet, 2);
        WorkbenchSheet.Margin = new Thickness(ResizeHandle.HitTargetOverlap, 0, 8, 8);
        LeftRailResizeHandle.Visibility = Visibility.Visible;
    }

    private void LeftRail_ResizeRequested(object? sender, double delta)
    {
        if (Appearance.Navigation == NavigationPlacement.Top || IsLeftRailCompact() || !double.IsFinite(delta)) return;
        StopTransition();
        var current = CurrentExpandedRailWidth;
        var next = Math.Clamp(current + delta, MinimumExpandedRailWidth, AvailableExpandedRailWidth);
        if (Math.Abs(next - current) < 0.1) return;
        preferredRailWidth = next;
        ApplyRestingRailGeometry(topMode: false, compact: false);
        App.PaneWidths.SetWidth(RailWidthPreferenceKey, next);
    }

    private void LeftRail_ResetRequested(object? sender, EventArgs e)
    {
        if (Appearance.Navigation == NavigationPlacement.Top || IsLeftRailCompact()) return;
        StopTransition();
        var fromWidth = CurrentExpandedRailWidth;
        preferredRailWidth = null;
        App.PaneWidths.SetWidth(RailWidthPreferenceKey, null);
        var toWidth = CurrentExpandedRailWidth;
        if (IsLoaded && Math.Abs(toWidth - fromWidth) > 1)
        {
            PrepareRailForTransition();
            StartTransition(190,
                eased => LeftNavigationColumn.Width = new GridLength(Math.Max(0, Lerp(fromWidth, toWidth, eased))),
                () =>
                {
                    ApplyRestingRailGeometry(topMode: false, compact: false);
                    DispatcherQueue.TryEnqueue(() => UpdateSlidingIndicators(animate: false));
                });
        }
        else ApplyRestingRailGeometry(topMode: false, compact: false);
    }

    private void AnimateLeftRailWidth(bool compact)
    {
        if (!IsLoaded || !WorkspaceMotion.Enabled) { UpdateNavigationLayout(animate: false); return; }
        StopTransition();
        var fromWidth = PrepareRailForTransition();
        var toWidth = compact ? CompactRailWidth : CurrentExpandedRailWidth;
        if (!compact) ApplyLeftRailLabels(compact: false, labelOpacity: 0);

        StartTransition(210, eased =>
        {
            LeftNavigationColumn.Width = new GridLength(Lerp(fromWidth, toWidth, eased));
            if (compact)
            {
                var fade = Math.Clamp(1.0 - eased * 2.2, 0, 1);
                LeftWorkspaceHeaderTitle.Opacity = LeftGroupCollect.Opacity = LeftGroupProcess.Opacity = LeftGroupSystem.Opacity = LeftTasksLabel.Opacity = fade;
            }
            else
            {
                var fade = Math.Clamp((eased - 0.25) / 0.75, 0, 1);
                ApplyLeftRailLabels(compact: false, labelOpacity: fade);
            }
        }, () =>
        {
            ApplyRestingRailGeometry(topMode: false, compact);
            ApplyLeftRailLabels(compact, labelOpacity: 1.0);
            DispatcherQueue.TryEnqueue(() => UpdateSlidingIndicators(animate: false));
        });
    }

    private void UpdateNavigationLayout(bool animate)
    {
        if (LeftNavigationRail is null || TopIntegratedNavHost is null || WorkbenchSheet is null) return;

        var top = Appearance.Navigation == NavigationPlacement.Top;
        var compact = IsLeftRailCompact();
        var from = CurrentModePosition();
        StopTransition();
        StopModeMotion();
        ApplyTopResponsiveChrome();
        ApplyTitleBarModeChrome(top);

        var target = top ? 1f : 0f;
        if (!animate || ActualWidth <= 0 || Math.Abs(target - from) < 0.005f || !WorkspaceMotion.Enabled)
        {
            SetRestingNavigation(top, compact);
            return;
        }

        // Apply the target layout geometry ONCE upfront so ModeMotionCompleted triggers zero layout reflow,
        // and use pure GPU Translation + Opacity (no Scale text distortion or per-frame ThemeShadow recalculation).
        var railWidth = compact ? CompactRailWidth : CurrentExpandedRailWidth;
        ApplyRestingRailGeometry(top, compact);
        if (top)
        {
            LeftNavigationRail.Width = railWidth;
            LeftNavigationRail.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(LeftNavigationRail, 0);
            Grid.SetColumnSpan(LeftNavigationRail, 3);
        }
        else
        {
            LeftNavigationRail.Width = double.NaN;
            LeftNavigationRail.HorizontalAlignment = HorizontalAlignment.Stretch;
            ApplyLeftRailLabels(compact);
        }

        TopIntegratedNavHost.Visibility = TopRightQuickPod.Visibility = LeftNavigationRail.Visibility = Visibility.Visible;
        SetNavigationInput(top);
        UpdateLayout();
        UpdateSlidingIndicators(animate: false);

        var rail = ElementCompositionPreview.GetElementVisual(LeftNavigationRail);
        var nav = ElementCompositionPreview.GetElementVisual(TopIntegratedNavHost);
        var pod = ElementCompositionPreview.GetElementVisual(TopRightQuickPod);
        var compositor = rail.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
        modeFrom = from;
        modeTo = target;
        modeDurationMs = 195 * Math.Abs(target - from);
        var duration = TimeSpan.FromMilliseconds(modeDurationMs);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        modeBatch = batch;

        void Transform(UIElement element, string property, Vector3 start, Vector3 end, Vector3 rest)
        {
            var animation = compositor.CreateVector3KeyFrameAnimation();
            animation.Target = property;
            animation.InsertKeyFrame(0, start);
            animation.InsertKeyFrame(1, end, ease);
            animation.Duration = duration;
            modeTransforms.Add((element, animation, rest));
            element.StartAnimation(animation);
        }

        void Slide(UIElement element, Vector3 start, Vector3 end)
        {
            var rest = element.Translation;
            Transform(element, nameof(UIElement.Translation), rest + start, rest + end, rest);
        }

        void Scalar(CompositionObject surface, string property, float start, float end)
        {
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0, start);
            animation.InsertKeyFrame(1, end, ease);
            animation.Duration = duration;
            surface.StartAnimation(property, animation);
        }

        var delta = target - from;
        var sheetShift = (float)Math.Min(railWidth - 8, 128) * delta;
        var railTravel = (float)Math.Min(railWidth * 0.48, 72);
        Slide(WorkbenchSheet, new Vector3(sheetShift, 0, 0), Vector3.Zero);
        Slide(LeftNavigationRail, new Vector3(-railTravel * from, 0, 0), new Vector3(-railTravel * target, 0, 0));
        Slide(TopIntegratedNavHost, new Vector3(-14 * (1 - from), 0, 0), new Vector3(-14 * (1 - target), 0, 0));
        Scalar(rail, "Opacity", 1 - from, 1 - target);
        Scalar(nav, "Opacity", from, target);
        Scalar(pod, "Opacity", from, target);

        modeStart = Stopwatch.GetTimestamp();
        batch.Completed += ModeMotionCompleted;
        batch.End();
    }

    private float CurrentModePosition()
    {
        if (modeBatch is null) return TopIntegratedNavHost.Visibility == Visibility.Visible ? 1 : 0;
        var t = Math.Clamp(Stopwatch.GetElapsedTime(modeStart).TotalMilliseconds / modeDurationMs, 0, 1);
        return modeFrom + (modeTo - modeFrom) * (float)(1 - Math.Pow(1 - t, 4));
    }

    private void ModeMotionCompleted(object sender, CompositionBatchCompletedEventArgs args)
    {
        if (!Equals(sender, modeBatch)) return;
        StopModeMotion();
        SetRestingNavigation(Appearance.Navigation == NavigationPlacement.Top, IsLeftRailCompact());
    }

    private void SetNavigationInput(bool top)
    {
        TopIntegratedNavHost.IsHitTestVisible = TopRightQuickPod.IsHitTestVisible = top;
        LeftNavigationRail.IsHitTestVisible = !top;
        var buttons = AllNavigationButtons;
        var focused = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) as ButtonBase;
        foreach (var button in buttons) button.IsTabStop = button.Name.StartsWith("Top", StringComparison.Ordinal) == top;
        TopTasksButton.IsTabStop = top;
        LeftTasksButton.IsTabStop = RailCollapseButton.IsTabStop = !top;
        if (focused is null || focused.IsTabStop) return;
        if (focused is ToggleButton nav && buttons.Contains(nav))
            buttons.FirstOrDefault(button => button.IsTabStop && Equals(button.Tag, nav.Tag))?.Focus(FocusState.Programmatic);
        else if (focused == TopTasksButton || focused == LeftTasksButton)
            (top ? TopTasksButton : LeftTasksButton).Focus(FocusState.Programmatic);
        else if (focused == RailCollapseButton) NavModeToggleButton.Focus(FocusState.Programmatic);
    }

    private void SetRestingNavigation(bool top, bool compact)
    {
        LeftNavigationRail.Width = double.NaN;
        LeftNavigationRail.HorizontalAlignment = HorizontalAlignment.Stretch;
        TopIntegratedNavHost.Visibility = TopRightQuickPod.Visibility = top ? Visibility.Visible : Visibility.Collapsed;
        LeftNavigationRail.Visibility = top ? Visibility.Collapsed : Visibility.Visible;
        SetNavigationInput(top);
        ApplyRestingRailGeometry(top, compact);
        if (!top) ApplyLeftRailLabels(compact);
        DispatcherQueue.TryEnqueue(() => UpdateSlidingIndicators(animate: false));
    }

    private void StopModeMotion()
    {
        if (modeBatch is null) return;
        modeBatch.Completed -= ModeMotionCompleted;
        modeBatch = null;
        foreach (var (element, animation, rest) in modeTransforms)
        {
            element.StopAnimation(animation);
            if (animation.Target == nameof(UIElement.Translation)) element.Translation = rest;
            else element.Scale = rest;
        }
        modeTransforms.Clear();
        foreach (var surface in new FrameworkElement[] { LeftNavigationRail, TopIntegratedNavHost, TopRightQuickPod })
        {
            var visual = ElementCompositionPreview.GetElementVisual(surface);
            if (surface == LeftNavigationRail || surface == TopIntegratedNavHost) visual.Clip = null;
            visual.StopAnimation("Opacity");
            visual.Opacity = (float)surface.Opacity;
        }
    }

    private void StartTransition(double durationMs, Action<double> step, Action complete)
    {
        if (!WorkspaceMotion.Enabled) { StopTransition(); step(1); complete(); return; }
        transitionStartTicks = Stopwatch.GetTimestamp();
        transitionDurationMs = durationMs;
        activeTransitionStep = step;
        activeTransitionComplete = complete;
        navTransitionTimer.Start();
    }

    private void StopTransition()
    {
        navTransitionTimer.Stop();
        activeTransitionStep = null;
        activeTransitionComplete = null;
    }

    private void NavTransitionTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (activeTransitionStep is null) { StopTransition(); return; }
        var elapsedMs = Stopwatch.GetElapsedTime(transitionStartTicks).TotalMilliseconds;
        var raw = Math.Clamp(elapsedMs / transitionDurationMs, 0, 1);
        var eased = 1.0 - Math.Pow(1.0 - raw, 4);
        activeTransitionStep(eased);
        if (raw >= 1.0)
        {
            var done = activeTransitionComplete;
            StopTransition();
            done?.Invoke();
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
