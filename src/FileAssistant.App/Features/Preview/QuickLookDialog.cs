using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.App.Resources;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.System;

namespace FileAssistant.App.Features.Preview;

/// <summary>
/// Spacebar / Button QuickLook modal with gallery top/footer bars, keycap hints, segmented pager,
/// crash-safe mounted MediaPlayerElement lifecycle, non-upscaling image decode, and before/after quality comparison.
/// </summary>
internal static class QuickLookDialog
{
    private static bool open;

    private static bool IsPreviewShortcut(VirtualKey key)
    {
        if (!ShortcutChord.TryParse(App.Preferences.Current.Shortcuts.QuickLook, out var binding) || binding.Key != (uint)key) return false;
        static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var modifiers = (Down(VirtualKey.Menu) ? 1u : 0) | (Down(VirtualKey.Control) ? 2u : 0) |
            (Down(VirtualKey.Shift) ? 4u : 0) | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? 8u : 0);
        return binding.Modifiers == modifiers;
    }

    public static async Task ShowAsync(FrameworkElement owner, IReadOnlyList<SearchFile> files, int initialIndex = 0, bool compare = false,
        (ConversionTarget Target, int Quality)? conversion = null, ContentPreviewQuery? contentQuery = null)
    {
        if (open || owner.XamlRoot is null || files.Count == 0) return;
        open = true;
        var xamlRoot = owner.XamlRoot;
        var activeTheme = WorkspaceMaterials.IsActiveLightTheme(App.Preferences.Current) ? ElementTheme.Light : ElementTheme.Dark;
        var index = Math.Clamp(initialIndex, 0, files.Count - 1);
        var dialogOpen = false;
        var currentTextContent = string.Empty;
        CancellationTokenSource? cts = null;
        QuickLookShared.PreviewMediaSession? media = null;
        TypedEventHandler<XamlRoot, XamlRootChangedEventArgs>? rootChanged = null;

        void CleanupMedia() => media?.Cleanup();

        try
        {
            var textBrush = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceTextBrush");
            var secondaryBrush = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceSecondaryBrush");
            var cardBrush = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceCardBrush");
            var subtleBrush = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceSubtleBrush");
            var borderBrush = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceBorderBrush");
            var dialogBrush = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceDialogBrush");

            var titleText = new TextBlock
            {
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            var dirText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = secondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };

            var iconBtnStyle = (Style)Application.Current.Resources["WorkspaceIconButtonStyle"];
            Button MakeTopIconBtn(string glyph, string tip)
            {
                var b = new Button
                {
                    Content = new FontIcon { Glyph = glyph, FontSize = 13.5 },
                    Style = iconBtnStyle,
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(7),
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetName(b, tip);
                ToolTipService.SetToolTip(b, tip);
                WorkspaceMotion.AttachTactilePress(b);
                return b;
            }

            var copyTextBtn = MakeTopIconBtn("\uE8C8", InterfaceText.Get("复制文本内容", "Copy text content"));
            copyTextBtn.Visibility = Visibility.Collapsed;
            var openBtn = MakeTopIconBtn("\uE8A7", InterfaceText.Get("默认程序打开（Enter）", "Open with default app (Enter)"));
            var stageBtn = MakeTopIconBtn("\uE8F7", InterfaceText.Get("加入纸鸢暂存区", "Add to FileKite Staging"));
            var revealBtn = MakeTopIconBtn("\uE838", InterfaceText.Get("在资源管理器中定位", "Reveal in File Explorer"));
            var closeBtn = MakeTopIconBtn("\uE711", InterfaceText.Get("关闭预览（Esc / Space）", "Close preview (Esc / Space)"));

            var baseImage = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var compareOverlayImage = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.94 };
            var compareClip = new RectangleGeometry();
            compareOverlayImage.Clip = compareClip;

            var curtainLine = new Border
            {
                Width = 2,
                Background = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceAccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };

            var imageStage = new Grid
            {
                MinHeight = 260,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            imageStage.Children.Add(baseImage);
            imageStage.Children.Add(compareOverlayImage);
            imageStage.Children.Add(curtainLine);

            var mediaHost = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            media = new QuickLookShared.PreviewMediaSession(mediaHost, "QuickLook");

            var textScroll = new ScrollViewer
            {
                Visibility = Visibility.Collapsed,
                Padding = new Thickness(16),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var textBlock = new RichTextBlock
            {
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                Foreground = textBrush,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                LineHeight = 19
            };
            textScroll.Content = textBlock;

            var statusText = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = secondaryBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 460
            };
            var ring = new ProgressRing { Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

            var compareBar = new Border
            {
                Background = cardBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 9, 14, 8),
                Margin = new Thickness(16, 0, 16, 10),
                Visibility = Visibility.Collapsed
            };
            var leftLabel = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = textBrush };
            var rightLabel = new TextBlock { FontSize = 12, Foreground = WorkspaceMaterials.ThemeBrush(activeTheme, "WorkspaceSuccessBrush"), HorizontalAlignment = HorizontalAlignment.Right };
            var compareSlider = new Slider { Minimum = 5, Maximum = 95, Value = 50, StepFrequency = 1 };

            var compareLabelsGrid = new Grid();
            compareLabelsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            compareLabelsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            compareLabelsGrid.Children.Add(leftLabel);
            Grid.SetColumn(rightLabel, 1);
            compareLabelsGrid.Children.Add(rightLabel);

            var compareStack = new StackPanel { Spacing = 4 };
            compareStack.Children.Add(compareLabelsGrid);
            compareStack.Children.Add(compareSlider);
            compareBar.Child = compareStack;

            void UpdateCurtain()
            {
                if (compareBar.Visibility != Visibility.Visible || imageStage.ActualWidth <= 0 || imageStage.ActualHeight <= 0) return;
                var ratio = compareSlider.Value / 100.0;
                var splitX = imageStage.ActualWidth * ratio;
                compareClip.Rect = new Rect(0, 0, splitX, imageStage.ActualHeight);
                curtainLine.Margin = new Thickness(splitX, 0, 0, 0);
            }

            compareSlider.ValueChanged += (_, _) => UpdateCurtain();
            imageStage.SizeChanged += (_, _) => UpdateCurtain();

            var viewportBorder = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = subtleBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(16, 12, 16, 12),
                MinHeight = 280,
                Padding = new Thickness(12)
            };
            var stageGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            stageGrid.IsTabStop = true;
            var zoomViewer = QuickLookShared.ZoomViewer(imageStage);
            stageGrid.Children.Add(zoomViewer);
            stageGrid.Children.Add(mediaHost);
            stageGrid.Children.Add(textScroll);
            var retry = new Button { Content = QuickLookShared.RetryLabel, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            var status = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
            status.Children.Add(statusText);
            status.Children.Add(retry);
            stageGrid.Children.Add(status);
            void LoadFailed(string message)
            {
                CleanupMedia();
                zoomViewer.Visibility = Visibility.Collapsed;
                statusText.Text = message;
                retry.Visibility = Visibility.Visible;
            }
            stageGrid.Children.Add(ring);
            viewportBorder.Child = stageGrid;

            // Top bar
            var headerGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(18, 12, 14, 10) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(titleText);
            titleStack.Children.Add(dirText);
            headerGrid.Children.Add(titleStack);

            var topActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            topActions.Children.Add(copyTextBtn);
            topActions.Children.Add(openBtn);
            topActions.Children.Add(revealBtn);
            var hashBtn = MakeTopIconBtn("\uE9D9", Checksums.ChecksumDialog.Title);
            topActions.Children.Add(hashBtn);
            topActions.Children.Add(stageBtn);
            topActions.Children.Add(new Border { Width = 1, Height = 16, Margin = new Thickness(4, 0, 4, 0), Background = borderBrush, VerticalAlignment = VerticalAlignment.Center });
            topActions.Children.Add(closeBtn);
            Grid.SetColumn(topActions, 1);
            headerGrid.Children.Add(topActions);

            var headerBar = new Border
            {
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = headerGrid
            };

            var metaPillText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = secondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(metaPillText, FontNumeralAlignment.Tabular);
            var metaPill = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = cardBrush,
                Padding = new Thickness(8, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = metaPillText
            };

            var hintsStack = QuickLookShared.BuildKeycapHints(
                includeSwitchArrows: files.Count > 1,
                cardBrush, borderBrush, textBrush, secondaryBrush);

            var counterText = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(counterText, FontNumeralAlignment.Tabular);

            Button MakePagerBtn(string glyph, string tip)
            {
                var b = new Button
                {
                    Content = new FontIcon { Glyph = glyph, FontSize = 11 },
                    Style = iconBtnStyle,
                    Width = 26,
                    Height = 24,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetName(b, tip);
                ToolTipService.SetToolTip(b, tip);
                WorkspaceMotion.AttachTactilePress(b);
                return b;
            }
            var prevBtn = MakePagerBtn("\uE76B", InterfaceText.Get("上一项（←）", "Previous (←)"));
            var nextBtn = MakePagerBtn("\uE76C", InterfaceText.Get("下一项（→）", "Next (→)"));

            var pagerPill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = cardBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 2, 3, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = files.Count > 1 ? Visibility.Visible : Visibility.Collapsed,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    Children =
                    {
                        prevBtn,
                        new Border { Width = 1, Height = 12, Background = borderBrush, VerticalAlignment = VerticalAlignment.Center },
                        counterText,
                        new Border { Width = 1, Height = 12, Background = borderBrush, VerticalAlignment = VerticalAlignment.Center },
                        nextBtn
                    }
                }
            };

            var footerGrid = new Grid { ColumnSpacing = 12, Padding = new Thickness(16, 9, 16, 9) };
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footerGrid.Children.Add(metaPill);
            Grid.SetColumn(hintsStack, 1);
            footerGrid.Children.Add(hintsStack);
            Grid.SetColumn(pagerPill, 2);
            footerGrid.Children.Add(pagerPill);

            var footerBar = new Border
            {
                Background = subtleBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = footerGrid
            };

            var contentGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.Children.Add(headerBar);
            Grid.SetRow(viewportBorder, 1);
            contentGrid.Children.Add(viewportBorder);
            Grid.SetRow(compareBar, 2);
            contentGrid.Children.Add(compareBar);
            Grid.SetRow(footerBar, 3);
            contentGrid.Children.Add(footerBar);

            var rootGrid = new Grid
            {
                Name = "QuickLookShell",
                Background = dialogBrush,
                CornerRadius = new CornerRadius(12),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            rootGrid.Children.Add(contentGrid);

            double? customWidth = null, customHeight = null;
            double currentStageMaxHeight = 420;
            void ResizeDialog()
            {
                var size = xamlRoot.Size;
                var maxW = Math.Max(1, size.Width - 28);
                var maxH = Math.Max(1, size.Height - 28);
                var w = customWidth.HasValue ? Math.Clamp(customWidth.Value, Math.Min(500, maxW), maxW) : Math.Min(maxW, Math.Clamp(size.Width - 64, 380, 880));
                var h = customHeight.HasValue ? Math.Clamp(customHeight.Value, Math.Min(360, maxH), maxH) : Math.Min(maxH, Math.Clamp(size.Height - 64, 380, 680));
                rootGrid.Width = w;
                rootGrid.Height = h;
                currentStageMaxHeight = Math.Max(180, h - (compareBar.Visibility == Visibility.Visible ? 210 : 148));
                baseImage.MaxHeight = currentStageMaxHeight;
                compareOverlayImage.MaxHeight = currentStageMaxHeight;
                media?.SetMaxHeight(currentStageMaxHeight);
                textScroll.MaxHeight = currentStageMaxHeight;
                viewportBorder.MinHeight = Math.Min(240, currentStageMaxHeight);
                hintsStack.Visibility = w >= 600 ? Visibility.Visible : Visibility.Collapsed;
            }
            ResizeDialog();

            var dialog = ResizableDialogShell.CreateFramelessDialog(xamlRoot, activeTheme, rootGrid, cornerRadius: 12, minWidth: 0);
            DialogDismiss.Attach(dialog);
            ResizableDialogShell.Attach(
                dialog,
                rootGrid,
                minWidth: 500,
                minHeight: 360,
                onResized: (w, h) => { customWidth = w; customHeight = h; ResizeDialog(); },
                onReset: () => { customWidth = null; customHeight = null; ResizeDialog(); });

            rootChanged = (_, _) => ResizeDialog();
            xamlRoot.Changed += rootChanged;

            var shellInteraction = new WindowsFileInteraction();

            void UpdateHeaderMeta(string? extraDimension = null)
            {
                var file = files[index];
                titleText.Text = file.Name;
                ToolTipService.SetToolTip(titleText, file.Name);
                var folder = Path.GetDirectoryName(file.FullPath) ?? file.FullPath;
                dirText.Text = folder;
                ToolTipService.SetToolTip(dirText, file.FullPath);

                metaPillText.Text = QuickLookShared.FormatMetaText(file, extraDimension);

                counterText.Text = files.Count > 1 ? $"{index + 1} / {files.Count}" : string.Empty;
                prevBtn.IsEnabled = index > 0;
                nextBtn.IsEnabled = index < files.Count - 1;
            }
            UpdateHeaderMeta();

            async Task LoadCurrentAsync()
            {
                cts?.Cancel();
                cts?.Dispose();
                CleanupMedia();
                currentTextContent = string.Empty;
                textBlock.TextHighlighters.Clear();
                textBlock.Blocks.Clear();
                copyTextBtn.Visibility = Visibility.Collapsed;
                retry.Visibility = zoomViewer.Visibility = Visibility.Collapsed;
                textScroll.Visibility = Visibility.Collapsed;
                compareBar.Visibility = Visibility.Collapsed;
                curtainLine.Visibility = Visibility.Collapsed;

                if (!dialogOpen) return;

                cts = new CancellationTokenSource();
                var token = cts.Token;
                var file = files[index];
                UpdateHeaderMeta();

                baseImage.Source = null;
                compareOverlayImage.Source = null;
                statusText.Text = string.Empty;

                try { await Task.Delay(65, token); }
                catch (OperationCanceledException) { return; }
                hashBtn.IsEnabled = !file.IsFolder;
                if (file.IsFolder)
                {
                    ring.IsActive = true;
                    try
                    {
                        var summary = await Task.Run(() => QuickLookShared.SummarizeFolder(file.FullPath, token), token);
                        if (dialogOpen && !token.IsCancellationRequested)
                            statusText.Text = summary;
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { if (dialogOpen && !token.IsCancellationRequested) LoadFailed(ex.Message); }
                    finally { if (!token.IsCancellationRequested) ring.IsActive = false; }
                    return;
                }

                ring.IsActive = true;
                try
                {
                    if (Features.Search.SearchResultItem.Category(file) is 4 or 5)
                    {
                        if (!File.Exists(file.FullPath)) throw new FileNotFoundException(InterfaceText.Get("文件已移动或删除。", "The file was moved or deleted."), file.FullPath);
                        await Task.Yield();
                        if (!dialogOpen || token.IsCancellationRequested) return;

                        media.Start(
                            file.FullPath,
                            currentStageMaxHeight,
                            VerticalAlignment.Center,
                            owner.DispatcherQueue,
                            isAlive: () => dialogOpen && !token.IsCancellationRequested,
                            onFailed: LoadFailed);
                        return;
                    }

                    var isImage = Features.Search.SearchResultItem.Category(file) == 2;
                    var sourceDimsTask = isImage
                        ? Task.Run(() => PngImageSizing.TryReadSourceImageDimensions(file.FullPath, out int sw, out int sh) ? (sw, sh) : (0, 0), token)
                        : Task.FromResult((0, 0));

                    var edge = PngImageSizing.DisplayEdge(dialog.ActualWidth, currentStageMaxHeight, xamlRoot.RasterizationScale, 960);
                    var matchText = await SearchTextPreview.ReadAsync(file, contentQuery, token);
                    var result = matchText is not null
                        ? new PreviewResult(PreviewKind.Text, Text: matchText, Message: InterfaceText.Get("正文命中附近", "Text around the first match"))
                        : await App.FileProcessing.PreviewAsync(file.FullPath, edge, token);
                    token.ThrowIfCancellationRequested();
                    if (!dialogOpen) return;

                    if (result.Png is { } png)
                    {
                        var (sw, sh) = await sourceDimsTask;
                        var (bmp, target) = await PngImageSizing.DecodeBitmapAsync(png, edge, token);
                        if (!dialogOpen || token.IsCancellationRequested) return;
                        UpdateHeaderMeta(QuickLookShared.ImageMeta(result.Message, sw > 0 ? sw : target.Width, sh > 0 ? sh : target.Height));
                        baseImage.Source = bmp;
                        imageStage.Visibility = zoomViewer.Visibility = Visibility.Visible;
                        zoomViewer.ChangeView(0, 0, 1, disableAnimation: true);
                        WorkspaceMotion.AnimateFadeIn(imageStage, 180);

                        var ext = Path.GetExtension(file.Name).ToLowerInvariant();
                        if (compare && ext is (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tiff" or ".tif" or ".webp" or ".avif"))
                        {
                            var (format, quality) = conversion ?? (ConversionTarget.WebP, App.Preferences.Current.ImageQuality);
                            var sample = await Infrastructure.Engines.PreviewComparison.EncodeAsync(png, format, quality, token);
                            var (after, _) = await PngImageSizing.DecodeBitmapAsync(sample.DecodedPng, 1280, token);
                            if (!dialogOpen || token.IsCancellationRequested) return;

                            compareOverlayImage.Opacity = 1;
                            compareOverlayImage.Source = after;
                            var formatLabel = format == ConversionTarget.WebP ? "WebP" : format.ToString().ToUpperInvariant();
                            leftLabel.Text = $"{formatLabel} Q{quality} · {WorkspaceFile.FormatSize(sample.CompressedBytes)}";
                            rightLabel.Text = $"{InterfaceText.Get("原图预览", "Original preview")} · {sample.Width} × {sample.Height}";
                            compareBar.Visibility = Visibility.Visible;
                            curtainLine.Visibility = Visibility.Visible;
                            ResizeDialog();
                            owner.DispatcherQueue.TryEnqueue(UpdateCurtain);
                        }
                    }
                    else if (result.Kind == PreviewKind.Text)
                    {
                        if (!string.IsNullOrEmpty(result.Message)) UpdateHeaderMeta(result.Message);
                        currentTextContent = result.Text ?? string.Empty;
                        textScroll.Visibility = Visibility.Visible;
                        SearchTextPreview.Render(textBlock, textScroll, currentTextContent, file.FullPath, activeTheme, 12.5,
                            matchText is not null ? contentQuery!.Terms : null);
                        copyTextBtn.Visibility = string.IsNullOrEmpty(currentTextContent) ? Visibility.Collapsed : Visibility.Visible;
                        WorkspaceMotion.AnimateFadeIn(textScroll, 180);
                    }
                    else
                    {
                        statusText.Text = string.IsNullOrEmpty(result.Message)
                            ? InterfaceText.Get("此格式暂不支持内联渲染预览。", "An inline preview is unavailable for this format.")
                            : result.Message;
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { if (dialogOpen && !token.IsCancellationRequested) LoadFailed(ex.Message); }
                finally { if (!token.IsCancellationRequested) ring.IsActive = false; }
            }

            retry.Click += async (_, _) => await LoadCurrentAsync();
            stageBtn.Click += async (_, _) =>
            {
                var request = cts;
                stageBtn.IsEnabled = false;
                string message;
                try { message = App.StageFeedback(await App.StageFromLauncherAsync(files[index].FullPath)); }
                catch (Exception ex) { message = ex.Message; }
                if (!dialogOpen) return;
                stageBtn.IsEnabled = true;
                if (request != cts) return;
                var previous = metaPillText.Text;
                stageBtn.IsEnabled = false;
                metaPillText.Text = message;
                await Task.Delay(2000);
                if (!dialogOpen) return;
                stageBtn.IsEnabled = true;
                if (request == cts && metaPillText.Text == message) metaPillText.Text = previous;
            };
            copyTextBtn.Click += (_, _) =>
            {
                if (string.IsNullOrEmpty(currentTextContent)) return;
                try
                {
                    var pkg = new DataPackage();
                    pkg.SetText(currentTextContent);
                    Clipboard.SetContent(pkg);
                    WorkspaceMotion.FlashCopied(copyTextBtn);
                }
                catch (Exception error) { statusText.Text = error.Message; }
            };
            openBtn.Click += (_, _) =>
            {
                if (!dialogOpen) return;
                try { shellInteraction.Open(files[index]); dialog.Hide(); }
                catch (Exception ex) { statusText.Text = ex.Message; }
            };
            revealBtn.Click += (_, _) =>
            {
                if (!dialogOpen) return;
                try { shellInteraction.Reveal(files[index]); }
                catch (Exception ex) { statusText.Text = ex.Message; }
            };
            prevBtn.Click += async (_, _) => { if (dialogOpen && index > 0) { index--; await LoadCurrentAsync(); } };
            nextBtn.Click += async (_, _) => { if (dialogOpen && index < files.Count - 1) { index++; await LoadCurrentAsync(); } };
            closeBtn.Click += (_, _) => { if (dialogOpen) dialog.Hide(); };

            dialog.PreviewKeyDown += async (_, e) =>
            {
                if (!dialogOpen) return;
                if (e.Key is VirtualKey.Escape or VirtualKey.Space || IsPreviewShortcut(e.OriginalKey))
                { e.Handled = true; dialog.Hide(); }
                else if (e.Key == VirtualKey.F5) { e.Handled = true; await LoadCurrentAsync(); }
                else if (QuickLookShared.HandlesNavigation(e.OriginalSource, e.Key == VirtualKey.Enter)) return;
                else if (e.Key == VirtualKey.Enter)
                {
                    e.Handled = true;
                    try { shellInteraction.Open(files[index]); dialog.Hide(); }
                    catch (Exception ex) { statusText.Text = ex.Message; }
                }
                else if (e.Key == VirtualKey.Left && index > 0) { e.Handled = true; index--; await LoadCurrentAsync(); }
                else if (e.Key == VirtualKey.Right && index < files.Count - 1) { e.Handled = true; index++; await LoadCurrentAsync(); }
            };

            dialog.Opened += (_, _) =>
            {
                dialogOpen = true;
                stageGrid.Focus(FocusState.Programmatic);
                _ = LoadCurrentAsync();
            };
            dialog.Closing += (_, _) =>
            {
                dialogOpen = false;
                cts?.Cancel();
                baseImage.Source = compareOverlayImage.Source = null;
                textBlock.TextHighlighters.Clear();
                textBlock.Blocks.Clear();
                currentTextContent = string.Empty;
                CleanupMedia();
            };
            dialog.Closed += (_, _) =>
            {
                dialogOpen = false;
                CleanupMedia();
            };

            SearchFile? verify = null;
            hashBtn.Click += (_, _) => { verify = files[index]; dialog.Hide(); };
            await dialog.ShowAsync();
            if (verify != null) await Checksums.ChecksumDialog.ShowAsync(owner, [verify]);
        }
        catch (Exception error) { App.ReportFailure(error); }
        finally
        {
            dialogOpen = false;
            if (rootChanged is not null) xamlRoot.Changed -= rootChanged;
            cts?.Cancel();
            cts?.Dispose();
            CleanupMedia();
            open = false;
        }
    }
}
