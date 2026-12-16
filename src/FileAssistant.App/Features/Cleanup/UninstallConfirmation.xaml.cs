using FileAssistant.App.Controls;
using FileAssistant.Core.Features.Cleanup;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FileAssistant.App.Features.Cleanup;

public sealed record DialogResidueRow(CleanupResidue Item)
{
    public string FullPath => Item.Path + (Item.Kind == ResidueKind.RegistryValue ? " → " + (string.IsNullOrEmpty(Item.ValueName) ? "(默认值)" : Item.ValueName) : "");
    public string Headline => FormatHeadline(Item);
    public string CompactPath => FormatCompactPath(FullPath);
    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);
    public string ConfidenceLabel => Item.AutoCleanRegistry ? T("归属已核对", "Verified") : T("关联较强", "Strong match");
    public Visibility StrongVisibility => Item.Confidence >= 5 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NormalVisibility => Item.Confidence >= 5 ? Visibility.Collapsed : Visibility.Visible;

    private static string FormatHeadline(CleanupResidue item)
    {
        var kindLabel = item.Kind switch
        {
            ResidueKind.File => T("关联文件", "File"),
            ResidueKind.Directory => T("关联文件夹", "Folder"),
            ResidueKind.RegistryKey => T("注册表项", "Registry key"),
            _ => T("注册表值", "Registry value")
        };
        if (item.Kind is ResidueKind.File or ResidueKind.Directory)
        {
            var leaf = Path.GetFileName(item.Path.TrimEnd('\\'));
            return string.IsNullOrEmpty(leaf) ? kindLabel : $"{leaf} · {kindLabel}";
        }
        if (item.Kind == ResidueKind.RegistryValue && !string.IsNullOrEmpty(item.ValueName))
        {
            var leaf = Path.GetFileName(item.ValueName.TrimEnd('\\'));
            return string.IsNullOrEmpty(leaf) ? kindLabel : $"{leaf} · {kindLabel}";
        }
        var seg = item.Path.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return string.IsNullOrEmpty(seg) ? kindLabel : $"{seg} · {kindLabel}";
    }

    private static string FormatCompactPath(string path)
    {
        var compact = path
            .Replace("HKEY_CURRENT_USER\\", "HKCU\\", StringComparison.OrdinalIgnoreCase)
            .Replace("HKEY_LOCAL_MACHINE\\", "HKLM\\", StringComparison.OrdinalIgnoreCase)
            .Replace("HKEY_CLASSES_ROOT\\", "HKCR\\", StringComparison.OrdinalIgnoreCase);
        if (compact.Length <= 64) return compact;
        var root = compact.Contains('\\') ? compact[..(compact.IndexOf('\\') + 1)] : "";
        var tail = compact[(compact.Length - Math.Max(24, 60 - root.Length))..];
        int sep = tail.IndexOf('\\');
        if (sep >= 0 && tail.Length - sep > 18) tail = tail[(sep + 1)..];
        return root + @"…\" + tail;
    }
}

public sealed partial class UninstallConfirmation : UserControl
{
    private readonly DirectUninstallPlan? directPlan;
    private DialogResidueRow[] residueRows = [];
    private bool detailsOpen;

    internal CleanupMethod SelectedMethod { get; private set; }
    internal CleanupResidue[] SelectedResidues => DirectResiduesList.SelectedItems.Cast<DialogResidueRow>().Select(row => row.Item).ToArray();

    private static string T(string zh, string en) => Settings.InterfaceText.Get(zh, en);

    internal UninstallConfirmation(InstalledSoftware software, bool quiet)
    {
        InitializeComponent();
        CancelUninstall.Content = T("取消", "Cancel");
        RecycleModeBtn.Content = T("移入回收站", "Recycle");
        PermanentModeBtn.Content = T("永久删除", "Delete permanently");
        ResidueHeading.Text = T("关联残留", "Leftovers");
        AutomationProperties.SetName(DirectResiduesList, T("随卸载清理的项目", "Items to clean"));
        SizeEstimate.Text = software.EstimatedBytes > 0
            ? T("登记大小约 ", "Registered estimate: ") + Workspace.WorkspaceFile.FormatSize(software.EstimatedBytes)
            : T("未提供登记大小", "Registered size unknown");
        Heading.Text = string.Format(T("确认卸载「{0}」？", "Uninstall \"{0}\"?"), software.Name);
        Explanation.Text = quiet
            ? T("将在后台运行官方卸载程序。卸载完成后，可继续检查软件残留。", "Runs the vendor uninstaller in the background. You can check leftovers afterward.")
            : T("将打开官方卸载向导。按向导完成卸载后，可继续检查软件残留。", "Opens the vendor uninstall wizard. You can check leftovers afterward.");
        var parts = new[] { software.Publisher, software.Version, software.InstallLocation }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();
        TargetSummaryTitle.Text = T("软件信息与安装位置", "App details & install location");
        TargetSummarySub.Text = parts.Length > 0 ? string.Join(" · ", parts) : "";
        TargetDetails.Text = string.Join("\n", parts);
        TargetCard.Visibility = parts.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        DetailsToggleLabel.Text = T("展开详情", "Show details");
        ConfirmUninstall.Content = quiet ? T("确认卸载", "Uninstall") : T("打开官方卸载向导", "Open vendor uninstaller");
    }

    internal UninstallConfirmation(InstalledSoftware software, DirectUninstallPlan plan, CleanupResidue[] residues, CleanupResidue[] unconfirmed)
        : this(software, quiet: false)
    {
        directPlan = plan;
        TargetCard.Visibility = Visibility.Visible;
        TargetSummaryTitle.Text = T("主体安装目录与卸载登记", "Install folder & uninstall entry");
        var summaryDir = !string.IsNullOrWhiteSpace(plan.InstallPath) ? plan.InstallPath : plan.SteamManifest?.Path ?? "";
        TargetSummarySub.Text = string.IsNullOrEmpty(summaryDir)
            ? T("含 1 条注册表卸载登记（自动备份）", "Includes 1 registry uninstall entry (auto-backed up)")
            : string.Format(T("{0} · 含卸载登记（自动备份）", "{0} · includes uninstall entry (auto-backed up)"), summaryDir);

        var detailLines = new List<string>();
        if (!string.IsNullOrWhiteSpace(plan.InstallPath)) detailLines.Add(T("安装目录：\n", "Install folder:\n") + plan.InstallPath);
        if (plan.SteamManifest is not null) detailLines.Add(T("Steam 清单：\n", "Steam manifest:\n") + plan.SteamManifest.Path);
        if (!string.IsNullOrWhiteSpace(plan.Registration.Path)) detailLines.Add(T("卸载登记（清理前自动备份 .reg）：\n", "Uninstall entry (.reg backup before cleanup):\n") + plan.Registration.Path);
        if (unconfirmed.Length > 0)
        {
            TargetSummaryTitle.Text += T($" · {unconfirmed.Length} 项归属未确认，已排除", $" · {unconfirmed.Length} unverified, excluded");
            detailLines.Add(T("以下项目仅供核对，不会清理", "Review only. These items will be kept.") +
                "\n" + string.Join("\n", unconfirmed.Select(item => new DialogResidueRow(item).FullPath)));
        }
        TargetDetails.Text = string.Join("\n\n", detailLines);

        DirectMethodSegment.Visibility = plan.UseWindowsInstaller ? Visibility.Collapsed : Visibility.Visible;
        ApplyDeleteMode(CleanupMethod.Recycle);

        if (residues.Length > 0)
        {
            DirectResiduesSection.Visibility = Visibility.Visible;
            residueRows = residues.Select(item => new DialogResidueRow(item)).ToArray();
            DirectResiduesList.ItemsSource = residueRows;
            foreach (var row in residueRows.Where(row => row.Item.AutoCleanRegistry))
                DirectResiduesList.SelectedItems.Add(row);
        }
        UpdateDirectExplanation();
        ConfirmUninstall.Content = T("卸载并清理", "Uninstall & clean");
    }

    private void DetailsToggle_Click(object sender, RoutedEventArgs e)
    {
        detailsOpen = !detailsOpen;
        DetailsBody.Visibility = detailsOpen ? Visibility.Visible : Visibility.Collapsed;
        DetailsToggleLabel.Text = detailsOpen ? T("收起详情", "Hide details") : T("展开详情", "Show details");
        DetailsChevron.Glyph = detailsOpen ? "\uE70E" : "\uE70D";
    }

    private void RecycleModeBtn_Click(object sender, RoutedEventArgs e) => ApplyDeleteMode(CleanupMethod.Recycle);
    private void PermanentModeBtn_Click(object sender, RoutedEventArgs e) => ApplyDeleteMode(CleanupMethod.Permanent);

    private void ApplyDeleteMode(CleanupMethod method)
    {
        SelectedMethod = method;
        bool permanent = method == CleanupMethod.Permanent;
        RecycleModeBtn.Background = permanent ? new SolidColorBrush(Microsoft.UI.Colors.Transparent) : ResolveLocalBrush("UninstallSegActiveBrush");
        PermanentModeBtn.Background = permanent ? ResolveLocalBrush("UninstallSegActiveBrush") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        RecycleModeBtn.FontWeight = permanent ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        PermanentModeBtn.FontWeight = permanent ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        RecycleModeBtn.Foreground = ResolveLocalBrush(permanent ? "UninstallSecondaryBrush" : "UninstallTextBrush");
        PermanentModeBtn.Foreground = ResolveLocalBrush(permanent ? "UninstallDangerBrush" : "UninstallSecondaryBrush");
        if (directPlan is not null) ConfirmUninstall.Content = permanent ? T("永久卸载并清理", "Delete & uninstall") : T("卸载并清理", "Uninstall & clean");
        UpdateDirectExplanation();
    }

    private Brush ResolveLocalBrush(string key)
    {
        var effective = RequestedTheme != ElementTheme.Default ? RequestedTheme : ActualTheme;
        if (key != "UninstallDangerBrush")
            return ResizableDialogShell.ResolveBrush(effective, key switch
            {
                "UninstallSegActiveBrush" => "WorkspaceAccentSoftBrush",
                "UninstallSecondaryBrush" => "WorkspaceSecondaryBrush",
                "UninstallTextBrush" => "WorkspaceAccentBrush",
                "UninstallCanvasBrush" => "WorkspaceDialogBrush",
                _ => "WorkspaceBorderBrush"
            });
        var theme = effective == ElementTheme.Dark ? "Default" : "Light";
        if (Resources.ThemeDictionaries.TryGetValue(theme, out var dictObj) && dictObj is ResourceDictionary dict && dict.TryGetValue(key, out var brushObj) && brushObj is Brush brush)
            return brush;
        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private void ToggleAllResidues_Click(object sender, RoutedEventArgs e)
    {
        if (residueRows.Length == 0) return;
        bool allSelected = DirectResiduesList.SelectedItems.Count == residueRows.Length;
        if (allSelected) DirectResiduesList.SelectedItems.Clear();
        else
        {
            foreach (var row in residueRows)
                if (!DirectResiduesList.SelectedItems.Contains(row)) DirectResiduesList.SelectedItems.Add(row);
        }
        UpdateDirectExplanation();
    }

    private void DirectResiduesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateDirectExplanation();

    private void UpdateDirectExplanation()
    {
        if (directPlan is null || DirectResiduesList is null) return;
        var selected = SelectedResidues;
        if (residueRows.Length > 0)
        {
            ResidueCountPill.Text = T($"已选 {selected.Length} / {residueRows.Length}", $"{selected.Length} / {residueRows.Length}");
            ToggleAllResidues.Content = selected.Length == residueRows.Length ? T("取消全选", "Clear") : T("全选", "Select all");
        }
        int registry = 1 + selected.Count(item => item.Kind is ResidueKind.RegistryKey or ResidueKind.RegistryValue);
        var files = selected.Where(item => item.Kind is ResidueKind.File or ResidueKind.Directory).ToArray();
        var action = directPlan.UseWindowsInstaller ? T("由 Windows 卸载。", "Windows will uninstall the app.")
            : SelectedMethod == CleanupMethod.Permanent ? T("永久删除文件。", "Files will be permanently deleted.")
            : T("文件将移入回收站，清空后才释放空间。", "Files free space only after the Recycle Bin is emptied.");
        Explanation.Text = T($"已选 {files.Length} 项文件残留，备份并清理 {registry} 项注册表记录。",
            $"{files.Length} file leftovers selected. Back up and remove {registry} registry entries. ") + action;
        if (!directPlan.UseWindowsInstaller)
        {
            var targets = new[] { directPlan.InstallDirectory, directPlan.SteamManifest }.OfType<CleanupResidue>().Concat(files).ToArray();
            SizeEstimate.Text = targets.Any(target => target.LogicalBytes is null)
                ? T("预计释放空间未知", "Estimated space unknown")
                : T("所选文件逻辑大小约 ", "Selected files, logical size: ") + Workspace.WorkspaceFile.FormatSize(targets.Sum(target => target.LogicalBytes ?? 0));
        }
    }

    internal async Task<bool> ShowAsync(FrameworkElement owner)
    {
        RequestedTheme = owner.ActualTheme;
        if (directPlan is not null) ApplyDeleteMode(SelectedMethod);
        var dialog = DialogDismiss.Attach(new ContentDialog
        {
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            XamlRoot = owner.XamlRoot,
            RequestedTheme = owner.ActualTheme,
            Background = ResolveLocalBrush("UninstallCanvasBrush"),
            BorderBrush = ResolveLocalBrush("UninstallCardBorderBrush"),
            CornerRadius = new CornerRadius(14),
            Content = this
        });
        dialog.Resources["ContentDialogMinWidth"] = 360d;
        dialog.Resources["ContentDialogMinHeight"] = 0d;
        dialog.Resources["ContentDialogPadding"] = new Thickness(0);
        dialog.Resources["ContentDialogTitleMargin"] = new Thickness(0);
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogTopOverlay"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutomationProperties.SetAutomationId(dialog, "UninstallConfirmation");
        AutomationProperties.SetName(dialog, Heading.Text);

        Layout.Width = Math.Clamp(owner.XamlRoot.Size.Width - 32, 360, 520);
        ResizableDialogShell.Attach(dialog, Layout, minWidth: 360, minHeight: 220, dragHeaderHeight: 72);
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
