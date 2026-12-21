using FileAssistant.App.Features.FloatingShelf;
using FileAssistant.App.Features.Settings;
using FileAssistant.Core.Features.FileInput;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.FileSystem;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml;

namespace FileAssistant.App;

public partial class App
{
    private FloatingShelfController? floatingShelf;
    internal static bool IsTrayPaused => ((App)Current).floatingShelf?.IsTrayPaused == true;
    internal static bool ShelfVisible => ((App)Current).floatingShelf?.HasWindows == true;

    private void ApplyFloatingShelfPreferences()
    {
        var value = Preferences.Current.FloatingShelf;
        shell?.SetShelfEnabled(value.Enabled);
        if (!value.Enabled)
        {
            wheelController?.SetFloatingShelfHook(null);
            floatingShelf?.Configure(value, true);
            return;
        }
        if (wheelController is null) return;
        if (floatingShelf is null)
        {
            floatingShelf = new(new FileInputReader { LocalOnly = true }, Workspace, () => collectionsLoading, SendFloatingShelfAsync,
                () => { if (!Window.AppWindow.IsVisible) _ = ScheduleBackgroundTrimAsync(450); });
            ((FrameworkElement)Window.Content).ActualThemeChanged += FloatingShelfThemeChanged;
        }
        floatingShelf.Configure(value, value.PauseWhenGlobalInputPaused && GlobalInputPaused);
        if (!wheelController.SetFloatingShelfHook(floatingShelf.Hook))
            LogWarning("FloatingShelf.MouseHook", new InvalidOperationException("The shared Windows mouse hook could not be installed."));
    }

    private enum ShelfCommand { Shortcut, Toggle, Collect }

    private async Task InvokeShelfAsync(ShelfCommand command)
    {
        if (closing || decidingClose || GlobalInputPaused || SettingsDialog.IsRecordingShortcut) return;
        void Notify(string message) => shell?.Notify(InterfaceText.Get("悬浮文件筐", "Floating File Shelf"), message);
        if (!Preferences.Current.FloatingShelf.Enabled || floatingShelf is not { } shelf)
        {
            Notify(InterfaceText.Get("请先在快捷键设置中启用悬浮文件筐。", "Enable the floating shelf in shortcut settings first."));
            return;
        }
        try
        {
            if (command == ShelfCommand.Toggle) { shelf.Toggle(); return; }
            var foreground = GetForegroundWindow();
            bool fromWheel = command == ShelfCommand.Collect;
            var paths = foreground == WindowHandle
                ? ((MainWindow)Window).WorkspacePage?.SelectedWheelPaths() ?? []
                : await Task.Run(() => ExplorerWheelSelection.ReadWithViewOrder(foreground,
                    includeViewOrder: false, includeDesktop: true).Selected);
            if (closing || decidingClose || GlobalInputPaused || foreground != GetForegroundWindow() || floatingShelf != shelf) return;
            if (paths.Length != 0) await shelf.CollectAsync(paths, Notify);
            else if (!fromWheel) shelf.Toggle();
            else Notify(InterfaceText.Get("请先选择本地文件或文件夹。", "Select local files or folders first."));
        }
        catch (Exception error) { ReportFailure(error); }
    }

    private void FloatingShelfThemeChanged(FrameworkElement sender, object args) => floatingShelf?.RefreshAppearance();

    private void QueueFloatingShelfThemeRefresh()
    {
        if (floatingShelf?.HasWindows == true)
            DispatcherQueue.TryEnqueue(() => floatingShelf?.RefreshAppearance());
    }

    private void DisposeFloatingShelf()
    {
        if (floatingShelf is not { } shelf) return;
        floatingShelf = null;
        wheelController?.SetFloatingShelfHook(null);
        ((FrameworkElement)Window.Content).ActualThemeChanged -= FloatingShelfThemeChanged;
        shelf.Dispose();
    }

    private async Task<FileImportReport> SendFloatingShelfAsync(FloatingShelfAction action, IReadOnlyList<string> paths)
    {
        await collectionsLoading.WaitAsync(InputStopping);
        InputStopping.ThrowIfCancellationRequested();
        var page = ((MainWindow)Window).LoadWorkspace();
        Window.AppWindow.Show(activateWindow: false);
        UpdateWindowActivity();
        await page.WaitUntilLoadedAsync(InputStopping);
        if (action == FloatingShelfAction.Preset)
        {
            RestoreMain();
            await Features.Presets.PresetDialog.ShowAsync(page, paths);
            return new([], InterfaceText.Get("已保留文件筐引用", "Shelf references retained"));
        }
        var target = action switch
        {
            FloatingShelfAction.Rename => ExplorerAction.Rename,
            FloatingShelfAction.Convert => ExplorerAction.Convert,
            FloatingShelfAction.Copy => ExplorerAction.Organize,
            _ => ExplorerAction.Stage
        };
        if (action == FloatingShelfAction.Store && Preferences.Current.FloatingShelf.SyncWithStaging)
        {
            var staged = Workspace.ReferenceEntries.Select(entry => entry.File.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pending = paths.Where(path => !staged.Contains(path)).ToArray();
            var duplicates = paths.Where(staged.Contains).Select(path => new FileImportItem(path, FileImportStatus.Duplicate, ""));
            if (pending.Length == 0)
            {
                page.NavigateTo("workspace");
                return new(duplicates.ToArray());
            }
            var report = await page.ImportIntoModuleAsync(target, pending);
            return report with { Items = report.Items.Concat(duplicates).ToArray() };
        }
        return await page.ImportIntoModuleAsync(target, paths);
    }
}
