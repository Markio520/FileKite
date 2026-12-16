using System;
using System.Numerics;
using FileAssistant.App.Resources;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FileAssistant.App.Controls;

/// <summary>
/// Global top-center floating rounded pill toast rendered above both the main window and modal ContentDialogs.
/// Slides in smoothly from the top of the app without shifting any underlying layout.
/// </summary>
public static class WorkspaceToast
{
    private static readonly Queue<Action> pending = new();
    private static Popup? activePopup;
    private static DispatcherQueueTimer? dismissTimer;
    private static Action? detachRoot;
    private static Border? activePill;

    public static void Show(
        XamlRoot? xamlRoot,
        ElementTheme theme,
        string title,
        string message = "",
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        ButtonBase? action = null,
        int durationMs = 0)
    {
        if (xamlRoot is null) return;

        if (activePopup is not null)
        {
            // Preserve the visible action. Bound bursts of routine import notifications.
            if (pending.Count < 5 || action is not null || severity == InfoBarSeverity.Error)
                pending.Enqueue(() => Show(xamlRoot, theme, title, message, severity, action, durationMs));
            return;
        }

        var resolvedTheme = theme == ElementTheme.Default
            ? (WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark)
            : theme;

        Brush Brush(string key) => WorkspaceMaterials.ThemeBrush(resolvedTheme, key);

        var (glyph, iconColor) = severity switch
        {
            InfoBarSeverity.Success => ("\uE73E", resolvedTheme == ElementTheme.Dark
                ? Color.FromArgb(255, 106, 210, 139) : Color.FromArgb(255, 24, 128, 56)),
            InfoBarSeverity.Warning => ("\uE7BA", resolvedTheme == ElementTheme.Dark
                ? Color.FromArgb(255, 244, 189, 78) : Color.FromArgb(255, 180, 114, 14)),
            InfoBarSeverity.Error => ("\uEA39", resolvedTheme == ElementTheme.Dark
                ? Color.FromArgb(255, 244, 135, 129) : Color.FromArgb(255, 201, 55, 44)),
            _ => ("\uE946", resolvedTheme == ElementTheme.Dark
                ? Color.FromArgb(255, 124, 179, 255) : Color.FromArgb(255, 29, 88, 184))
        };

        var iconBadge = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(Color.FromArgb(resolvedTheme == ElementTheme.Dark ? (byte)42 : (byte)28, iconColor.R, iconColor.G, iconColor.B)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(iconColor),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var textPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (!string.IsNullOrWhiteSpace(title))
        {
            textPanel.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("WorkspaceTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = severity == InfoBarSeverity.Error ? 2 : 1,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 280
            });
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            textPanel.Children.Add(new TextBlock
            {
                Text = message,
                FontSize = 12.5,
                Foreground = Brush("WorkspaceSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = severity == InfoBarSeverity.Error ? 2 : 1,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 340
            });
        }

        var row = new Grid
        {
            ColumnSpacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(textPanel, 1);
        ToolTipService.SetToolTip(textPanel, string.IsNullOrEmpty(message) ? title : title + "\n" + message);
        row.Children.Add(iconBadge);
        row.Children.Add(textPanel);

        if (action is not null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(2, 0, 0, 0);
            action.Click += (_, _) => DismissAnimated();
            Grid.SetColumn(action, 2);
            row.Children.Add(action);
        }

        var closeBtn = new Button
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
            MinWidth = 22,
            MinHeight = 22,
            CornerRadius = new CornerRadius(11),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon
            {
                Glyph = "\uE8BB",
                FontSize = 9.5,
                Foreground = Brush("WorkspaceSecondaryBrush")
            }
        };
        var closeLabel = Features.Settings.InterfaceText.Get("关闭提示", "Dismiss notification");
        AutomationProperties.SetName(closeBtn, closeLabel);
        ToolTipService.SetToolTip(closeBtn, closeLabel);
        closeBtn.Click += (_, _) => DismissAnimated();
        Grid.SetColumn(closeBtn, 3);
        row.Children.Add(closeBtn);

        var countdownScale = new ScaleTransform { ScaleX = 1, ScaleY = 1 };
        var countdownBar = new Border
        {
            Height = 2.5,
            Background = new SolidColorBrush(iconColor),
            Opacity = 0.85,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            RenderTransformOrigin = new Windows.Foundation.Point(0, 0.5),
            RenderTransform = countdownScale,
            IsHitTestVisible = false
        };

        row.Margin = new Thickness(12, 8, 10, 9);
        var pillBody = new Grid();
        pillBody.Children.Add(row);
        pillBody.Children.Add(countdownBar);

        var pill = new Border
        {
            RequestedTheme = resolvedTheme,
            Background = Brush("WorkspaceDialogBrush"),
            BorderBrush = Brush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Translation = new Vector3(0, 0, 24),
            Child = pillBody
        };
        pill.Shadow = new ThemeShadow();
        AutomationProperties.SetLiveSetting(pill, AutomationLiveSetting.Polite);

        var host = new Grid
        {
            Width = Math.Max(320, xamlRoot.Size.Width),
            IsHitTestVisible = true,
            Padding = new Thickness(16, 0, 16, 0)
        };
        host.Children.Add(pill);

        var popup = new Popup
        {
            XamlRoot = xamlRoot,
            IsLightDismissEnabled = false,
            ShouldConstrainToRootBounds = true,
            Child = host,
            HorizontalOffset = 0,
            VerticalOffset = 56
        };

        void SyncWidth(XamlRoot sender, XamlRootChangedEventArgs? args)
        {
            host.Width = Math.Max(0, sender.Size.Width);
            textPanel.Orientation = host.Width < 820 ? Orientation.Vertical : Orientation.Horizontal;
            textPanel.Spacing = host.Width < 820 ? 2 : 8;
        }

        SyncWidth(xamlRoot, null);
        xamlRoot.Changed += SyncWidth;
        detachRoot = () => xamlRoot.Changed -= SyncWidth;
        popup.Closed += (_, _) =>
        {
            if (ReferenceEquals(activePopup, popup)) ShowNext();
        };

        activePopup = popup;
        activePill = pill;
        popup.IsOpen = true;

        AnimatePill(pill, entering: true);

        int delay = durationMs > 0
            ? durationMs
            : (action is not null || severity is InfoBarSeverity.Error or InfoBarSeverity.Warning ? 4600 : 2800);

        bool hovered = false;
        pill.PointerEntered += (_, _) => hovered = true;
        pill.PointerExited += (_, _) => hovered = false;

        var dq = App.DispatcherQueue;
        if (dq is not null)
        {
            double remainingMs = delay;
            long lastTick = System.Diagnostics.Stopwatch.GetTimestamp();
            dismissTimer = dq.CreateTimer();
            dismissTimer.Interval = TimeSpan.FromMilliseconds(16);
            dismissTimer.IsRepeating = true;
            dismissTimer.Tick += (sender, _) =>
            {
                if (!ReferenceEquals(sender, dismissTimer)) return;
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                double dt = System.Diagnostics.Stopwatch.GetElapsedTime(lastTick, now).TotalMilliseconds;
                lastTick = now;
                if (hovered || App.MainWindowInactive) return;
                remainingMs -= dt;
                double ratio = Math.Clamp(remainingMs / delay, 0d, 1d);
                countdownScale.ScaleX = ratio;
                if (remainingMs <= 0) DismissAnimated();
            };
            dismissTimer.Start();
        }
    }

    private static void AnimatePill(UIElement pill, bool entering, Action? completed = null)
    {
        if (!WorkspaceMotion.Enabled) { completed?.Invoke(); return; }
        var visual = ElementCompositionPreview.GetElementVisual(pill);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
        var duration = TimeSpan.FromMilliseconds(entering ? 220 : 170);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, entering ? 0f : 1f);
        opacity.InsertKeyFrame(1f, entering ? 1f : 0f, ease);
        opacity.Duration = duration;
        visual.StartAnimation("Opacity", opacity);

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Target = nameof(UIElement.Translation);
        slide.InsertKeyFrame(0f, entering ? new Vector3(0, -18, 24) : new Vector3(0, 0, 24));
        slide.InsertKeyFrame(1f, entering ? new Vector3(0, 0, 24) : new Vector3(0, -14, 24), ease);
        slide.Duration = duration;
        pill.StartAnimation(slide);

        batch.Completed += (_, _) => { batch.Dispose(); completed?.Invoke(); };
        batch.End();
    }

    private static void DismissAnimated()
    {
        dismissTimer?.Stop();
        dismissTimer = null;
        if (activePopup is not { IsOpen: true } popup || activePill is not { } pill)
        {
            ShowNext();
            return;
        }
        AnimatePill(pill, entering: false, () =>
        {
            if (ReferenceEquals(activePopup, popup)) ShowNext();
        });
    }

    public static void DismissImmediate()
    {
        pending.Clear();
        ShowNext();
    }

    private static void ShowNext()
    {
        dismissTimer?.Stop();
        dismissTimer = null;
        detachRoot?.Invoke();
        detachRoot = null;
        var popup = activePopup;
        activePopup = null;
        activePill = null;
        if (popup is { IsOpen: true }) popup.IsOpen = false;
        if (pending.TryDequeue(out var next)) next();
    }
}
