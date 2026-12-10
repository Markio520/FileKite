using System.Windows.Input;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.FileCollections;
using FileAssistant.Core.Features.Search;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Controls;

/// <summary>
/// Shared 2×2 post-execution handoff card used across Convert, Naming, and Copy/Organize panels.
/// </summary>
public sealed partial class BatchOutputHandoffCard : UserControl
{
    public static readonly DependencyProperty PrimaryGlyphProperty = DependencyProperty.Register(
        nameof(PrimaryGlyph), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("\uE8AC", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty PrimaryTextProperty = DependencyProperty.Register(
        nameof(PrimaryText), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty PrimaryNameProperty = DependencyProperty.Register(
        nameof(PrimaryName), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty PrimaryTipProperty = DependencyProperty.Register(
        nameof(PrimaryTip), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty SecondaryGlyphProperty = DependencyProperty.Register(
        nameof(SecondaryGlyph), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("\uE8C8", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty SecondaryTextProperty = DependencyProperty.Register(
        nameof(SecondaryText), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty SecondaryNameProperty = DependencyProperty.Register(
        nameof(SecondaryName), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty SecondaryTipProperty = DependencyProperty.Register(
        nameof(SecondaryTip), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty StageTipProperty = DependencyProperty.Register(
        nameof(StageTip), typeof(string), typeof(BatchOutputHandoffCard),
        new PropertyMetadata("将本次生成的新文件加入暂存区，方便后续跨模块复用", (d, _) => ((BatchOutputHandoffCard)d).SyncLabels()));

    public static readonly DependencyProperty ShowOutputsCommandProperty = DependencyProperty.Register(
        nameof(ShowOutputsCommand), typeof(ICommand), typeof(BatchOutputHandoffCard), new PropertyMetadata(null));

    public string PrimaryGlyph { get => (string)GetValue(PrimaryGlyphProperty); set => SetValue(PrimaryGlyphProperty, value); }
    public string PrimaryText { get => (string)GetValue(PrimaryTextProperty); set => SetValue(PrimaryTextProperty, value); }
    public string PrimaryName { get => (string)GetValue(PrimaryNameProperty); set => SetValue(PrimaryNameProperty, value); }
    public string PrimaryTip { get => (string)GetValue(PrimaryTipProperty); set => SetValue(PrimaryTipProperty, value); }

    public string SecondaryGlyph { get => (string)GetValue(SecondaryGlyphProperty); set => SetValue(SecondaryGlyphProperty, value); }
    public string SecondaryText { get => (string)GetValue(SecondaryTextProperty); set => SetValue(SecondaryTextProperty, value); }
    public string SecondaryName { get => (string)GetValue(SecondaryNameProperty); set => SetValue(SecondaryNameProperty, value); }
    public string SecondaryTip { get => (string)GetValue(SecondaryTipProperty); set => SetValue(SecondaryTipProperty, value); }

    public string StageTip { get => (string)GetValue(StageTipProperty); set => SetValue(StageTipProperty, value); }
    public ICommand? ShowOutputsCommand { get => (ICommand?)GetValue(ShowOutputsCommandProperty); set => SetValue(ShowOutputsCommandProperty, value); }

    public event RoutedEventHandler? PrimaryClick;
    public event RoutedEventHandler? SecondaryClick;
    public event RoutedEventHandler? StageClick;

    public BatchOutputHandoffCard()
    {
        InitializeComponent();
        SyncLabels();
    }

    private void SyncLabels()
    {
        if (PrimaryButton is null) return;
        PrimaryIcon.Glyph = PrimaryGlyph;
        WorkspaceLocalization.SetText(PrimaryLabel, PrimaryText);
        if (!string.IsNullOrEmpty(PrimaryName)) WorkspaceLocalization.SetName(PrimaryButton, PrimaryName);
        if (!string.IsNullOrEmpty(PrimaryTip)) WorkspaceLocalization.SetTip(PrimaryButton, PrimaryTip);

        SecondaryIcon.Glyph = SecondaryGlyph;
        WorkspaceLocalization.SetText(SecondaryLabel, SecondaryText);
        if (!string.IsNullOrEmpty(SecondaryName)) WorkspaceLocalization.SetName(SecondaryButton, SecondaryName);
        if (!string.IsNullOrEmpty(SecondaryTip)) WorkspaceLocalization.SetTip(SecondaryButton, SecondaryTip);

        if (!string.IsNullOrEmpty(StageTip)) WorkspaceLocalization.SetTip(StageButton, StageTip);
    }

    private void PrimaryButton_Click(object sender, RoutedEventArgs e) => PrimaryClick?.Invoke(this, e);
    private void SecondaryButton_Click(object sender, RoutedEventArgs e) => SecondaryClick?.Invoke(this, e);
    private void StageButton_Click(object sender, RoutedEventArgs e) => StageClick?.Invoke(this, e);

    public static async Task ImportToStagingAsync(FrameworkElement owner, IReadOnlyList<SearchFile>? files, Action<string> setFeedback)
    {
        if (files is not { Count: > 0 }) return;
        try
        {
            var bundle = FileCollectionBundle.FromFiles(files);
            var report = await FileCollectionDialogs.ImportAsync(App.Workspace, bundle, owner);
            if (report is not null) setFeedback($"新文件已加入暂存区：{report.Summary}");
        }
        catch (Exception)
        {
            setFeedback("无法打开暂存区目录选择器，请稍后重试。");
        }
    }
}
