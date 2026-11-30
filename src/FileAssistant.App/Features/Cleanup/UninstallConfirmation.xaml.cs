using FileAssistant.App.Controls;
using FileAssistant.Core.Features.Cleanup;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FileAssistant.App.Features.Cleanup;

public sealed partial class UninstallConfirmation : UserControl
{
    internal CleanupMethod SelectedMethod { get; private set; }
    internal CleanupResidue[] SelectedResidues => DirectResiduesList.SelectedItems.Cast<ResidueRow>().Select(row => row.Item).ToArray();

    internal UninstallConfirmation(InstalledSoftware software, bool quiet)
    {
        InitializeComponent();
        Heading.Text = $"确认卸载「{software.Name}」？";
        Explanation.Text = quiet
            ? "将在后台运行官方卸载程序。卸载完成后，可继续检查软件残留。"
            : "将打开官方卸载向导。按向导完成卸载后，可继续检查软件残留。";
        SoftwareName.Text = software.Name;
        Publisher.Text = string.IsNullOrWhiteSpace(software.Publisher) ? "未提供" : software.Publisher;
        MethodAndSize.Text = (quiet ? "后台卸载" : "官方卸载向导") + $" · 登记大小 {new SoftwareRow(software).Size}";
        ConfirmUninstall.Content = quiet ? "确认卸载" : "打开官方卸载向导";
    }

    internal UninstallConfirmation(InstalledSoftware software, DirectUninstallPlan plan, CleanupResidue[] residues, CleanupMethod method)
        : this(software, quiet: false)
    {
        SelectedMethod = method;
        Heading.Text = $"确认卸载「{software.Name}」？";
        MethodAndSize.Text = $"自主卸载 · 登记大小 {new SoftwareRow(software).Size}";
        InstallPathLabel.Visibility = InstallPathValue.Visibility = Visibility.Visible;
        InstallPathValue.Text = plan.InstallDirectory is null ? plan.InstallPath + "（目录已不存在）" : plan.InstallPath;
        RegistrationLabel.Visibility = RegistrationValue.Visibility = Visibility.Visible;
        RegistrationValue.Text = plan.Registration.Path + "（移除前自动备份）";
        DirectMethodRow.Visibility = Visibility.Visible;
        DirectMethodBox.SelectedIndex = method == CleanupMethod.Permanent ? 1 : 0;
        UpdateDirectExplanation();
        if (residues.Length > 0)
        {
            DirectResiduesSection.Visibility = Visibility.Visible;
            DirectResiduesHeader.Text = $"可选关联残留（{residues.Length:N0} 项）";
            DirectResiduesList.ItemsSource = residues.Select(item => new ResidueRow(item)).ToArray();
        }
        ConfirmUninstall.Content = "确认卸载";
    }

    private void DirectMethodBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Explanation is null) return;
        SelectedMethod = DirectMethodBox.SelectedIndex == 1 ? CleanupMethod.Permanent : CleanupMethod.Recycle;
        UpdateDirectExplanation();
    }

    private void UpdateDirectExplanation() =>
        Explanation.Text = SelectedMethod == CleanupMethod.Permanent
            ? "安装目录和勾选的残留文件将永久删除（无法从回收站恢复），软件卸载登记将先备份后移除。"
            : "安装目录和勾选的残留文件将移入回收站，软件卸载登记将先备份后移除。";

    internal async Task<bool> ShowAsync(FrameworkElement owner)
    {
        var dialog = DialogDismiss.Attach(new ContentDialog
        {
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            XamlRoot = owner.XamlRoot,
            RequestedTheme = owner.ActualTheme,
            Background = ResizableDialogShell.ResolveBrush(owner.ActualTheme, "WorkspaceDialogBrush"),
            BorderBrush = ResizableDialogShell.ResolveBrush(owner.ActualTheme, "WorkspaceBorderBrush"),
            CornerRadius = new CornerRadius(12),
            Content = this
        });
        dialog.Resources["ContentDialogMinWidth"] = 320d;
        dialog.Resources["ContentDialogMinHeight"] = 0d;
        dialog.Resources["ContentDialogPadding"] = new Thickness(0);
        dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetAutomationId(dialog, "UninstallConfirmation");
        AutomationProperties.SetName(dialog, Heading.Text);

        Layout.Width = Math.Clamp(owner.XamlRoot.Size.Width - 32, 320, 480);
        ResizableDialogShell.Attach(dialog, Layout, minWidth: 320, minHeight: 200, dragHeaderHeight: 72);
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, args) => { args.Handled = true; dialog.Hide(); };
        dialog.KeyboardAccelerators.Add(escape);
        dialog.Opened += (_, _) => CancelUninstall.Focus(FocusState.Programmatic);
        bool confirmed = false;
        CancelUninstall.Click += (_, _) => dialog.Hide();
        ConfirmUninstall.Click += (_, _) => { confirmed = true; dialog.Hide(); };
        await dialog.ShowAsync();
        return confirmed;
    }
}
