using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Features.Workspace;
using FileAssistant.App.Resources;
using FileAssistant.Core.Engines;
using FileAssistant.Core.Features.Search;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Storage.Streams;
using Windows.System;

namespace FileAssistant.App.Features.Preview;

/// <summary>
/// Standalone on-demand borderless QuickLook window triggered globally via Spacebar in Desktop / File Explorer.
/// Reuses FileKite's local preview engines & 8-theme palette, and releases all media/bitmap resources on close.
/// </summary>
internal sealed class GlobalQuickLookWindow : Window
{
    private List<SearchFile> files = [];
    private int index;
    private int displayVersion;
    private bool closed;
    private bool releasing;
    private CancellationTokenSource? loadCts;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? toastTimer;
    private readonly QuickLookShared.PreviewMediaSession media;

    private readonly Grid root;
    private readonly Grid headerBar;
    private readonly TextBlock titleText;
    private readonly TextBlock pathText;
    private readonly Image imageView;
    private readonly ScrollViewer zoomViewer;
    private readonly Button retry;
    private readonly StackPanel switchHints = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly ScrollViewer textScroll;
    private readonly RichTextBlock textBlock;
    private string currentTextContent = string.Empty;
    private ElementTheme activeTheme;
    private readonly Border mediaHost;
    private readonly StackPanel fallbackCard;
    private readonly FontIcon fallbackIcon;
    private readonly TextBlock fallbackTitle;
    private readonly TextBlock fallbackDetail;
    private readonly ProgressRing loadingRing;

    private readonly Border metaPill;
    private readonly TextBlock metaPillText;
    private readonly StackPanel keycapHints;
    private readonly TextBlock toastText;
    private readonly Border pagerCapsule;
    private readonly Button prevBtn;
    private readonly Button nextBtn;
    private readonly TextBlock counterText;
    private readonly Border pagerDivider1;
    private readonly Border pagerDivider2;

    private readonly ToggleButton pinBtn;
    private readonly Button stageBtn;
    private readonly Button hashBtn;
    private readonly Button copyTextBtn;
    private readonly Border footerBar;
    private readonly Border stage;
    private readonly WindowIcons icons;
    private readonly List<Border> keycapBorders = [];
    private readonly List<TextBlock> keycapLabels = [];
    private readonly List<(TextBlock Label, Func<string> Localize)> hintLabels = [];
    private readonly List<(ButtonBase Button, RoutedEventHandler Handler, Func<string> Tooltip)> buttonHandlers = [];

    public nint Hwnd { get; }
    public bool IsShown { get; private set; }
    public string? CurrentFilePath => files.Count > 0 && index >= 0 && index < files.Count ? files[index].FullPath : null;
    public event Action? Dismissed;

    public GlobalQuickLookWindow()
    {
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        icons = new(Hwnd);

        ExtendsContentIntoTitleBar = true;
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.IsMinimizable = false;
        presenter.IsMaximizable = true;
        presenter.IsResizable = true;
        presenter.IsAlwaysOnTop = true;

        titleText = new TextBlock
        {
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        pathText = new TextBlock
        {
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 1, 0, 0)
        };

        copyTextBtn = MakeHeaderIconButton("\uE8C8", () => InterfaceText.Get("复制文本内容", "Copy text content"), CopyTextContent);
        copyTextBtn.Visibility = Visibility.Collapsed;
        var openBtn = MakeHeaderIconButton("\uE8A7", () => InterfaceText.Get("用默认应用打开 (Enter)", "Open with default app (Enter)"), OpenCurrent);
        var revealBtn = MakeHeaderIconButton("\uE838", () => InterfaceText.Get("在资源管理器中定位", "Reveal in File Explorer"), RevealCurrent);
        stageBtn = MakeHeaderIconButton("\uE8F7", () => InterfaceText.Get("加入纸鸢暂存区", "Add to FileKite Staging"), () => _ = StageCurrentAsync());
        pinBtn = new ToggleButton
        {
            Content = new FontIcon { Glyph = "\uE718", FontSize = 13 },
            Style = (Style)Application.Current.Resources["TitleBarChromeToggleStyle"],
            IsChecked = true,
            Width = 30,
            Height = 30
        };
        BindClick(pinBtn, () => presenter.IsAlwaysOnTop = pinBtn.IsChecked == true,
            () => InterfaceText.Get("置顶预览窗", "Always on top"));

        var titleGrid = new Grid { VerticalAlignment = VerticalAlignment.Center };
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.Children.Add(titleText);
        Grid.SetColumn(pathText, 1);
        titleGrid.Children.Add(pathText);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 140, 0) };
        actions.Children.Add(copyTextBtn);
        actions.Children.Add(openBtn);
        actions.Children.Add(revealBtn);
        hashBtn = MakeHeaderIconButton("\uE9D9", () => Checksums.ChecksumDialog.Title, async () =>
        {
            if (root != null && CurrentFilePath != null) await Checksums.ChecksumDialog.ShowAsync(root, [files[index]], Hwnd);
        });
        actions.Children.Add(hashBtn);
        actions.Children.Add(stageBtn);
        actions.Children.Add(pinBtn);

        headerBar = new Grid { Height = 44, Padding = new Thickness(16, 4, 8, 4), ColumnSpacing = 8 };
        headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerBar.Children.Add(titleGrid);
        Grid.SetColumn(actions, 1);
        headerBar.Children.Add(actions);

        imageView = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        textBlock = new RichTextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        textScroll = new ScrollViewer
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(18),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = textBlock
        };
        mediaHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        media = new QuickLookShared.PreviewMediaSession(mediaHost, "GlobalQuickLook");

        fallbackIcon = new FontIcon { Glyph = "\uE8A5", FontSize = 40, HorizontalAlignment = HorizontalAlignment.Center };
        fallbackTitle = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
        fallbackDetail = new TextBlock { FontSize = 12.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 };
        fallbackCard = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        fallbackCard.Children.Add(fallbackIcon);
        fallbackCard.Children.Add(fallbackTitle);
        fallbackCard.Children.Add(fallbackDetail);
        retry = new Button { HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        BindClick(retry, () => _ = LoadCurrentAsync(), () => QuickLookShared.RetryLabel);
        fallbackCard.Children.Add(retry);

        loadingRing = new ProgressRing { Width = 34, Height = 34, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsActive = false };

        stage = new Border
        {
            Margin = new Thickness(14, 4, 14, 10),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10)
        };
        var stageGrid = new Grid();
        zoomViewer = QuickLookShared.ZoomViewer(imageView);
        stageGrid.Children.Add(zoomViewer);
        stageGrid.Children.Add(textScroll);
        stageGrid.Children.Add(mediaHost);
        stageGrid.Children.Add(fallbackCard);
        stageGrid.Children.Add(loadingRing);
        stage.Child = stageGrid;

        // Gallery info footer: Left meta capsule · Center keycap hints · Right segmented pager [ < | 3 / 12 | > ]
        metaPillText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        metaPill = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = metaPillText
        };

        keycapHints = BuildKeycapHints();
        toastText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed
        };
        var centerHost = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        centerHost.Children.Add(keycapHints);
        centerHost.Children.Add(toastText);

        prevBtn = MakePagerButton("\uE76B", () => InterfaceText.Get("上一个", "Previous"), () => Step(-1));
        nextBtn = MakePagerButton("\uE76C", () => InterfaceText.Get("下一个", "Next"), () => Step(1));
        counterText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(9, 0, 9, 0)
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(counterText, FontNumeralAlignment.Tabular);
        pagerDivider1 = new Border { Width = 1, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        pagerDivider2 = new Border { Width = 1, Height = 14, VerticalAlignment = VerticalAlignment.Center };

        var pagerStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pagerStack.Children.Add(prevBtn);
        pagerStack.Children.Add(pagerDivider1);
        pagerStack.Children.Add(counterText);
        pagerStack.Children.Add(pagerDivider2);
        pagerStack.Children.Add(nextBtn);

        pagerCapsule = new Border
        {
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = pagerStack
        };

        var footerGrid = new Grid { ColumnSpacing = 10 };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.Children.Add(metaPill);
        Grid.SetColumn(centerHost, 1);
        footerGrid.Children.Add(centerHost);
        Grid.SetColumn(pagerCapsule, 2);
        footerGrid.Children.Add(pagerCapsule);

        footerBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 8, 14, 9),
            Child = footerGrid
        };

        root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(headerBar);
        Grid.SetRow(stage, 1);
        root.Children.Add(stage);
        Grid.SetRow(footerBar, 2);
        root.Children.Add(footerBar);

        root.PreviewKeyDown += OnPreviewKeyDown;
        Content = root;
        SetTitleBar(headerBar);
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
    }

    public void ShowPreview(IReadOnlyList<SearchFile> nextFiles, int nextIndex, nint foreground)
    {
        if (closed || releasing) return;
        var settings = App.Preferences.Current;
        activeTheme = WorkspaceMaterials.IsActiveLightTheme(settings) ? ElementTheme.Light : ElementTheme.Dark;
        root.RequestedTheme = activeTheme;
        if (settings.Mica && MicaController.IsSupported())
            SystemBackdrop ??= new MicaBackdrop { Kind = MicaKind.BaseAlt };
        else SystemBackdrop = null;
        ApplyThemeBrushes(activeTheme, stage);
        foreach (var (button, _, localize) in buttonHandlers)
        {
            var tooltip = localize();
            ToolTipService.SetToolTip(button, tooltip);
            AutomationProperties.SetName(button, tooltip);
        }
        foreach (var (label, localize) in hintLabels) label.Text = localize();
        try
        {
            icons.SetIcon(AppIconAssets.Ico(settings.AppIcon), path => AppWindow.SetIcon(path),
                handle => AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(handle)));
        }
        catch (Exception error) { App.LogWarning("GlobalQuickLook.Icon", error); }
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        if (presenter.State != OverlappedPresenterState.Restored) presenter.Restore();
        pinBtn.IsChecked = presenter.IsAlwaysOnTop = true;
        stageBtn.IsEnabled = true;
        retry.Content = QuickLookShared.RetryLabel;
        IsShown = true;
        UpdateFiles(nextFiles, nextIndex, foreground);
        AppWindow.Show();
        BringToFront();
    }

    public void UpdateFiles(IReadOnlyList<SearchFile> nextFiles, int nextIndex, nint foreground)
    {
        if (!IsShown) return;
        PositionCentered(foreground);
        files.Clear();
        files.AddRange(nextFiles);
        index = Math.Clamp(nextIndex, 0, Math.Max(0, files.Count - 1));
        _ = LoadCurrentAsync();
    }

    public void BringToFront()
    {
        if (!IsShown) return;
        try
        {
            Activate();
            NativeWindowChrome.SetForeground(Hwnd);
        }
        catch (Exception error) { App.LogWarning("GlobalQuickLook.BringToFront", error); }
    }

    public void ClosePreview()
    {
        if (!IsShown) return;
        IsShown = false;
        ClearPreview();
        AppWindow.Hide();
        Dismissed?.Invoke();
    }

    public void Release()
    {
        if (closed || releasing) return;
        releasing = true;
        icons.Dispose();
        Close();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (releasing) return;
        args.Cancel = true;
        ClosePreview();
    }

    private StackPanel BuildKeycapHints()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        AddKeycap(row, "Space");
        AddHintText(row, () => InterfaceText.Get("关闭 ·", "Close ·"));
        row.Children.Add(switchHints);
        AddKeycap(switchHints, "←");
        AddKeycap(switchHints, "→");
        AddHintText(switchHints, () => InterfaceText.Get("切换 ·", "Switch ·"));
        AddKeycap(row, "Enter");
        AddHintText(row, () => InterfaceText.Get("打开", "Open"));
        return row;
    }

    private void AddKeycap(StackPanel row, string text)
    {
        var lbl = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var cap = new Border
        {
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = lbl
        };
        keycapBorders.Add(cap);
        keycapLabels.Add(lbl);
        row.Children.Add(cap);
    }

    private void AddHintText(StackPanel row, Func<string> localize)
    {
        var tb = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) };
        hintLabels.Add((tb, localize));
        keycapLabels.Add(tb);
        row.Children.Add(tb);
    }

    private Button MakePagerButton(string glyph, Func<string> tip, Action onClick)
    {
        var btn = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 10.5 },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Width = 28,
            Height = 26,
            MinWidth = 28,
            MinHeight = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5)
        };
        BindClick(btn, onClick, tip);
        return btn;
    }

    private void BindClick(ButtonBase button, Action action, Func<string> tooltip)
    {
        RoutedEventHandler handler = (_, _) => action();
        button.Click += handler;
        buttonHandlers.Add((button, handler, tooltip));
    }

    private void ApplyThemeBrushes(ElementTheme theme, Border stage)
    {
        var textBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceTextBrush");
        var secondaryBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceSecondaryBrush");
        var surfaceBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceSurfaceBrush");
        var subtleBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceSubtleBrush");
        var cardBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceCardBrush");
        var borderBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceBorderBrush");
        var accentBrush = WorkspaceMaterials.ThemeBrush(theme, "WorkspaceAccentBrush");

        root.Background = SystemBackdrop is null
            ? WorkspaceMaterials.ThemeBrush(theme, "WorkspaceDialogBrush")
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        titleText.Foreground = textBrush;
        pathText.Foreground = secondaryBrush;
        counterText.Foreground = textBrush;
        textBlock.Foreground = textBrush;
        fallbackIcon.Foreground = accentBrush;
        fallbackTitle.Foreground = textBrush;
        fallbackDetail.Foreground = secondaryBrush;
        toastText.Foreground = accentBrush;
        stage.Background = surfaceBrush;
        stage.BorderBrush = borderBrush;

        footerBar.Background = subtleBrush;
        footerBar.BorderBrush = borderBrush;
        metaPill.Background = cardBrush;
        metaPill.BorderBrush = borderBrush;
        metaPillText.Foreground = secondaryBrush;
        pagerCapsule.Background = cardBrush;
        pagerCapsule.BorderBrush = borderBrush;
        pagerDivider1.Background = borderBrush;
        pagerDivider2.Background = borderBrush;

        foreach (var cap in keycapBorders)
        {
            cap.Background = cardBrush;
            cap.BorderBrush = borderBrush;
        }
        foreach (var lbl in keycapLabels)
        {
            lbl.Foreground = keycapBorders.Any(b => ReferenceEquals(b.Child, lbl)) ? textBrush : secondaryBrush;
        }

        if (AppWindow.TitleBar is { } tb)
        {
            tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            var fg = theme == ElementTheme.Light ? Windows.UI.Color.FromArgb(255, 37, 38, 32) : Windows.UI.Color.FromArgb(255, 242, 243, 246);
            tb.ButtonForegroundColor = fg;
            tb.ButtonHoverForegroundColor = fg;
        }
    }

    private void ShowToast(string message)
    {
        if (!IsShown) return;
        toastText.Text = message;
        keycapHints.Visibility = Visibility.Collapsed;
        toastText.Visibility = Visibility.Visible;
        toastTimer ??= CreateToastTimer();
        toastTimer.Stop();
        toastTimer.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateToastTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(2.2);
        timer.IsRepeating = false;
        timer.Tick += OnToastTick;
        return timer;
    }

    private void OnToastTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (!IsShown) return;
        toastText.Visibility = Visibility.Collapsed;
        keycapHints.Visibility = Visibility.Visible;
    }

    private void PositionCentered(nint foreground)
    {
        var target = foreground == 0 ? AppWindow.Id : Microsoft.UI.Win32Interop.GetWindowIdFromWindow(foreground);
        var area = DisplayArea.GetFromWindowId(target, DisplayAreaFallback.Nearest);
        var work = area.WorkArea;
        var monitor = Microsoft.UI.Win32Interop.GetMonitorFromDisplayId(area.DisplayId);
        double scale = NativeWindowChrome.GetScaleForMonitor(monitor, Hwnd);
        int w = Math.Min((int)(work.Width * 0.84), (int)Math.Round(900 * scale));
        int h = Math.Min((int)(work.Height * 0.84), (int)Math.Round(650 * scale));
        w = Math.Max(w, Math.Min(work.Width, (int)Math.Round(540 * scale)));
        h = Math.Max(h, Math.Min(work.Height, (int)Math.Round(420 * scale)));
        AppWindow.MoveAndResize(new RectInt32(
            work.X + (work.Width - w) / 2,
            work.Y + (work.Height - h) / 2,
            w, h));
    }

    private Button MakeHeaderIconButton(string glyph, Func<string> tip, Action onClick)
    {
        var btn = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 13.5 },
            Style = (Style)Application.Current.Resources["TitleBarChromeIconStyle"],
            Width = 30,
            Height = 30
        };
        BindClick(btn, onClick, tip);
        return btn;
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Space or VirtualKey.Escape)
        {
            e.Handled = true;
            ClosePreview();
        }
        else if (e.Key == VirtualKey.F5)
        {
            e.Handled = true;
            _ = LoadCurrentAsync();
        }
        else if (QuickLookShared.HandlesNavigation(e.OriginalSource, e.Key == VirtualKey.Enter)) return;
        else if (e.Key == VirtualKey.Left)
        {
            e.Handled = true;
            Step(-1);
        }
        else if (e.Key == VirtualKey.Right)
        {
            e.Handled = true;
            Step(1);
        }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            OpenCurrent();
        }
    }

    private void Step(int delta)
    {
        if (files.Count <= 1 || !IsShown) return;
        int next = Math.Clamp(index + delta, 0, files.Count - 1);
        if (next == index) return;
        index = next;
        displayVersion++;
        stageBtn.IsEnabled = true;
        _ = LoadCurrentAsync();
    }

    private void OpenCurrent()
    {
        if (files.Count == 0) return;
        try
        {
            new WindowsFileInteraction().Open(files[index]);
            ClosePreview();
        }
        catch (Exception error) { ShowToast(error.Message); }
    }

    private void RevealCurrent()
    {
        if (files.Count == 0) return;
        try
        {
            new WindowsFileInteraction().Reveal(files[index]);
            ClosePreview();
        }
        catch (Exception error) { ShowToast(error.Message); }
    }

    private void CopyTextContent()
    {
        if (!IsShown || string.IsNullOrEmpty(currentTextContent)) return;
        try
        {
            new WindowsFileInteraction().CopyText(currentTextContent);
            ShowToast(InterfaceText.Get("已复制文本内容 ✓", "Text copied ✓"));
        }
        catch (Exception error)
        {
            ShowToast(error.Message);
        }
    }

    private async Task StageCurrentAsync()
    {
        if (files.Count == 0 || !IsShown) return;
        int version = displayVersion;
        try
        {
            stageBtn.IsEnabled = false;
            var report = await App.StageFromLauncherAsync(files[index].FullPath);
            if (displayVersion == version) ShowToast(App.StageFeedback(report));
        }
        catch (Exception error)
        {
            if (displayVersion == version) ShowToast(error.Message);
        }
        finally
        {
            if (displayVersion == version) stageBtn.IsEnabled = true;
        }
    }

    private static string ShortParent(string fullPath)
    {
        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir)) return "";
        var parts = dir.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 2 ? dir : string.Join(Path.DirectorySeparatorChar, parts[^2..]);
    }

    private async Task LoadCurrentAsync()
    {
        loadCts?.Cancel();
        CleanupMedia();

        imageView.Source = null;
        retry.Visibility = zoomViewer.Visibility = imageView.Visibility = Visibility.Collapsed;
        currentTextContent = string.Empty;
        textBlock.Blocks.Clear();
        textScroll.Visibility = Visibility.Collapsed;
        fallbackCard.Visibility = Visibility.Collapsed;
        copyTextBtn.Visibility = Visibility.Collapsed;

        if (!IsShown || files.Count == 0) return;
        var file = files[index];
        hashBtn.IsEnabled = !file.IsFolder;

        Title = file.Name + " · " + InterfaceText.Brand;
        titleText.Text = file.Name;
        pathText.Text = ShortParent(file.FullPath);
        ToolTipService.SetToolTip(titleText, file.FullPath);
        ToolTipService.SetToolTip(pathText, file.FullPath);

        metaPillText.Text = QuickLookShared.FormatMetaText(file, separator: " · ");
        ToolTipService.SetToolTip(metaPill, file.FullPath);

        switchHints.Visibility = pagerCapsule.Visibility = files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        counterText.Text = $"{index + 1} / {files.Count}";
        prevBtn.IsEnabled = index > 0;
        nextBtn.IsEnabled = index < files.Count - 1;
        toastTimer?.Stop();
        toastText.Visibility = Visibility.Collapsed;
        keycapHints.Visibility = Visibility.Visible;

        using var request = new CancellationTokenSource();
        loadCts = request;
        var token = request.Token;

        void CompleteLoad()
        {
            if (!ReferenceEquals(loadCts, request)) return;
            loadCts = null;
            if (IsShown) loadingRing.IsActive = false;
        }

        try { await Task.Delay(65, token); }
        catch (OperationCanceledException) { CompleteLoad(); return; }
        if (file.IsFolder)
        {
            loadingRing.IsActive = true;
            try
            {
                var summary = await Task.Run(() => QuickLookShared.SummarizeFolder(file.FullPath, token), token);
                if (!IsShown || token.IsCancellationRequested) return;
                fallbackIcon.Glyph = "\uE8B7";
                fallbackTitle.Text = file.Name;
                fallbackDetail.Text = summary;
                fallbackCard.Visibility = Visibility.Visible;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (IsShown && !token.IsCancellationRequested) ShowFallback("\uE8B7", file.Name, error.Message, failed: true);
            }
            finally { CompleteLoad(); }
            return;
        }

        loadingRing.IsActive = true;
        try
        {
            if (Search.SearchResultItem.Category(file) is 4 or 5)
            {
                if (!File.Exists(file.FullPath)) throw new FileNotFoundException(InterfaceText.Get("文件已移动或删除。", "File moved or deleted."), file.FullPath);
                await Task.Yield();
                if (!IsShown || token.IsCancellationRequested) return;

                media.Start(
                    file.FullPath,
                    maxHeight: null,
                    VerticalAlignment.Stretch,
                    DispatcherQueue,
                    isAlive: () => IsShown && !token.IsCancellationRequested,
                    onFailed: msg => ShowFallback("\uE8A5", file.Name, msg, failed: true));
                return;
            }

            var isImage = Search.SearchResultItem.Category(file) == 2;
            var sourceDimsTask = isImage
                ? Task.Run(() => PngImageSizing.TryReadSourceImageDimensions(file.FullPath, out int sw, out int sh) ? (sw, sh) : (0, 0), token)
                : Task.FromResult((0, 0));

            var edge = PngImageSizing.DisplayEdge(root.ActualWidth, root.ActualHeight, root.XamlRoot?.RasterizationScale ?? 1, 1280);
            var result = await App.FileProcessing.PreviewAsync(file.FullPath, edge, token);
            token.ThrowIfCancellationRequested();
            if (!IsShown) return;

            if (result.Png is { } png)
            {
                var (srcW, srcH) = await sourceDimsTask;
                var (bmp, sizing) = await PngImageSizing.DecodeBitmapAsync(png, edge, token);
                if (!IsShown || token.IsCancellationRequested) return;
                imageView.Source = bmp;
                imageView.Visibility = zoomViewer.Visibility = Visibility.Visible;
                zoomViewer.ChangeView(0, 0, 1, disableAnimation: true);

                int dispW = srcW > 0 ? srcW : sizing.Width;
                int dispH = srcH > 0 ? srcH : sizing.Height;
                metaPillText.Text = QuickLookShared.FormatMetaText(file,
                    QuickLookShared.ImageMeta(result.Message, isImage ? dispW : 0, isImage ? dispH : 0), " · ");
            }
            else if (result.Kind == PreviewKind.Text)
            {
                if (!string.IsNullOrEmpty(result.Message))
                    metaPillText.Text = QuickLookShared.FormatMetaText(file, result.Message, " · ");
                currentTextContent = result.Text ?? string.Empty;
                CodeSyntaxHighlighter.Populate(textBlock, currentTextContent, file.FullPath, activeTheme, 12.5);
                textScroll.Visibility = Visibility.Visible;
                textScroll.Focus(FocusState.Programmatic);
                textScroll.ChangeView(null, 0, null, disableAnimation: true);
                copyTextBtn.Visibility = string.IsNullOrEmpty(currentTextContent) ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                ShowFallback("\uE8A5", file.Name, string.IsNullOrWhiteSpace(result.Message)
                    ? InterfaceText.Get("此文件格式暂不支持快速内容预览，可按 Enter 使用默认应用打开。", "Content preview unavailable for this file type. Press Enter to open.")
                    : result.Message);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsShown && !token.IsCancellationRequested) ShowFallback("\uE8A5", file.Name, error.Message, failed: true);
        }
        finally
        {
            CompleteLoad();
        }
    }

    private void ShowFallback(string glyph, string title, string detail, bool failed = false)
    {
        fallbackIcon.Glyph = glyph;
        fallbackTitle.Text = title;
        if (failed) CleanupMedia();
        fallbackDetail.Text = detail;
        retry.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        fallbackCard.Visibility = Visibility.Visible;
    }

    private void CleanupMedia() => media.Cleanup();

    private void ClearPreview()
    {
        displayVersion++;
        toastTimer?.Stop();
        loadCts?.Cancel();
        loadCts = null;
        CleanupMedia();
        imageView.Source = null;
        zoomViewer.Visibility = imageView.Visibility = textScroll.Visibility = fallbackCard.Visibility = Visibility.Collapsed;
        textBlock.Blocks.Clear();
        currentTextContent = string.Empty;
        files = [];
        Title = titleText.Text = pathText.Text = metaPillText.Text = toastText.Text = fallbackTitle.Text = fallbackDetail.Text = "";
        ToolTipService.SetToolTip(titleText, null);
        ToolTipService.SetToolTip(pathText, null);
        ToolTipService.SetToolTip(metaPill, null);
        loadingRing.IsActive = false;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (closed) return;
        closed = true;
        IsShown = false;
        Closed -= OnClosed;
        AppWindow.Closing -= OnClosing;
        root.PreviewKeyDown -= OnPreviewKeyDown;
        foreach (var (button, handler, _) in buttonHandlers) button.Click -= handler;
        buttonHandlers.Clear();
        ClearPreview();
        if (toastTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnToastTick;
        }
        toastTimer = null;
        SetTitleBar(null);
        SystemBackdrop = null;
        Content = null;
        Dismissed = null;
    }
}
