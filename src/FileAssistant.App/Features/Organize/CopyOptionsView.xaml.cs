using System.ComponentModel;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Features.Organize;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace FileAssistant.App.Features.Organize;

public sealed partial class CopyOptionsView : UserControl
{
    public CopyViewModel ViewModel => App.Copy;
    public event EventHandler<FileInputTransferEventArgs>? FilesForNamingRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForConversionRequested;
    private readonly Controls.DebouncedPreviewTrigger previewTrigger;

    public CopyOptionsView()
    {
        InitializeComponent();
        previewTrigger = new Controls.DebouncedPreviewTrigger(
            this,
            debounceMs: 360,
            isBlocked: () => ViewModel.IsBusy || ViewModel.BuildPlanCommand.IsRunning,
            executeAsync: async () =>
            {
                if (ViewModel.ShowSettings && ViewModel.Plan is null && ViewModel.CanBuild)
                    await ViewModel.BuildPlanCommand.ExecuteAsync(null);
            });
        ActualThemeChanged += (_, _) => UpdateLayoutCardSurfaces();
        Loaded += (_, _) =>
        {
            Controls.WorkspaceMotion.AttachButtonsInSubtree(this, 0.97f);
            UpdateLayoutCardSurfaces();
            ViewModel.PlanInvalidated += Invalidated;
            ViewModel.PropertyChanged += Changed;
            _ = ViewModel.RefreshRecoveriesCommand.ExecuteAsync(null);
            previewTrigger.Request();
        };
        Unloaded += (_, _) =>
        {
            previewTrigger.Stop();
            ViewModel.PlanInvalidated -= Invalidated;
            ViewModel.PropertyChanged -= Changed;
        };
    }

    private void UpdateLayoutCardSurfaces()
    {
        if (!IsLoaded) return;
        var choiceBg = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "OpChoiceBrush");
        var borderBrush = Controls.ResizableDialogShell.ResolveBrush(ActualTheme, "WorkspaceBorderBrush");
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        ApplyCard(CardPreserve, ViewModel.IsLayoutPreserve);
        ApplyCard(CardGather, ViewModel.IsLayoutFlat);
        ApplyCard(CardClassify, ViewModel.IsLayoutClassify);
        ApplyCard(CardSkeleton, ViewModel.IsLayoutSkeleton);

        void ApplyCard(Border card, bool selected)
        {
            card.Background = selected ? choiceBg : transparent;
            card.BorderBrush = selected ? borderBrush : transparent;
        }
    }

    public void SetActive(bool value) =>
        previewTrigger.SetActive(value, ViewModel.Plan is null);

    private void Invalidated(object? sender, EventArgs e) => previewTrigger.Request();

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CopyViewModel.LayoutValue) or nameof(CopyViewModel.IsLayoutPreserve) or nameof(CopyViewModel.IsLayoutFlat) or nameof(CopyViewModel.IsLayoutClassify) or nameof(CopyViewModel.IsLayoutSkeleton))
            UpdateLayoutCardSurfaces();
        if (e.PropertyName == nameof(CopyViewModel.PanelTitle))
        {
            Panel.ScrollToTop();
            if (ViewModel.ShowSettings && ViewModel.Plan is null) previewTrigger.Request();
        }
        if (e.PropertyName == nameof(CopyViewModel.IsBusy) && !ViewModel.IsBusy)
            previewTrigger.OnBusyFinished(ViewModel.Plan is null);
        if (e.PropertyName == nameof(CopyViewModel.HasPendingItems) && ViewModel.HasPendingItems) Panel.ScrollToTop();
    }

    private void SelectCopyOperation_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        ViewModel.SetOperation(CopyOperation.Copy);
    }
    private void SelectMoveOperation_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        ViewModel.SetOperation(CopyOperation.Move);
    }

    private void LayoutChoice_Checked(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model && sender is RadioButton { Tag: string tag } && int.TryParse(tag, out var layout))
        {
            // Preserve legacy Extension default until explicitly changed by user.
            if (layout == 3 && model.LayoutValue == 2) return;
            model.LayoutValue = layout;
        }
    }

    private void GatherFilter_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<GatherFilter>(tag, out var filter))
            ViewModel.SelectGatherFilter(filter);
    }

    private void ClassifyBy_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<ClassifyPrimary>(tag, out var primary))
            ViewModel.SelectClassifyBy(primary);
    }

    private void SubDateLayer_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<ClassifyDateGranularity>(tag, out var layer))
            ViewModel.SelectSubDateLayer(layer);
    }

    private void DateGranularity_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<ClassifyDateGranularity>(tag, out var granularity))
            ViewModel.SelectDateGranularity(granularity);
    }

    private void NameMatchRule_Click(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).IsChecked = true;
        if (sender is ToggleButton { Tag: string tag } && Enum.TryParse<NameMatchRule>(tag, out var rule))
            ViewModel.SelectNameMatchRule(rule);
    }

    private async void PickDestination_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var paths = await FileInputSources.PickFolderAsync();
            if (paths.Count > 0) ViewModel.Destination = paths[0];
        }
        catch (Exception error) { ViewModel.Feedback = "无法选择目录，也可直接填写：" + error.Message; }
    }

    private async void Decide_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedPlanItem is { } item && Enum.TryParse<CopyDecision>((string)((Button)sender).Tag, out var decision))
            await ViewModel.DecideAsync(item.Id, decision);
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (RecoveryList.SelectedItem is CopyRecovery record) await ViewModel.RecoverAsync(record.Id, false);
        else ViewModel.Feedback = "请先选择一条恢复或撤回记录。";
    }

    private async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (RecoveryList.SelectedItem is not CopyRecovery record) { ViewModel.Feedback = "请先选择一条恢复或撤回记录。"; return; }
        var isMoveUndo = record.IsMoveUndo;
        var confirmed = await Controls.BentoDialog.ConfirmAsync(this, new Controls.BentoConfirmOptions
        {
            Title = isMoveUndo ? Settings.InterfaceText.Get("移除这条移动撤回记录？", "Remove this move-undo record?") : Settings.InterfaceText.Get("删除这份覆盖备份？", "Delete this overwrite backup?"),
            Subtitle = isMoveUndo
                ? Settings.InterfaceText.Get("移除后将不再显示此批次的一键撤回入口，已移动到目标目录的文件保持不变。", "Removing this record hides one-click undo for this batch; moved files remain untouched.")
                : Settings.InterfaceText.Get("删除后无法通过此记录恢复旧目标，当前目标文件保留。", "Deleting this backup prevents restoring the previous target file; the current file is kept."),
            Glyph = "\uE74D",
            Danger = true,
            Items = [isMoveUndo ? record.Target : record.Backup],
            PrimaryText = isMoveUndo ? Settings.InterfaceText.Get("移除记录", "Remove record") : Settings.InterfaceText.Get("删除备份", "Delete backup"),
            AutomationId = "CopyDiscardBackupConfirm"
        });
        if (confirmed)
            await ViewModel.RecoverAsync(record.Id, true);
    }

    private void HandoffToNaming_Click(object sender, RoutedEventArgs e)
    {
        var files = ViewModel.OutputFiles;
        if (files.Count > 0) FilesForNamingRequested?.Invoke(this, new(files));
    }

    private void HandoffToConversion_Click(object sender, RoutedEventArgs e)
    {
        var files = ViewModel.OutputFiles;
        if (files.Count > 0) FilesForConversionRequested?.Invoke(this, new(files));
    }

    private async void HandoffToStaging_Click(object sender, RoutedEventArgs e)
    {
        await Controls.BatchOutputHandoffCard.ImportToStagingAsync(this, ViewModel.OutputFiles, msg => ViewModel.Feedback = msg);
    }
}

/// <summary>Wraps progressive sub-option chips onto the next line cleanly when the right pane is narrow.</summary>
public sealed partial class OrganizeWrapPanel : Panel
{
    public double HorizontalGap { get; set; } = 5;
    public double VerticalGap { get; set; } = 5;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(new(availableSize.Width, double.PositiveInfinity));
        return LayoutChildren(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutChildren(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size LayoutChildren(double maxWidth, bool arrange)
    {
        double x = 0, y = 0, rowHeight = 0, maxUsedWidth = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            var w = Math.Min(maxWidth, child.DesiredSize.Width);
            var h = child.DesiredSize.Height;
            if (x > 0 && x + w > maxWidth)
            {
                x = 0;
                y += rowHeight + VerticalGap;
                rowHeight = 0;
            }
            if (arrange) child.Arrange(new(x, y, w, h));
            maxUsedWidth = Math.Max(maxUsedWidth, x + w);
            rowHeight = Math.Max(rowHeight, h);
            x += w + HorizontalGap;
        }
        return new(maxUsedWidth, y + rowHeight);
    }
}
