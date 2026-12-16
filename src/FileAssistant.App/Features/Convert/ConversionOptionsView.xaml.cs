using System.ComponentModel;
using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.Convert;

public sealed partial class ConversionOptionsView : UserControl
{
    private readonly DebouncedPreviewTrigger previewTrigger;
    private ConversionViewModel? observedModel;

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(nameof(ViewModel), typeof(ConversionViewModel),
        typeof(ConversionOptionsView), new PropertyMetadata(null, (owner, _) =>
        {
            var view = (ConversionOptionsView)owner;
            view.Bindings.Update();
            view.AttachPreviewModel();
        }));
    public ConversionViewModel ViewModel { get => (ConversionViewModel)GetValue(ViewModelProperty); set => SetValue(ViewModelProperty, value); }
    public event EventHandler<FileInputTransferEventArgs>? FilesForNamingRequested;
    public event EventHandler<FileInputTransferEventArgs>? FilesForCopyRequested;

    private void SelectType_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ConversionTypeChoice choice }) ViewModel.SelectType(choice);
    }

    public ConversionOptionsView()
    {
        InitializeComponent();
        previewTrigger = new DebouncedPreviewTrigger(
            this,
            debounceMs: 400,
            isBlocked: () => ViewModel is null || ViewModel.IsBusy || ViewModel.BuildPlanCommand.IsRunning,
            executeAsync: async () =>
            {
                if (ViewModel is { CanBuildPlan: true, ShowSettings: true, Plan: null })
                    await ViewModel.BuildPlanCommand.ExecuteAsync(null);
            });
        Loaded += (_, _) => { WorkspaceMotion.AttachButtonsInSubtree(this, 0.97f); AttachPreviewModel(); };
        Unloaded += (_, _) => { previewTrigger.Stop(); DetachPreviewModel(); };
    }

    public void SetPreviewActive(bool active) =>
        previewTrigger.SetActive(active, ViewModel?.Plan is null);

    private void AttachPreviewModel()
    {
        if (!IsLoaded || ReferenceEquals(observedModel, ViewModel)) return;
        DetachPreviewModel();
        observedModel = ViewModel;
        if (observedModel is null) return;
        observedModel.PlanInvalidated += PlanInvalidated;
        observedModel.PropertyChanged += PreviewModelChanged;
        if (observedModel.Plan is null) previewTrigger.Request();
    }

    private void DetachPreviewModel()
    {
        if (observedModel is null) return;
        observedModel.PlanInvalidated -= PlanInvalidated;
        observedModel.PropertyChanged -= PreviewModelChanged;
        observedModel = null;
    }

    private void PlanInvalidated(object? sender, EventArgs e) => previewTrigger.Request();

    private void PreviewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ConversionViewModel.IsExecuting) or nameof(ConversionViewModel.ShowResultPanel))
            Panel.ScrollToTop();
        if (e.PropertyName == nameof(ConversionViewModel.IsBusy) && !ViewModel.IsBusy)
            previewTrigger.OnBusyFinished(ViewModel.Plan is null);
    }

    private void ToggleAdvanced_Click(object sender, RoutedEventArgs e)
    {
        var open = AdvancedBody.Visibility != Visibility.Visible;
        AdvancedBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AdvancedChevron.Glyph = open ? "\uE70D" : "\uE76C";
        if (open)
        {
            WorkspaceMotion.AlignSingleLineInputs(AdvancedBody);
            WorkspaceMotion.AnimateFadeIn(AdvancedBody, 160);
        }
    }

    private void ScenarioPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Tag: string preset })
            ViewModel?.ApplyScenarioPreset(preset);
    }

    private async void PickOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var paths = await FileInputSources.PickFolderAsync();
            if (paths.Count > 0) ViewModel.OutputDirectory = paths[0];
        }
        catch (Exception) { ViewModel.Feedback = "无法打开目录选择器，也可以直接填写输出文件夹。"; }
    }

    private void HandoffToNaming_Click(object sender, RoutedEventArgs e)
    {
        var files = ViewModel?.OutputFiles;
        if (files is { Count: > 0 }) FilesForNamingRequested?.Invoke(this, new(files));
    }

    private void HandoffToCopy_Click(object sender, RoutedEventArgs e)
    {
        var files = ViewModel?.OutputFiles;
        if (files is { Count: > 0 }) FilesForCopyRequested?.Invoke(this, new(files));
    }

    private async void HandoffToStaging_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model)
            await BatchOutputHandoffCard.ImportToStagingAsync(this, model.OutputFiles, msg => model.Feedback = msg);
    }
}
