using FileAssistant.App.Features.Settings;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace FileAssistant.App.Controls;

internal enum BentoBadgeTone { Neutral, Success, Danger, Caution }

internal sealed record BentoDialogBadge(string Text, BentoBadgeTone Tone = BentoBadgeTone.Neutral);

internal sealed record BentoConfirmOptions
{
    public required string Title { get; init; }
    public string Subtitle { get; init; } = "";
    public string Glyph { get; init; } = "\uE74D";
    public bool Danger { get; init; }
    public IReadOnlyList<BentoDialogBadge>? Badges { get; init; }
    public IReadOnlyList<string>? Items { get; init; }
    public string? Footnote { get; init; }
    public required string PrimaryText { get; init; }
    public string? CancelText { get; init; }
    public string AutomationId { get; init; } = "BentoConfirmDialog";
}

/// <summary>
/// Unified Bento-styled modal confirmation and details dialog matching UninstallConfirmation
/// while automatically adapting to all 8 FileKite themes and Light/Dark modes.
/// </summary>
internal static class BentoDialog
{
    private static string T(string zh, string en) => InterfaceText.Get(zh, en);

    public static async Task<bool> ConfirmAsync(FrameworkElement owner, BentoConfirmOptions options)
    {
        if (owner.XamlRoot is null) return false;
        var theme = owner.ActualTheme;
        var layout = BuildShell(owner, theme, options.Title, options.Subtitle, options.Glyph, options.Danger,
            options.Badges, options.Items, options.Footnote, customBody: null,
            primaryText: options.PrimaryText, cancelText: options.CancelText ?? T("取消", "Cancel"),
            out var cancelBtn, out var primaryBtn);

        bool confirmed = false;
        var dialog = CreateDialog(owner, theme, layout, options.Title, options.AutomationId, cancelBtn);
        cancelBtn.Click += (_, _) => dialog.Hide();
        if (primaryBtn is not null)
            primaryBtn.Click += (_, _) => { confirmed = true; dialog.Hide(); };
        await dialog.ShowAsync();
        return confirmed;
    }

    public static async Task<bool> ConfirmCustomAsync(FrameworkElement owner, string title, string? subtitle,
        UIElement customBody, string primaryText, string glyph = "\uE946", bool danger = false,
        IReadOnlyList<BentoDialogBadge>? badges = null, string? footnote = null, string? cancelText = null,
        Func<bool>? validatePrimary = null, Action<Button>? configurePrimary = null, string automationId = "BentoCustomDialog")
    {
        if (owner.XamlRoot is null) return false;
        var theme = owner.ActualTheme;
        var layout = BuildShell(owner, theme, title, subtitle ?? "", glyph, danger,
            badges, items: null, footnote: footnote, customBody: customBody,
            primaryText: primaryText, cancelText: cancelText ?? T("取消", "Cancel"),
            out var cancelBtn, out var primaryBtn);

        bool confirmed = false;
        var dialog = CreateDialog(owner, theme, layout, title, automationId, cancelBtn);
        cancelBtn.Click += (_, _) => dialog.Hide();
        if (primaryBtn is not null)
        {
            configurePrimary?.Invoke(primaryBtn);
            primaryBtn.Click += (_, _) =>
            {
                if (validatePrimary is not null && !validatePrimary()) return;
                confirmed = true;
                dialog.Hide();
            };
        }
        await dialog.ShowAsync();
        return confirmed;
    }

    public static async Task ShowDetailsAsync(FrameworkElement owner, string title, string? subtitle,
        IReadOnlyList<string>? entries, string glyph = "\uE946", UIElement? customBody = null, string? closeText = null,
        IReadOnlyList<BentoDialogBadge>? badges = null, string? footnote = null,
        Action<ContentDialog, Button>? configure = null)
    {
        if (owner.XamlRoot is null) return;
        var theme = owner.ActualTheme;
        var layout = BuildShell(owner, theme, title, subtitle ?? "", glyph, danger: false,
            badges: badges, items: entries, footnote: footnote, customBody: customBody,
            primaryText: null, cancelText: closeText ?? T("关闭", "Close"),
            out var closeBtn, out _);

        var dialog = CreateDialog(owner, theme, layout, title, "BentoDetailsDialog", closeBtn);
        closeBtn.Click += (_, _) => dialog.Hide();
        configure?.Invoke(dialog, closeBtn);
        await dialog.ShowAsync();
    }

    public static async Task ShowInfoAsync(FrameworkElement owner, string title, string message,
        string glyph = "\uE946", string? closeText = null)
    {
        await ShowDetailsAsync(owner, title, message, entries: null, glyph: glyph, customBody: null,
            closeText: closeText ?? T("知道了", "OK"));
    }

    private static Grid BuildShell(
        FrameworkElement owner,
        ElementTheme theme,
        string title,
        string subtitle,
        string glyph,
        bool danger,
        IReadOnlyList<BentoDialogBadge>? badges,
        IReadOnlyList<string>? items,
        string? footnote,
        UIElement? customBody,
        string? primaryText,
        string cancelText,
        out Button cancelBtn,
        out Button? primaryBtn)
    {
        var canvasBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceDialogBrush");
        var footerBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceSubtleBrush");
        var cardBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceCardBrush");
        var borderBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceBorderBrush");
        var textBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceTextBrush");
        var secondaryBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceSecondaryBrush");
        var accentBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceAccentBrush");
        var onAccentBrush = ResizableDialogShell.ResolveBrush(theme, "WorkspaceOnAccentBrush");
        bool dark = theme == ElementTheme.Dark;

        var dangerSolid = new SolidColorBrush(dark ? Color.FromArgb(255, 209, 76, 68) : Color.FromArgb(255, 198, 59, 50));
        var dangerSoft = new SolidColorBrush(dark ? Color.FromArgb(44, 209, 76, 68) : Color.FromArgb(26, 198, 59, 50));
        var dangerBorder = new SolidColorBrush(dark ? Color.FromArgb(90, 209, 76, 68) : Color.FromArgb(60, 198, 59, 50));

        var layout = new Grid
        {
            Width = Math.Clamp(owner.XamlRoot.Size.Width - 32, 360, 504),
            Background = canvasBrush,
            CornerRadius = new CornerRadius(14)
        };
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var bodyStack = new StackPanel { Padding = new Thickness(22, 20, 22, 16), Spacing = 13 };

        // 1. Header with icon badge + title & subtitle
        var headerGrid = new Grid { ColumnSpacing = 14 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBox = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(11),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 0, 0),
            Background = danger ? dangerSoft : footerBrush,
            BorderBrush = danger ? dangerBorder : borderBrush,
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 18,
                Foreground = danger ? dangerSolid : textBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        headerGrid.Children.Add(iconBox);

        var titleStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 16.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = textBrush
        };
        AutomationProperties.SetHeadingLevel(titleBlock, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        titleStack.Children.Add(titleBlock);
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            titleStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = secondaryBrush,
                LineHeight = 18
            });
        }
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);
        bodyStack.Children.Add(headerGrid);

        // 2. Optional metric/status pills
        if (badges is { Count: > 0 })
        {
            var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            foreach (var badge in badges)
            {
                var (bg, fg, br) = ResolveBadgeColors(badge.Tone, theme, dark);
                pills.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(99),
                    Padding = new Thickness(10, 3, 10, 3),
                    Background = bg,
                    BorderBrush = br,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = badge.Text,
                        FontSize = 11.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = fg
                    }
                });
            }
            bodyStack.Children.Add(pills);
        }

        // 3. Optional monospace path/detail list card (virtualized via ListView for large batches)
        if (items is { Count: > 0 })
        {
            var listView = new ListView
            {
                ItemsSource = items,
                ItemTemplate = (DataTemplate)Application.Current.Resources["BentoDialogEntryTemplate"],
                SelectionMode = ListViewSelectionMode.None,
                MaxHeight = 230,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            var rowContainerStyle = new Style(typeof(ListViewItem));
            rowContainerStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            rowContainerStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
            rowContainerStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            listView.ItemContainerStyle = rowContainerStyle;
            var listCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = cardBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Child = listView
            };
            bodyStack.Children.Add(listCard);
        }

        // 4. Optional custom body element
        if (customBody is not null)
        {
            bodyStack.Children.Add(customBody);
        }

        // 5. Optional footnote line with info icon
        if (!string.IsNullOrWhiteSpace(footnote))
        {
            var noteGrid = new Grid { ColumnSpacing = 7 };
            noteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            noteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var infoGlyph = new FontIcon
            {
                Glyph = "\uE946",
                FontSize = 13,
                Foreground = danger ? ResizableDialogShell.ResolveBrush(theme, "SystemFillColorCautionBrush") : secondaryBrush,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0)
            };
            noteGrid.Children.Add(infoGlyph);
            var noteText = new TextBlock
            {
                Text = footnote,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = secondaryBrush,
                LineHeight = 16.5
            };
            Grid.SetColumn(noteText, 1);
            noteGrid.Children.Add(noteText);
            bodyStack.Children.Add(noteGrid);
        }

        var bodyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = bodyStack
        };
        layout.Children.Add(bodyScroll);

        // 6. Subtle tinted footer strip with action buttons
        var buttonBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        cancelBtn = new Button
        {
            Content = cancelText,
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"],
            MinWidth = 76,
            Height = 33,
            CornerRadius = new CornerRadius(7),
            FontSize = 12.5
        };
        buttonBar.Children.Add(cancelBtn);

        primaryBtn = null;
        if (!string.IsNullOrWhiteSpace(primaryText))
        {
            primaryBtn = new Button
            {
                Content = primaryText,
                Style = (Style)Application.Current.Resources["WorkspacePrimaryActionStyle"],
                HorizontalAlignment = HorizontalAlignment.Right,
                MinWidth = 96,
                Height = 33,
                CornerRadius = new CornerRadius(7),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold
            };
            if (danger)
            {
                var baseColor = dark ? Color.FromArgb(255, 209, 76, 68) : Color.FromArgb(255, 198, 59, 50);
                var overColor = dark ? Color.FromArgb(255, 222, 88, 80) : Color.FromArgb(255, 179, 50, 41);
                var downColor = dark ? Color.FromArgb(255, 184, 62, 55) : Color.FromArgb(255, 163, 43, 35);
                primaryBtn.Resources["AccentButtonBackground"] = new SolidColorBrush(baseColor);
                primaryBtn.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(overColor);
                primaryBtn.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(downColor);
                primaryBtn.Resources["AccentButtonForeground"] = new SolidColorBrush(Microsoft.UI.Colors.White);
                primaryBtn.Resources["AccentButtonForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White);
                primaryBtn.Resources["AccentButtonForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White);
            }
            else
            {
                primaryBtn.Background = accentBrush;
                primaryBtn.Foreground = onAccentBrush;
            }
            buttonBar.Children.Add(primaryBtn);
        }

        var footer = new Border
        {
            Background = footerBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 14, 14),
            Padding = new Thickness(18, 12, 18, 12),
            Child = buttonBar
        };
        Grid.SetRow(footer, 1);
        layout.Children.Add(footer);
        return layout;
    }

    private static (Brush Bg, Brush Fg, Brush Border) ResolveBadgeColors(BentoBadgeTone tone, ElementTheme theme, bool dark)
    {
        return tone switch
        {
            BentoBadgeTone.Success => (
                ResizableDialogShell.ResolveBrush(theme, "OpSuccessSoftBrush"),
                ResizableDialogShell.ResolveBrush(theme, "WorkspaceSuccessBrush"),
                new SolidColorBrush(dark ? Color.FromArgb(64, 140, 224, 174) : Color.FromArgb(44, 40, 112, 70))),
            BentoBadgeTone.Danger => (
                new SolidColorBrush(dark ? Color.FromArgb(44, 209, 76, 68) : Color.FromArgb(26, 198, 59, 50)),
                new SolidColorBrush(dark ? Color.FromArgb(255, 240, 124, 117) : Color.FromArgb(255, 186, 48, 40)),
                new SolidColorBrush(dark ? Color.FromArgb(88, 209, 76, 68) : Color.FromArgb(56, 198, 59, 50))),
            BentoBadgeTone.Caution => (
                new SolidColorBrush(dark ? Color.FromArgb(44, 232, 184, 109) : Color.FromArgb(30, 166, 101, 26)),
                new SolidColorBrush(dark ? Color.FromArgb(255, 240, 197, 128) : Color.FromArgb(255, 148, 86, 16)),
                new SolidColorBrush(dark ? Color.FromArgb(80, 232, 184, 109) : Color.FromArgb(54, 166, 101, 26))),
            _ => (
                ResizableDialogShell.ResolveBrush(theme, "WorkspaceSubtleBrush"),
                ResizableDialogShell.ResolveBrush(theme, "WorkspaceSecondaryBrush"),
                ResizableDialogShell.ResolveBrush(theme, "WorkspaceBorderBrush"))
        };
    }

    private static ContentDialog CreateDialog(FrameworkElement owner, ElementTheme theme, Grid layout,
        string accessibleName, string automationId, Button defaultFocus)
    {
        var dialog = DialogDismiss.Attach(ResizableDialogShell.CreateFramelessDialog(
            owner.XamlRoot, theme, layout, cornerRadius: 14, minWidth: 360));
        AutomationProperties.SetAutomationId(dialog, automationId);
        AutomationProperties.SetName(dialog, accessibleName);

        ResizableDialogShell.Attach(dialog, layout, minWidth: 360, minHeight: 180, dragHeaderHeight: 68);
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) => { args.Handled = true; dialog.Hide(); };
        dialog.KeyboardAccelerators.Add(escape);
        dialog.Opened += (_, _) => defaultFocus.Focus(FocusState.Programmatic);
        return dialog;
    }
}
