using System.Security.Cryptography;
using System.Text.Json;
using FileAssistant.App.Features.FileInput;
using FileAssistant.App.Features.Settings;
using FileAssistant.App.Resources;
using FileAssistant.Core.Features.Launcher;
using FileAssistant.Core.Settings;
using FileAssistant.Infrastructure.Persistence;
using FileAssistant.Infrastructure.Windows;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace FileAssistant.App;

public partial class App
{
    private RadialWheelController? wheelController;
    private WheelPage[]? cachedWheelPages;
    private CancellationTokenSource? wheelIconLoad;

    internal void ApplyWheelPreferences()
    {
        if (closing || shell == null) return;
        var settings = Preferences.Current;
        if (!settings.Wheel.Enabled && !settings.FloatingShelf.Enabled)
        {
            ApplyFloatingShelfPreferences();
            trayDrop?.SetPressSource(null);
            DisposeWheel();
            return;
        }
        var iconDirectory = Path.Combine(ProfileDirectory, "WheelIcons", "Native");
        if (settings.Wheel.Enabled && !ReferenceEquals(cachedWheelPages, settings.Wheel.Pages))
        {
            cachedWheelPages = settings.Wheel.Pages;
            wheelIconLoad?.Cancel();
            wheelIconLoad = new CancellationTokenSource();
            _ = PrepareWheelIconsAsync(settings.Wheel, iconDirectory, wheelIconLoad);
        }
        if (wheelController is null)
        {
            wheelController = new(WindowHandle, action => _ = RunWheelActionAsync(action), WheelLabel, iconDirectory);
            wheelController.SystemAppearanceChanged += QueueFloatingShelfThemeRefresh;
        }
        bool light = WorkspaceMaterials.IsActiveLightTheme(settings);
        uint? accentArgb = null;
        if (WorkspaceMaterials.ThemeBrush(light ? Microsoft.UI.Xaml.ElementTheme.Light : Microsoft.UI.Xaml.ElementTheme.Dark, "WorkspaceAccentBrush")
            is Microsoft.UI.Xaml.Media.SolidColorBrush accentBrush)
        {
            var c = accentBrush.Color;
            accentArgb = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        }
        wheelController.Configure(settings.Wheel, GlobalInputPaused, !light,
            InterfaceText.ResolvedLanguage(settings.Language), accentArgb, AppIconAssets.Png(settings.AppIcon), settings.Animations);
        ApplyFloatingShelfPreferences();
        trayDrop?.SetPressSource(wheelController);
    }

    private void DisposeWheel()
    {
        wheelIconLoad?.Cancel();
        cachedWheelPages = null;
        wheelController?.Dispose();
        wheelController = null;
    }

    internal static int WheelRegistrationError => ((App)Current).wheelController?.LastRegistrationError ?? 0;

    private async Task PrepareWheelIconsAsync(RadialWheelSettings settings, string directory, CancellationTokenSource load)
    {
        try { await RadialWheelIconCache.PrepareAsync(settings, directory, load.Token); }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception error) { LogWarning("Wheel.IconCache", error); }
        finally
        {
            if (wheelIconLoad == load) wheelIconLoad = null;
            load.Dispose();
        }
    }

    private static string WheelLabel(WheelAction action) => action.Id is "file" or "fk-preset" || WheelCatalog.IsCustom(action) ? action.Label :
        InterfaceText.Get(WheelCatalog.Label(action, false), WheelCatalog.Label(action, true));

    internal static async Task<WheelAction[]> ReadWheelFavoritesAsync()
    {
        var store = new JsonSettingsStore(Path.Combine(ProfileDirectory, "launcher-history.json"));
        if (await store.ReadAsync() is not { } json) return [];
        return await Task.Run(() => (JsonSerializer.Deserialize<LauncherUse[]>(json) ?? [])
            .Where(e => e is { Pinned: true } && File.Exists(e.Path) &&
                Features.FloatingSearch.LauncherSearch.ProgramExtensions.Contains(Path.GetExtension(e.Path), StringComparer.OrdinalIgnoreCase))
            .DistinctBy(e => e.Path, StringComparer.OrdinalIgnoreCase).Select(e => WheelCatalog.FromPath(e.Path)).ToArray());
    }

    internal static async Task RunWheelActionAsync(WheelAction action)
    {
        var app = (App)Current;
        if (app.closing || GlobalInputPaused || !WheelCatalog.IsValid(action)) return;
        try
        {
            if (action.Id == "wheel-next") return; // consumed by the open wheel
            if (!action.Id.StartsWith("fk-", StringComparison.Ordinal))
            {
                WheelSystemActions.Execute(action);
                return;
            }
            var page = ((MainWindow)Window).WorkspacePage;
            if (action.Id == "fk-search") { app.ToggleLauncher(); return; }
            if (action.Id == "fk-shelf") { await app.InvokeShelfAsync(ShelfCommand.Toggle); return; }
            if (action.Id == "fk-shelf-add") { await app.InvokeShelfAsync(ShelfCommand.Collect); return; }
            if (action.Id == "fk-mem")
            {
                if (page is not null) await page.ReleaseWorkspaceMemoryAsync();
                else await app.ReleaseUnusedMemoryAsync();
                return;
            }
            if (action.Id is "fk-preset" or "fk-stage" or "fk-convert" or "fk-rename" or "fk-unlock")
            {
                var foreground = GetForegroundWindow();
                var selected = foreground == WindowHandle ? page?.SelectedWheelPaths() ?? [] :
                    await Task.Run(() => ExplorerWheelSelection.Read(foreground));
                if (app.closing) return;
                if (action.Id == "fk-unlock")
                {
                    if (selected.Length == 0)
                    {
                        RestoreMain();
                        selected = (await FileInputSources.PickFilesAsync()).ToArray();
                    }
                    if (selected.Length > 0) await app.DispatchExplorerAsync(new(ExplorerAction.Unlock, selected));
                    return;
                }
                page = RestoreMain();
                await page.WaitUntilLoadedAsync(InputStopping);
                await app.collectionsLoading;
                if (app.closing) return;
                if (action.Id == "fk-preset")
                {
                    var preset = (await Presets.LoadAsync()).Items.FirstOrDefault(p => p.Id.ToString("N") == action.Value);
                    if (preset == null) throw new InvalidDataException(InterfaceText.Get("预设已移除或无法读取。", "Preset unavailable or removed."));
                    if (selected.Length == 0) selected = (await FileInputSources.PickFilesAsync()).ToArray();
                    if (selected.Length > 0) await Features.Presets.PresetRunDialog.ShowAsync(page, preset, selected);
                    return;
                }
                var kind = action.Id switch { "fk-stage" => ExplorerAction.Stage, "fk-convert" => ExplorerAction.Convert, _ => ExplorerAction.Rename };
                await page.ImportExplorerAsync(new(kind, selected));
                return;
            }
            page = RestoreMain();
            await page.WaitUntilLoadedAsync(InputStopping);
            page.NavigateTo(action.Id == "fk-dup" ? "duplicates" : "space");
        }
        catch (OperationCanceledException) when (app.closing) { }
        catch (Exception error)
        {
            ReportFailure(error);
            app.shell?.Notify(InterfaceText.Get("轮盘动作未完成", "Wheel action could not finish"), error.Message);
        }
    }

    internal static async Task<string> ImportWheelIconAsync(string path)
    {
        var extension = Path.GetExtension(path);
        if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".ico", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(InterfaceText.Get("请选择 PNG 或 ICO 图标。", "Select a PNG or ICO icon."));
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var source = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(source);
        BitmapFrame frame = await decoder.GetFrameAsync(0);
        // ICOs can start with a 16px frame. Prefer the nearest frame at or above the stored size.
        for (uint i = 1; i < decoder.FrameCount; i++)
        {
            var next = await decoder.GetFrameAsync(i);
            if (frame.PixelWidth < 64 ? next.PixelWidth > frame.PixelWidth :
                next.PixelWidth >= 64 && next.PixelWidth < frame.PixelWidth) frame = next;
        }
        double scale = Math.Min(1, 64d / Math.Max(frame.PixelWidth, frame.PixelHeight));
        var transform = new BitmapTransform { ScaledWidth = Math.Max(1u, (uint)Math.Round(frame.PixelWidth * scale)),
            ScaledHeight = Math.Max(1u, (uint)Math.Round(frame.PixelHeight * scale)), InterpolationMode = BitmapInterpolationMode.Fant };
        var pixels = await frame.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var encoded = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, encoded);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform.ScaledWidth, transform.ScaledHeight,
            96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        encoded.Seek(0);
        using var stream = encoded.AsStreamForRead();
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        var content = bytes.ToArray();
        var dir = Directory.CreateDirectory(Path.Combine(ProfileDirectory, "WheelIcons")).FullName;
        string destination = Path.Join(dir, Convert.ToHexString(SHA256.HashData(content)) + ".png");
        if (File.Exists(destination)) return destination;
        string temp = Path.Join(dir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, content);
            try { File.Move(temp, destination); }
            catch (IOException) when (File.Exists(destination)) { }
        }
        finally { File.Delete(temp); }
        return destination;
    }
}
