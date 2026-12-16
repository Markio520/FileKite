using System.Runtime.InteropServices;
using FileAssistant.App.Features.Preview;
using FileAssistant.App.Features.Settings;
using FileAssistant.Core.Features.Search;
using FileAssistant.Infrastructure.Windows;

namespace FileAssistant.App;

public partial class App
{
    private GlobalQuickLookHook? globalQuickLookHook;
    private GlobalQuickLookWindow? globalQuickLook;
    private bool loadingGlobalQuickLook;

    internal void ApplyGlobalQuickLookPreferences()
    {
        if (closing || shell is null) return;
        var enabled = Preferences.Current.GlobalQuickLook && !GlobalInputPaused && !SettingsDialog.IsRecordingShortcut;
        if (!enabled)
        {
            globalQuickLookHook?.Configure(false);
            return;
        }
        globalQuickLookHook ??= new GlobalQuickLookHook(foreground => DispatcherQueue.TryEnqueue(() => _ = HandleGlobalQuickLookSpaceAsync(foreground)));
        globalQuickLookHook.SetPreviewWindow(globalQuickLook is { IsShown: true } preview ? preview.Hwnd : 0);
        globalQuickLookHook.Configure(true);
    }

    private void DisposeGlobalQuickLook()
    {
        globalQuickLookHook?.Dispose();
        globalQuickLookHook = null;
        globalQuickLook?.Release();
        globalQuickLook = null;
    }

    private async Task HandleGlobalQuickLookSpaceAsync(nint foreground)
    {
        if (closing || GlobalInputPaused || SettingsDialog.IsRecordingShortcut || loadingGlobalQuickLook) return;

        if (globalQuickLook is { IsShown: true } existing)
        {
            if (foreground == existing.Hwnd)
            {
                existing.ClosePreview();
                return;
            }

            loadingGlobalQuickLook = true;
            try
            {
                var (selected, viewOrder) = await Task.Run(() => ExplorerWheelSelection.ReadWithViewOrder(foreground));
                if (closing || GlobalInputPaused || SettingsDialog.IsRecordingShortcut || !existing.IsShown) return;
                if (selected.Length == 0)
                {
                    existing.ClosePreview();
                    return;
                }

                var (files, initialIndex) = await Task.Run(() => BuildQuickLookList(selected, viewOrder));
                if (closing || GlobalInputPaused || SettingsDialog.IsRecordingShortcut || !existing.IsShown) return;
                if (files.Count == 0)
                {
                    existing.ClosePreview();
                    return;
                }

                var nextPath = files[initialIndex].FullPath;
                if (!string.Equals(nextPath, existing.CurrentFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    existing.UpdateFiles(files, initialIndex, foreground);
                    existing.BringToFront();
                }
                else
                {
                    existing.ClosePreview();
                }
            }
            catch (Exception error)
            {
                LogWarning("GlobalQuickLook.Switch", error);
                existing.ClosePreview();
            }
            finally
            {
                loadingGlobalQuickLook = false;
            }
            return;
        }

        loadingGlobalQuickLook = true;
        try
        {
            var (selected, viewOrder) = await Task.Run(() => ExplorerWheelSelection.ReadWithViewOrder(foreground));
            if (closing || selected.Length == 0) return;

            var (files, initialIndex) = await Task.Run(() => BuildQuickLookList(selected, viewOrder));
            if (closing || GlobalInputPaused || SettingsDialog.IsRecordingShortcut || files.Count == 0) return;

            CancelBackgroundTrim();

            // Reuse one WinUI HWND. Recreating an extended title bar leaks GDI objects even after native close.
            if (globalQuickLook is null)
            {
                globalQuickLook = new GlobalQuickLookWindow();
                globalQuickLook.Dismissed += () =>
                {
                    globalQuickLookHook?.SetPreviewWindow(0);
                    _ = ScheduleBackgroundTrimAsync(1800);
                };
            }
            globalQuickLook.ShowPreview(files, initialIndex, foreground);
            globalQuickLookHook?.SetPreviewWindow(globalQuickLook.Hwnd);
        }
        catch (Exception error)
        {
            LogWarning("GlobalQuickLook.Open", error);
        }
        finally
        {
            loadingGlobalQuickLook = false;
        }
    }

    internal static (List<SearchFile> Files, int InitialIndex) BuildQuickLookList(string[] selected, string[]? viewOrder = null)
    {
        static SearchFile? ToSearchFile(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    var di = new DirectoryInfo(path);
                    return new SearchFile(di.FullName, true, null, di.LastWriteTimeUtc);
                }
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    return new SearchFile(fi.FullName, false, fi.Length, fi.LastWriteTimeUtc);
                }
            }
            catch { }
            return null;
        }

        if (selected.Length > 1)
        {
            var orderedSelected = selected;
            if (viewOrder is { Length: > 0 })
            {
                var rank = new Dictionary<string, int>(viewOrder.Length, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < viewOrder.Length; i++) rank.TryAdd(viewOrder[i], i);
                orderedSelected = selected.OrderBy(p => rank.TryGetValue(p, out var r) ? r : int.MaxValue).ToArray();
            }
            var multi = orderedSelected.Select(ToSearchFile).Where(f => f is not null).Cast<SearchFile>().ToList();
            return (multi, 0);
        }

        var target = ToSearchFile(selected[0]);
        if (target is null) return ([], 0);
        if (target.IsFolder) return ([target], 0);

        // Prefer the active Explorer/Desktop visual display order (matches Date Descending, Size, Custom sort, etc.).
        if (viewOrder is { Length: > 0 })
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var orderedFiles = new List<SearchFile>(Math.Min(viewOrder.Length, 240));
            foreach (var p in viewOrder)
            {
                if (!seen.Add(p)) continue;
                try
                {
                    if (!File.Exists(p)) continue;
                    var fi = new FileInfo(p);
                    orderedFiles.Add(new SearchFile(fi.FullName, false, fi.Length, fi.LastWriteTimeUtc));
                }
                catch { }
            }
            var idx = orderedFiles.FindIndex(f => string.Equals(f.FullPath, target.FullPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) return SliceCentered(orderedFiles, idx, 200);
        }

        // Fallback when Explorer view order is unavailable: Windows natural sort (StrCmpLogicalW) centered on target.
        var parent = Path.GetDirectoryName(target.FullPath);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return ([target], 0);
        try
        {
            var all = new DirectoryInfo(parent).EnumerateFiles().ToList();
            all.Sort((a, b) => StrCmpLogicalW(a.Name, b.Name));
            var siblings = all.Select(f => new SearchFile(f.FullName, false, f.Length, f.LastWriteTimeUtc)).ToList();
            var idx = siblings.FindIndex(f => string.Equals(f.FullPath, target.FullPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                siblings.Insert(0, target);
                idx = 0;
            }
            return SliceCentered(siblings, idx, 200);
        }
        catch
        {
            return ([target], 0);
        }
    }

    private static (List<SearchFile> Files, int InitialIndex) SliceCentered(List<SearchFile> items, int idx, int maxCount)
    {
        if (items.Count <= maxCount) return (items, idx);
        var half = maxCount / 2;
        var start = Math.Clamp(idx - half, 0, items.Count - maxCount);
        return (items.GetRange(start, maxCount), idx - start);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);
}
