using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FileAssistant.App.Controls;
using FileAssistant.App.Resources;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Updates;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace FileAssistant.App.Features.Settings;

/// <summary>
/// Modern, draggable, 4-edge/corner resizable, backdrop-dismissable update announcement modal dialog
/// aligned with FileKite's global ResizableDialogShell + DialogDismiss chrome.
/// </summary>
internal static partial class UpdateAnnouncementDialog
{
    internal sealed record Result(bool VisitReleasePage, bool SkipThisVersion);

    private sealed record SectionData(string Title, bool IsNewSection, List<string> Items);

    private static readonly string[] FeatureGlyphs = ["\uE721", "\uF413", "\uE8A5", "\uE7E7", "\uE734", "\uE946"];

    public static async Task<Result> ShowAsync(
        FrameworkElement owner,
        string installedVersion,
        PublishedRelease release,
        string rawNotes,
        DownloadedRelease? preStaged = null)
    {
        if (owner.XamlRoot is not { } xamlRoot)
            return new Result(false, false);

        var theme = owner.ActualTheme == ElementTheme.Default
            ? (WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark)
            : owner.ActualTheme;

        Brush ThemeBrush(string key) => WorkspaceMaterials.ThemeBrush(theme, key);
        SolidColorBrush BadgeFill(bool isNew) => theme == ElementTheme.Dark
            ? new SolidColorBrush(isNew ? Color.FromArgb(255, 31, 47, 70) : Color.FromArgb(255, 41, 51, 62))
            : new SolidColorBrush(isNew ? Color.FromArgb(255, 232, 240, 252) : Color.FromArgb(255, 229, 236, 230));
        SolidColorBrush BadgeText(bool isNew) => theme == ElementTheme.Dark
            ? new SolidColorBrush(isNew ? Color.FromArgb(255, 124, 179, 255) : Color.FromArgb(255, 122, 214, 152))
            : new SolidColorBrush(isNew ? Color.FromArgb(255, 29, 88, 184) : Color.FromArgb(255, 36, 95, 62));

        bool visitRelease = false;

        var layoutRoot = new Grid
        {
            Name = "UpdateAnnouncementLayout",
            Width = Math.Clamp(xamlRoot.Size.Width * 0.56, 460, 600),
            Height = Math.Clamp(xamlRoot.Size.Height * 0.72, 420, 580),
            Background = ThemeBrush("WorkspaceDialogBrush"),
            CornerRadius = new CornerRadius(12)
        };
        layoutRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layoutRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layoutRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layoutRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            XamlRoot = xamlRoot,
            RequestedTheme = theme,
            Background = ThemeBrush("WorkspaceDialogBrush"),
            Foreground = ThemeBrush("WorkspaceTextBrush"),
            BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
            CornerRadius = new CornerRadius(12),
            Content = layoutRoot
        };
        dialog.Resources["ContentDialogMinWidth"] = 420d;
        dialog.Resources["ContentDialogMinHeight"] = 0d;
        dialog.Resources["ContentDialogPadding"] = new Thickness(0);
        dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Colors.Transparent);
        AutomationProperties.SetAutomationId(dialog, "StartupUpdateDialog");
        AutomationProperties.SetName(dialog, InterfaceText.Get($"纸鸢 v{release.Version} 已发布", $"FileKite v{release.Version} is available"));

        // 1. Draggable Brand Header
        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var appIcon = new Image { Width = 38, Height = 38, VerticalAlignment = VerticalAlignment.Center };
        AppIconAssets.SetImage(appIcon, App.Preferences.Current.AppIcon);
        var iconHolder = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(10),
            Background = ThemeBrush("WorkspaceSubtleBrush"),
            BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = appIcon
        };
        headerGrid.Children.Add(iconHolder);

        bool isNewerRelease = !string.Equals(installedVersion, release.Version.ToString(), StringComparison.OrdinalIgnoreCase);

        var titleStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = isNewerRelease
                ? InterfaceText.Get($"纸鸢 v{release.Version} 已发布", $"FileKite v{release.Version} is available")
                : InterfaceText.Get($"纸鸢 v{release.Version} 更新公告", $"FileKite v{release.Version} Release Notes"),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrush("WorkspaceTextBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var versionPill = new Border
        {
            Background = BadgeFill(true),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 2, 9, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = isNewerRelease ? $"v{installedVersion} → v{release.Version}" : $"v{release.Version}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = BadgeText(true)
            }
        };
        titleRow.Children.Add(versionPill);
        titleStack.Children.Add(titleRow);
        titleStack.Children.Add(new TextBlock
        {
            Text = InterfaceText.Get("GitHub 正式版已发布 · 可拖拽顶栏移动或拉伸边缘调整尺寸", "Official GitHub release is available · Drag header to move or edges to resize"),
            FontSize = 12,
            Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        var closeButton = new Button
        {
            Style = (Style)Application.Current.Resources["WorkspaceIconButtonStyle"],
            Width = 30,
            Height = 30,
            VerticalAlignment = VerticalAlignment.Top,
            Content = new FontIcon { Glyph = "\uE8BB", FontSize = 11.5 }
        };
        AutomationProperties.SetName(closeButton, InterfaceText.Get("关闭", "Close"));
        ToolTipService.SetToolTip(closeButton, InterfaceText.Get("关闭 (Esc)", "Close (Esc)"));
        closeButton.Click += (_, _) => dialog.Hide();
        Grid.SetColumn(closeButton, 2);
        headerGrid.Children.Add(closeButton);

        var headerBorder = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 16, 14, 14),
            Child = headerGrid
        };
        layoutRoot.Children.Add(headerBorder);

        // 2. Scrollable Structured Release Notes Body
        var sections = ParseSections(rawNotes);
        var bodyStack = new StackPanel { Spacing = 16, Padding = new Thickness(20, 16, 20, 18) };

        foreach (var section in sections)
        {
            var secContainer = new StackPanel { Spacing = 8 };

            if (!string.IsNullOrWhiteSpace(section.Title))
            {
                var secHead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                secHead.Children.Add(new Border
                {
                    Background = BadgeFill(section.IsNewSection),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2, 7, 2),
                    Child = new TextBlock
                    {
                        Text = section.IsNewSection ? "NEW" : "FIX",
                        FontSize = 10.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = BadgeText(section.IsNewSection)
                    }
                });
                secHead.Children.Add(new TextBlock
                {
                    Text = section.Title,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeBrush("WorkspaceTextBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                secContainer.Children.Add(secHead);
            }

            if (section.IsNewSection)
            {
                for (int i = 0; i < section.Items.Count; i++)
                {
                    var cardGrid = new Grid { ColumnSpacing = 11 };
                    cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    cardGrid.Children.Add(new Border
                    {
                        Width = 28,
                        Height = 28,
                        CornerRadius = new CornerRadius(7),
                        Background = ThemeBrush("WorkspaceSubtleBrush"),
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 1, 0, 0),
                        Child = new FontIcon
                        {
                            Glyph = FeatureGlyphs[i % FeatureGlyphs.Length],
                            FontSize = 13,
                            Foreground = BadgeText(true)
                        }
                    });

                    var textBlock = new TextBlock
                    {
                        Text = section.Items[i],
                        FontSize = 13,
                        LineHeight = 21,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = ThemeBrush("WorkspaceTextBrush"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(textBlock, 1);
                    cardGrid.Children.Add(textBlock);

                    secContainer.Children.Add(new Border
                    {
                        Background = ThemeBrush("WorkspaceCardBrush"),
                        BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(12, 10, 12, 10),
                        Child = cardGrid
                    });
                }
            }
            else
            {
                var bulletStack = new StackPanel { Spacing = 8 };
                foreach (var item in section.Items)
                {
                    var row = new Grid { ColumnSpacing = 9 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    row.Children.Add(new Border
                    {
                        Width = 5,
                        Height = 5,
                        CornerRadius = new CornerRadius(3),
                        Background = ThemeBrush("WorkspaceSecondaryBrush"),
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(2, 8, 0, 0)
                    });

                    var textBlock = new TextBlock
                    {
                        Text = item,
                        FontSize = 12.8,
                        LineHeight = 20,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = ThemeBrush("WorkspaceSecondaryBrush")
                    };
                    Grid.SetColumn(textBlock, 1);
                    row.Children.Add(textBlock);
                    bulletStack.Children.Add(row);
                }

                secContainer.Children.Add(new Border
                {
                    Background = ThemeBrush("WorkspaceCardBrush"),
                    BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(14, 12, 14, 12),
                    Child = bulletStack
                });
            }

            bodyStack.Children.Add(secContainer);
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = bodyStack
        };
        Grid.SetRow(scroller, 1);
        layoutRoot.Children.Add(scroller);

        // 2.5 Pinned Official QQ Group Strip (Position A — always visible above footer)
        var qqAccent = theme == ElementTheme.Dark
            ? Color.FromArgb(255, 124, 179, 255)
            : Color.FromArgb(255, 29, 88, 184);
        var qqBg = new SolidColorBrush(Color.FromArgb(theme == ElementTheme.Dark ? (byte)24 : (byte)16, qqAccent.R, qqAccent.G, qqAccent.B));
        var qqBorder = new SolidColorBrush(Color.FromArgb(theme == ElementTheme.Dark ? (byte)72 : (byte)56, qqAccent.R, qqAccent.G, qqAccent.B));
        var qqFg = new SolidColorBrush(qqAccent);

        var qqIconHolder = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = ThemeBrush("WorkspaceCardBrush"),
            BorderBrush = qqBorder,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon
            {
                Glyph = "\uE8BD",
                FontSize = 13,
                Foreground = qqFg,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var qqTitleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        qqTitleRow.Children.Add(new TextBlock
        {
            Text = InterfaceText.Get("官方交流 QQ 群", "Official QQ Group"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeBrush("WorkspaceTextBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        qqTitleRow.Children.Add(new Border
        {
            Background = ThemeBrush("WorkspaceCardBrush"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = SettingsOperations.OfficialQqGroup,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Consolas"),
                Foreground = qqFg,
                IsTextSelectionEnabled = true
            }
        });

        var qqTexts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        qqTexts.Children.Add(qqTitleRow);
        qqTexts.Children.Add(new TextBlock
        {
            Text = InterfaceText.Get("更新抢先体验、使用技巧交流与问题反馈直达", "Get early previews, tips, and direct issue feedback"),
            FontSize = 11.5,
            Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        Button copyQqBtn = null!;
        copyQqBtn = new Button
        {
            Content = InterfaceText.Get("复制群号", "Copy ID"),
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"],
            FontSize = 12,
            MinHeight = 28,
            Padding = new Thickness(10, 3, 10, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        copyQqBtn.Click += (_, _) =>
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(SettingsOperations.OfficialQqGroup);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            WorkspaceMotion.FlashCopied(copyQqBtn);
        };

        var qqInnerGrid = new Grid { ColumnSpacing = 10 };
        qqInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        qqInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        qqInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        qqInnerGrid.Children.Add(qqIconHolder);
        Grid.SetColumn(qqTexts, 1);
        qqInnerGrid.Children.Add(qqTexts);
        Grid.SetColumn(copyQqBtn, 2);
        qqInnerGrid.Children.Add(copyQqBtn);

        var qqHost = new Border
        {
            Background = ThemeBrush("WorkspaceSubtleBrush"),
            BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 10, 20, 10),
            Child = new Border
            {
                Background = qqBg,
                BorderBrush = qqBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 8, 10, 8),
                Child = qqInnerGrid
            }
        };
        Grid.SetRow(qqHost, 2);
        layoutRoot.Children.Add(qqHost);

        // 3. Unified Footer (Skip checkbox left + Secondary "稍后" & Primary "前往更新 ↗" right)
        var skipCheck = new CheckBox
        {
            Content = InterfaceText.Get("下次不再提示此版本", "Don't remind me about this version again"),
            Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
            FontSize = 12.5,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = isNewerRelease ? Visibility.Visible : Visibility.Collapsed
        };

        var laterBtn = new Button
        {
            Content = isNewerRelease ? InterfaceText.Get("稍后", "Later") : InterfaceText.Get("关闭", "Close"),
            Style = (Style)Application.Current.Resources["WorkspaceToolbarButtonStyle"],
            MinWidth = 76,
            Height = 32
        };

        var updateBtn = new Button
        {
            Content = InterfaceText.Get("前往更新 ↗", "Update Now ↗"),
            Style = (Style)Application.Current.Resources["WorkspacePrimaryActionStyle"],
            Background = ThemeBrush("WorkspaceAccentBrush"),
            Foreground = ThemeBrush("WorkspaceOnAccentBrush"),
            BorderBrush = ThemeBrush("WorkspaceAccentBrush"),
            MinWidth = 104,
            Height = 32,
            Visibility = isNewerRelease ? Visibility.Visible : Visibility.Collapsed
        };
        if (!isNewerRelease)
        {
            laterBtn.Style = (Style)Application.Current.Resources["WorkspacePrimaryActionStyle"];
            laterBtn.Background = ThemeBrush("WorkspaceAccentBrush");
            laterBtn.Foreground = ThemeBrush("WorkspaceOnAccentBrush");
            laterBtn.BorderBrush = ThemeBrush("WorkspaceAccentBrush");
            laterBtn.MinWidth = 88;
        }
        var actionButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        actionButtons.Children.Add(laterBtn);
        if (isNewerRelease)
            actionButtons.Children.Add(updateBtn);

        var footerGrid = new Grid { ColumnSpacing = 12 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.Children.Add(skipCheck);
        Grid.SetColumn(actionButtons, 1);
        footerGrid.Children.Add(actionButtons);

        var footerContent = new StackPanel { Spacing = 6 };
        if (release.IsNewerThan(installedVersion) && release.Package is not null &&
            App.Preferences.Current.AllowInAppUpdates && UpdaterLauncher.IsSupported(Core.BundledLayout.AppDirectory))
        {
            AddDownloadActions(footerContent, dialog, release, updateBtn, laterBtn, skipCheck, ThemeBrush("WorkspaceTextBrush"), preStaged);
        }
        else
        {
            laterBtn.Click += (_, _) => dialog.Hide();
            updateBtn.Click += (_, _) => { visitRelease = true; dialog.Hide(); };
        }
        footerContent.Children.Add(footerGrid);

        var footerBorder = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            BorderBrush = ThemeBrush("WorkspaceBorderBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 12, 20, 12),
            Child = footerContent
        };
        Grid.SetRow(footerBorder, 3);
        layoutRoot.Children.Add(footerBorder);

        // Wire backdrop click-outside dismiss + 4-edge/corner resize + top-header drag-to-move
        DialogDismiss.Attach(dialog);
        ResizableDialogShell.Attach(dialog, layoutRoot, minWidth: 420, minHeight: 340, dragHeaderHeight: 74);

        await dialog.ShowAsync();
        return new Result(visitRelease, skipCheck.IsChecked == true);
    }

    private static List<SectionData> ParseSections(string raw)
    {
        var result = new List<SectionData>();
        SectionData? current = null;

        foreach (var rawLine in raw.ReplaceLineEndings("\n").Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed == "---") continue;

            bool isHeading = trimmed.StartsWith('#')
                || trimmed is "新增" or "修复与优化" or "优化与修复" or "修复" or "优化"
                or "Added" or "New" or "Fixed" or "Fixes & Improvements" or "Changed";

            if (isHeading)
            {
                var heading = trimmed.TrimStart('#').Trim().Replace("**", "", StringComparison.Ordinal);
                if (heading.Length == 0) continue;
                bool isNew = heading.Contains("新增", StringComparison.OrdinalIgnoreCase)
                    || heading.Contains("New", StringComparison.OrdinalIgnoreCase)
                    || heading.Contains("Added", StringComparison.OrdinalIgnoreCase)
                    || heading.Contains("Feature", StringComparison.OrdinalIgnoreCase);
                current = new SectionData(heading, isNew, []);
                result.Add(current);
                continue;
            }

            var item = trimmed.Replace("**", "", StringComparison.Ordinal);
            if (item.StartsWith("- ", StringComparison.Ordinal) || item.StartsWith("* ", StringComparison.Ordinal) || item.StartsWith("• ", StringComparison.Ordinal))
                item = item[2..].Trim();

            if (current is null)
            {
                current = new SectionData(InterfaceText.Get("更新内容", "What's New"), true, []);
                result.Add(current);
            }
            current.Items.Add(item);
        }

        if (result.Count == 0)
        {
            result.Add(new SectionData(InterfaceText.Get("更新内容", "What's New"), true,
                [InterfaceText.Get("更新内容可在 GitHub 发布页查看。", "See the GitHub release page for the release notes.")]));
        }

        return result;
    }
}
