using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileAssistant.App.Controls;

/// <summary>
/// Shared UI-thread <see cref="WriteableBitmap"/> cache and in-flight request coalescer for Win32 Shell file icons.
/// </summary>
internal static class ShellIconLoader
{
    private const int BitmapCacheCapacity = 96;
    private static int cacheVersion;
    private static readonly SemaphoreSlim Reads = new(3);
    private static readonly Dictionary<string, (WriteableBitmap Bitmap, LinkedListNode<string> Node)> Bitmaps = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> BitmapLru = new();
    private static readonly Dictionary<string, Task<ShellFileIcon.Pixels?>> InFlight = new(StringComparer.OrdinalIgnoreCase);

    internal static void ReleaseCache()
    {
        cacheVersion++;
        Bitmaps.Clear();
        BitmapLru.Clear();
        ShellFileIcon.ReleaseCache();
    }

    private static async Task<ShellFileIcon.Pixels?> ReadAsync(string path)
    {
        await Reads.WaitAsync();
        try { return await Task.Run(() => ShellFileIcon.Read(path)); }
        finally { Reads.Release(); }
    }

    public static bool TryGetCachedBitmap(string path, out WriteableBitmap? bitmap)
    {
        var key = ShellFileIcon.GetCacheKey(path);
        if (key.Length > 0 && Bitmaps.TryGetValue(key, out var entry))
        {
            BitmapLru.Remove(entry.Node);
            BitmapLru.AddLast(entry.Node);
            bitmap = entry.Bitmap;
            return true;
        }
        bitmap = null;
        return false;
    }

    public static async Task<WriteableBitmap?> GetBitmapAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (TryGetCachedBitmap(path, out var cached)) return cached;

        var key = ShellFileIcon.GetCacheKey(path);
        if (!InFlight.TryGetValue(key, out var pending))
        {
            InFlight[key] = pending = ReadAsync(path);
            _ = RemoveWhenCompleteAsync(key, pending);
        }

        var version = cacheVersion;
        var pixels = await pending.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (pixels is null) return null;

        if (Bitmaps.TryGetValue(key, out var existing))
        {
            BitmapLru.Remove(existing.Node);
            BitmapLru.AddLast(existing.Node);
            return existing.Bitmap;
        }

        var bitmap = CreateWriteableBitmap(pixels);
        if (key.Length > 0 && version == cacheVersion)
        {
            while (Bitmaps.Count >= BitmapCacheCapacity && BitmapLru.First is { } oldest)
            {
                BitmapLru.RemoveFirst();
                Bitmaps.Remove(oldest.Value);
            }
            var node = BitmapLru.AddLast(key);
            Bitmaps[key] = (bitmap, node);
        }
        return bitmap;
    }

    private static async Task RemoveWhenCompleteAsync(string key, Task<ShellFileIcon.Pixels?> pending)
    {
        try { await pending; }
        catch (Exception) { /* Waiters receive the original error. */ }
        finally { InFlight.Remove(key); }
    }

    public static async Task LoadIntoAsync(
        Image image,
        string path,
        Func<bool>? isStillValid = null,
        CancellationToken token = default)
    {
        if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(path))
        {
            image.Source = null;
            return;
        }

        if (TryGetCachedBitmap(path, out var cached))
        {
            image.Source = cached;
            return;
        }

        image.Source = null;
        try
        {
            var bitmap = await GetBitmapAsync(path, token);
            if (bitmap is null || !image.IsLoaded || (isStillValid is not null && !isStillValid()))
                return;
            image.Source = bitmap;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or COMException)
        {
        }
    }

    public static WriteableBitmap CreateWriteableBitmap(ShellFileIcon.Pixels pixels)
    {
        var bitmap = new WriteableBitmap(pixels.Width, pixels.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
            stream.Write(pixels.Bgra);
        bitmap.Invalidate();
        return bitmap;
    }
}
