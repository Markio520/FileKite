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
    public string ConfidenceLabel => Item.Confidence >= 5 ? "关联较强" : Item.Confidence >= 2 ? "可能相关" : "关联较弱";
    public Visibility StrongVisibility => Item.Confidence >= 5 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NormalVisibility => Item.Confidence >= 5 ? Visibility.Collapsed : Visibility.Visible;

    private static string FormatHeadline(CleanupResidue item)
    {
        var kindLabel = item.Kind switch
        {
            ResidueKind.File => string.IsNullOrWhiteSpace(item.Reason) ? "关联文件" : item.Reason,
            ResidueKind.Directory => "关联文件夹",
            ResidueKind.RegistryKey => "注册表项",
            _ => string.IsNullOrWhiteSpace(item.Reason) ? "注册表值" : $"{item.Reason} · 注册表值"
        };
        if (item.Kind is ResidueKind.File or ResidueKind.Directory)
        {
            var leaf = Path.GetFileName(item.Path.TrimEnd('\\'));
            return string.IsNullOrEmpty(leaf) ? kindLabel : $"{leaf} · {kindLabel}";
        }
        if (item.Kind == ResidueKind.RegistryValue && !string.IsNullOrEmpty(item.ValueName))
        {
            var leaf = Path.GetFileName(item.ValueName.TrimEnd('\\'));
            return string.IsNullOrEmpty(leaf) ? kindLabel : $"{leaf} · 注册表值";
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

    internal UninstallConfirmation(InstalledSoftware software, DirectUninstallPlan plan, CleanupResidue[] residues)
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
        ConfirmUninstall.Content = "卸载并清理";
    }

    private void DetailsToggle_Click(object sender, RoutedEventArgs e)
    {
        detailsOpen = !detailsOpen;
        DetailsBody.Visibility = detailsOpen ? Visibility.Visible : Visibility.Collapsed;
        DetailsToggleLabel.Text = detailsOpen ? "收起详情" : "展开详情";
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
        if (directPlan is not null) ConfirmUninstall.Content = permanent ? "永久卸载并清理" : "卸载并清理";
        UpdateDirectExplanation();
    }

    private Brush ResolveLocalBrush(string key)
    {
        var effective = RequestedTheme != ElementTheme.Default ? RequestedTheme : ActualTheme;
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
            ResidueCountPill.Text = $"已选 {selected.Length} / {residueRows.Length}";
            ToggleAllResidues.Content = selected.Length == residueRows.Length ? "取消全选" : "全选";
        }
        int registry = 1 + selected.Count(item => item.Kind is ResidueKind.RegistryKey or ResidueKind.RegistryValue);
        var files = new List<string>();
        if (directPlan.InstallDirectory is not null) files.Add("安装目录");
        if (directPlan.SteamManifest is not null) files.Add("Steam 安装清单");
        int extra = selected.Count(item => item.Kind is ResidueKind.File or ResidueKind.Directory);
        if (extra > 0) files.Add($"{extra} 项关联文件");
        var action = directPlan.UseWindowsInstaller ? "Windows 将在后台卸载软件。"
            : files.Count == 0 ? "" : SelectedMethod == CleanupMethod.Permanent
                ? $"将永久删除{string.Join("、", files)}，"
                : $"将把{string.Join("、", files)}移入回收站，";
        Explanation.Text = action + $"并备份清理 {registry} 项注册表记录。";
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
