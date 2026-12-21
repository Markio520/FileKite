using FileAssistant.App.Controls;
using FileAssistant.App.Features.FileInput;
using FileAssistant.Core.Presets;
using FileAssistant.Infrastructure.Persistence;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static FileAssistant.App.Features.Settings.InterfaceText;

namespace FileAssistant.App.Features.Presets;

internal static class PresetDialog
{
    public static string Apply => Get("应用预设", "Apply preset");
    public static string Save => Get("保存当前配置为预设", "Save current settings as preset");
    public static string Manage => Get("管理预设", "Manage presets");

    private sealed record Entry(BatchPreset Preset)
    {
        public override string ToString() => Preset.Name + "    ·    " + string.Join(" → ", Preset.Steps.Select(PresetRunDialog.Label));
    }

    public static async Task ShowAsync(FrameworkElement owner, IReadOnlyList<string> paths, Func<BatchStep>? capture = null)
    {
        try { await ManageAsync(owner, paths, capture); }
        catch (Exception error) { WorkspaceToast.Show(owner.XamlRoot, owner.ActualTheme, Manage, error.Message, InfoBarSeverity.Error); }
    }

    private static async Task ManageAsync(FrameworkElement owner, IReadOnlyList<string> paths, Func<BatchStep>? capture)
    {
        var list = new ListView();
        var view = new FileToolDialog(owner, Manage, list);
        var name = new TextBox { MaxLength = 80, PlaceholderText = Get("预设名称", "Preset name") };
        view.Header.Children.Add(name);
        var create = new Button { Style = FileToolDialog.PrimaryStyle, Content = Save, Visibility = capture == null ? Visibility.Collapsed : Visibility.Visible };
        var import = new Button { Content = Get("导入", "Import") };
        var export = new Button { Content = Get("导出", "Export") };
        view.Header.Children.Add(FileToolDialog.Row(create, import, export));
        var preview = new Button { Style = FileToolDialog.PrimaryStyle, Content = Get("预览目标", "Preview targets") + $" ({paths.Count})" };
        var edit = new Button { Content = Get("编辑", "Edit") };
        var duplicate = new Button { Content = Get("复制预设", "Duplicate") };
        var delete = new Button { Content = Get("删除", "Delete") };
        view.Footer.Children.Add(FileToolDialog.Row(preview, edit, duplicate, delete));
        var hint = capture == null ? Get("选择预设后先预览，每一步均需确认。", "Preview first. Each step requires confirmation.") :
            Get("可在「编辑」中将当前配置追加为第二步，使用第一步的成功产物。", "Use Edit to append the current settings as step two. Only successful outputs carry over.");
        var store = App.Presets;
        BatchPreset? apply = null;
        BatchPreset? Selected() => (list.SelectedItem as Entry)?.Preset;
        void Selection()
        {
            var item = Selected();
            export.IsEnabled = edit.IsEnabled = duplicate.IsEnabled = delete.IsEnabled = item != null;
            preview.IsEnabled = item != null && paths.Count > 0;
            name.Text = item?.Name ?? "";
        }
        async Task Reload(Guid? select = null)
        {
            var (items, invalid) = await store.LoadAsync();
            list.ItemsSource = items.Select(p => new Entry(p)).ToArray();
            list.SelectedIndex = Array.FindIndex(items.ToArray(), p => p.Id == select);
            Selection();
            view.Status.Text = invalid == 0 ? hint :
                Get($"已跳过 {invalid} 条无效配置，下次保存将备份原配置。", $"Skipped {invalid} invalid entries. The original catalog will be backed up on save.");
        }
        async Task Guard(Func<Task> action)
        {
            if (!view.Layout.IsHitTestVisible) return;
            view.Layout.IsHitTestVisible = false;
            try { await action(); }
            catch (InvalidDataException)
            {
                view.Status.Text = Get("请检查名称、版本和输出设置。仅支持规则改名及一至两步预设。",
                    "Check the name, version and output settings. Use rule-based renaming and one or two steps.");
            }
            catch (Exception error) { view.Status.Text = error.Message; }
            finally { view.Layout.IsHitTestVisible = true; }
        }
        async Task SaveAsync(BatchPreset preset)
        {
            await store.SaveAsync(preset);
            await Reload(preset.Id);
        }
        list.SelectionChanged += (_, _) => Selection();
        create.Click += async (_, _) => await Guard(() => SaveAsync(BatchPreset.Create(name.Text, capture!())));
        duplicate.Click += async (_, _) => await Guard(() =>
        {
            var item = Selected()!;
            return SaveAsync(item with { Id = Guid.NewGuid(), Name = item.Name[..Math.Min(72, item.Name.Length)] + Get(" 副本", " copy") });
        });
        var menu = new MenuFlyout { MenuFlyoutPresenterStyle = (Style)Application.Current.Resources["ActionDropDownPresenterStyle"] };
        edit.Flyout = menu;
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (Selected() is not { } item) return;
            void Add(string text, Func<BatchPreset> change)
            {
                var option = new MenuFlyoutItem { Text = text, Style = (Style)Application.Current.Resources["ActionDropDownItemStyle"] };
                option.Click += async (_, _) => await Guard(() => SaveAsync(change()));
                menu.Items.Add(option);
            }
            Add(Get("使用上方名称重命名", "Rename using the field above"), () => item with { Name = name.Text.Trim() });
            if (capture != null)
            {
                Add(Get("用当前配置替换第一步", "Replace first step with current settings"),
                    () => item with { Steps = [capture(), .. item.Steps.Skip(1)] });
                Add(item.Steps.Count == 1 ? Get("追加当前配置为第二步", "Append current settings as step two") :
                    Get("用当前配置替换第二步", "Replace second step with current settings"),
                    () => item with { Steps = [item.Steps[0], capture()] });
            }
            if (item.Steps.Count == 2)
            {
                Add(Get("交换两步顺序", "Swap steps"), () => item with { Steps = [item.Steps[1], item.Steps[0]] });
                Add(Get("移除第二步", "Remove second step"), () => item with { Steps = [item.Steps[0]] });
            }
        };
        var confirm = new Button { Content = Get("确认删除此预设", "Confirm preset removal") };
        var flyout = new Flyout { Content = confirm };
        delete.Flyout = flyout;
        confirm.Click += async (_, _) =>
        {
            flyout.Hide();
            await Guard(async () => { await store.RemoveAsync(Selected()!.Id); await Reload(); });
        };
        import.Click += async (_, _) => await Guard(async () =>
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            if (await picker.PickSingleFileAsync() is { } file) await Reload((await store.ImportAsync(file.Path)).Id);
        });
        export.Click += async (_, _) => await Guard(async () =>
        {
            if ((await FileInputSources.PickFolderAsync()).FirstOrDefault() is { } folder)
                view.Status.Text = await BatchPresetStore.ExportAsync(Selected()!, folder);
        });
        preview.Click += (_, _) => { apply = Selected(); view.Dialog.Hide(); };
        await Reload();
        await view.Dialog.ShowAsync();
        if (apply != null) await PresetRunDialog.ShowAsync(owner, apply, paths);
    }
}
