using System.Runtime.InteropServices;
using FileAssistant.Core.Features.FloatingShelf;
using FileAssistant.Core.Models;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace FileAssistant.App.Features.FloatingShelf;

/// <summary>Shared by both surfaces. At most twelve visible references retain a shell thumbnail.</summary>
internal sealed class FloatingShelfThumbnailCache
{
    private const int Limit = 12;
    private readonly SemaphoreSlim reads = new(2);
    private readonly Dictionary<string, Task<BitmapImage?>> bitmaps = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, FloatingShelfEntry> eligible = new(StringComparer.OrdinalIgnoreCase);

    public void Keep(IReadOnlyList<FloatingShelfEntry> entries)
    {
        var latest = entries.Where(CanPreview).ToDictionary(entry => entry.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, _) in bitmaps.ToArray())
        {
            if (!latest.TryGetValue(path, out var next) || !eligible.TryGetValue(path, out var previous) || next != previous)
                bitmaps.Remove(path);
        }
        eligible = latest;
    }

    public bool CanLoad(FloatingShelfEntry entry) => eligible.ContainsKey(entry.Path);

    public Task<BitmapImage?> LoadAsync(FloatingShelfEntry entry)
    {
        if (!CanLoad(entry)) return Task.FromResult<BitmapImage?>(null);
        if (!bitmaps.TryGetValue(entry.Path, out var preview))
        {
            if (bitmaps.Count >= Limit) bitmaps.Remove(bitmaps.Keys.First());
            bitmaps[entry.Path] = preview = ReadVisibleAsync(entry);
        }
        return preview;
    }

    public void Clear()
    {
        eligible.Clear();
        bitmaps.Clear();
    }

    private static bool CanPreview(FloatingShelfEntry entry) => entry.State == FloatingShelfEntryState.Available && !entry.IsFolder &&
        FileCategoryCatalog.ByExtension.TryGetValue(Path.GetExtension(entry.Path).TrimStart('.'), out var category) && category.IconTone is 2 or 4;

    private async Task<BitmapImage?> ReadVisibleAsync(FloatingShelfEntry entry)
    {
        await Task.Yield();
        await reads.WaitAsync();
        try
        {
            // Scrolling can evict a queued tile before a shell slot becomes available.
            return bitmaps.ContainsKey(entry.Path) && eligible.GetValueOrDefault(entry.Path) == entry
                ? await ReadAsync(entry.Path) : null;
        }
        finally { reads.Release(); }
    }

    private static async Task<BitmapImage?> ReadAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, 88, ThumbnailOptions.ResizeThumbnail);
            if (thumbnail is null || thumbnail.Type != ThumbnailType.Image || thumbnail.Size == 0) return null;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(thumbnail);
            return bitmap;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
