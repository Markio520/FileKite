using FileAssistant.App.Controls;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FileAssistant.App.Features.CreateOrRename;

public sealed partial class NamingCreationPreviewView
{
    private void AddLine_Click(object sender, RoutedEventArgs e)
    {
        var insertAt = activeRow is not null ? rows.IndexOf(activeRow) + 1 : rows.Count;
        var indent = activeRow?.Indent ?? 0;
        AddRowVisual(indent, "", null, insertAt: insertAt, focus: true);
        RefreshAllRowAppearances();
        UpdateOutlineSummary();
    }

    private void TemplateFlyout_Opening(object? sender, object e)
    {
        TemplateFlyoutMessage.Visibility = Visibility.Collapsed;
        RebuildTemplateFlyoutList();
        DispatcherQueue.TryEnqueue(() => WorkspaceMotion.AlignSingleLineInputs(NewTemplateNameBox));
    }

    private void RebuildTemplateFlyoutList()
    {
        TemplateListHost.Children.Clear();
        var templates = ViewModel.OutlineTemplates;
        if (templates.Count == 0)
        {
            TemplateListHost.Children.Add(new TextBlock
            {
                Text = T("暂无模板，可在下方将当前大纲存为模板。", "No templates yet. Save the current outline below."),
                FontSize = 12,
                Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
                Margin = new Thickness(8, 10, 8, 10)
            });
            return;
        }

        foreach (var template in templates)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelStack = new StackPanel { Spacing = 1 };
            labelStack.Children.Add(new TextBlock
            {
                Text = template.Name,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = ThemeBrush("WorkspaceTextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            labelStack.Children.Add(new TextBlock
            {
                Text = template.PreviewSummary,
                FontSize = 11,
                Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var applyBtn = new Button
            {
                Content = labelStack,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 5, 8, 5)
            };
            var captured = template;
            applyBtn.Click += (_, _) =>
            {
                ViewModel.AppendOutlinePreset(captured.Lines);
                TemplateFlyout.Hide();
            };
            Grid.SetColumn(applyBtn, 0);

            var deleteBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 11 },
                Width = 28,
                Height = 28,
                MinWidth = 28,
                MinHeight = 28,
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                Foreground = ThemeBrush("WorkspaceSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(deleteBtn, T("删除此模板", "Delete template"));
            deleteBtn.Click += (_, _) =>
            {
                if (ViewModel.DeleteOutlineTemplate(captured.Id)) TemplateFlyoutMessage.Visibility = Visibility.Collapsed;
                else { TemplateFlyoutMessage.Text = ViewModel.Feedback; TemplateFlyoutMessage.Visibility = Visibility.Visible; }
                RebuildTemplateFlyoutList();
            };
            Grid.SetColumn(deleteBtn, 1);

            row.Children.Add(applyBtn);
            row.Children.Add(deleteBtn);
            TemplateListHost.Children.Add(row);
        }
    }

    private void SaveTemplate_Click(object sender, RoutedEventArgs e) => SaveCurrentTemplate();

    private void NewTemplateNameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        SaveCurrentTemplate();
    }

    private void SaveCurrentTemplate()
    {
        FlushOutlineToViewModel();
        var error = ViewModel.SaveCurrentOutlineAsTemplate(NewTemplateNameBox.Text);
        if (error.Length > 0)
        {
            TemplateFlyoutMessage.Text = error;
            TemplateFlyoutMessage.Visibility = Visibility.Visible;
            return;
        }
        TemplateFlyoutMessage.Visibility = Visibility.Collapsed;
        NewTemplateNameBox.Text = "";
        RebuildTemplateFlyoutList();
    }

    private void ResetTemplates_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ResetDefaultOutlineTemplates()) TemplateFlyoutMessage.Visibility = Visibility.Collapsed;
        else { TemplateFlyoutMessage.Text = ViewModel.Feedback; TemplateFlyoutMessage.Visibility = Visibility.Visible; }
        RebuildTemplateFlyoutList();
    }

    private void ClearOutline_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearCurrentOutlineDrafts();
    }

    private void ToggleExisting_Click(object sender, RoutedEventArgs e)
    {
        var open = ExistingListView.Visibility != Visibility.Visible;
        ExistingListView.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ExistingChevron.Glyph = open ? "\uE70D" : "\uE76C";
    }

    private void CreationBreadcrumb_Click(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs e)
    {
        if (e.Item is CreationBreadcrumb crumb && !ReferenceEquals(crumb.Directory, ViewModel.CurrentCreationDirectory) &&
            ViewModel.CreationBreadcrumbs.Contains(crumb))
            ViewModel.BrowseCreationDirectory(crumb.Directory);
    }

    private void Contents_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CreationContentRow { Draft: { } directory } })
            ViewModel.BrowseCreationDirectory(directory);
    }

    private void Contents_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var pointer = e.TryGetPosition(ContentsSurface, out _);
        var source = pointer ? e.OriginalSource : FocusManager.GetFocusedElement(XamlRoot);
        var row = NamingCreationMenu.TargetAt<CreationContentRow>(source) ?? (pointer ? null : ViewModel.SelectedCreationContent);
        ViewModel.SelectedCreationContent = row;
        NamingCreationMenu.Show(ContentsSurface, e, row);
    }
}
