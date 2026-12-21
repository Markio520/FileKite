using FileAssistant.App.Features.Presets;
using FileAssistant.App.Features.Workspace;
using FileAssistant.Core.Presets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FileAssistant.App.Features.FileInput;

public sealed partial class FileInputView
{
    private void Presets_Loaded(object sender, RoutedEventArgs e)
    {
        var label = ViewModel.IsStaging ? PresetDialog.Apply : PresetDialog.Save + " · " + PresetDialog.Manage;
        AutomationProperties.SetName((Button)sender, label);
        ToolTipService.SetToolTip((Button)sender, label);
    }

    private void Presets_Opening(object sender, object args)
    {
        var menu = (MenuFlyout)sender;
        menu.Items.Clear();
        void Add(string title)
        {
            var item = new MenuFlyoutItem { Text = title, Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"] };
            item.Click += Presets_Click;
            menu.Items.Add(item);
        }
        Add(ViewModel.IsStaging ? PresetDialog.Apply : PresetDialog.Save);
        if (!ViewModel.IsStaging) Add(PresetDialog.Apply);
        Add(PresetDialog.Manage);
    }

    private async void Presets_Click(object sender, RoutedEventArgs args)
    {
        var paths = ViewModel.EffectiveEntries.Select(f => f.FullPath).ToArray();
        BatchStep Capture() => ViewModel.Purpose switch
        {
            WorkspaceInputPurpose.Rename => new(Rename: App.Naming.PresetRequest()),
            WorkspaceInputPurpose.Conversion => new(Convert: App.Conversion.PresetRequest()),
            WorkspaceInputPurpose.Copy => new(Copy: App.Copy.PresetRequest()),
            _ => throw new InvalidDataException()
        };
        await PresetDialog.ShowAsync(this, paths, ViewModel.IsStaging ? null : Capture);
    }
}
