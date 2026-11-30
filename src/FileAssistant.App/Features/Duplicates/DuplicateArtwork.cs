using System.Runtime.InteropServices.WindowsRuntime;
using FileAssistant.Core.Features.Search;
using FileAssistant.Infrastructure.Windows;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace FileAssistant.App.Features.Duplicates;

internal sealed record DuplicateArtwork(WriteableBitmap? Bitmap, string Dimensions = "", string Text = "", bool ContentImage = false)
{
    private static readonly HashSet<string> Images = SearchRules.Extensions(SearchKind.Images).Split(';').ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Decoders = new(3);

    internal static async Task<DuplicateArtwork> LoadAsync(string path, int edge, bool preview, CancellationToken token, bool iconOnly = false, bool imageFallback = true)
    {
        await Decoders.WaitAsync(token);
        try
        {
            bool image = !iconOnly && Images.Contains(Path.GetExtension(path).TrimStart('.'));
            if (image)
            {
                try
                {
                    using var file = File.OpenRead(path);
                    using var stream = file.AsRandomAccessStream();
                    return await Decode(stream, edge, true, token);
                }
                catch (Exception) when (!token.IsCancellationRequested) { /* Use the existing format engines for unsupported WIC codecs. */ }
            }
            string text = "";
            if (preview || image && imageFallback)
            {
                var content = await Task.Run(() => App.FileProcessing.PreviewAsync(path, edge, token), token);
                if (content.Png is { } png)
                {
                    using var buffer = new InMemoryRandomAccessStream();
                    await buffer.WriteAsync(png.AsBuffer());
                    buffer.Seek(0);
                    return await Decode(buffer, edge, false, token);
                }
                text = content.Text ?? "";
            }
            var pixels = await Task.Run(() => ShellFileIcon.Read(path), token);
            token.ThrowIfCancellationRequested();
            return new(pixels is null ? null : MakeBitmap(pixels.Width, pixels.Height, pixels.Bgra), "", text);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return new(Bitmap: null); }
        finally { Decoders.Release(); }
    }

    private static async Task<DuplicateArtwork> Decode(IRandomAccessStream stream, int edge, bool original, CancellationToken token)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        token.ThrowIfCancellationRequested();
        var scale = Math.Min(1, (double)edge / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        uint width = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * scale)), height = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * scale));
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        token.ThrowIfCancellationRequested();
        return new(MakeBitmap((int)width, (int)height, data.DetachPixelData()), original ? $"{decoder.PixelWidth} × {decoder.PixelHeight}" : "",ContentImage:true);
    }

    private static WriteableBitmap MakeBitmap(int w, int h, byte[] pixels)
    {
        var result = new WriteableBitmap(w,h);
        using (var target = result.PixelBuffer.AsStream()) target.Write(pixels);
        result.Invalidate();
        return result;
    }
}
