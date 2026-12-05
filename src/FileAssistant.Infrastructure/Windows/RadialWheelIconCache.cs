using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileAssistant.Core.Settings;
using Windows.Graphics.Imaging;

namespace FileAssistant.Infrastructure.Windows;
/// <summary>Compiles bound icons when settings change. The wheel itself only reads small local rasters.</summary>
public static class RadialWheelIconCache
{
    private const int HeaderSize = 24;
    private const uint Magic = 0x31494B46; // FKI1, premultiplied BGRA
    private static readonly SemaphoreSlim Writer = new(1);

    private static string? Source(WheelAction action) =>
        action.IconPath is { Length: > 0 } png ? png : action.Id == "file" ? action.Value : null;

    private static string Name(string source, bool uploaded)
    {
        var key = (uploaded ? "image|" : "shell|") + source.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".fkwi";
    }

    public static Task PrepareAsync(RadialWheelSettings settings, string directory, CancellationToken token = default) =>
        Task.Run(async () =>
    {
        await Writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var page in settings.Pages)
            {
                foreach (var action in page.Slots)
                {
                    token.ThrowIfCancellationRequested();
                    if (action == null || Source(action)is not { } source || !Path.IsPathFullyQualified(source))
                        continue;
                    bool uploaded = !string.IsNullOrEmpty(action.IconPath);
                    string name = Name(source, uploaded);
                    if (!keep.Add(name))
                        continue;
                    try
                    {
                        var file = new FileInfo(source);
                        bool folder = !file.Exists && Directory.Exists(source);
                        if (!folder && !file.Exists)
                            continue;
                        // A directory's contents do not affect its generic folder icon.
                        long stamp = folder ? 0 : file.LastWriteTimeUtc.Ticks;
                        long length = folder ? -1 : file.Length;
                        string path = Path.Combine(directory, name);
                        if (Read(path, (stamp, length)) != null)
                            continue;
                        var image = uploaded ? await ReadUpload(source, token).ConfigureAwait(false) : ShellFileIcon.Read(source);
                        if (image == null || image.Width is < 1 or > 32 || image.Height is < 1 or > 32)
                            continue;
                        token.ThrowIfCancellationRequested();
                        Directory.CreateDirectory(directory);
                        string temporary = Path.Join(directory, Guid.NewGuid().ToString("N") + ".tmp");
                        try
                        {
                            using (var writer = new BinaryWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                            {
                                writer.Write(Magic);
                                writer.Write((ushort)image.Width);
                                writer.Write((ushort)image.Height);
                                writer.Write(stamp);
                                writer.Write(length);
                                writer.Write(image.Bgra);
                            }

                            File.Move(temporary, path, true);
                        }
                        finally
                        {
                            File.Delete(temporary);
                        }
                    }
                    catch (Exception error)when (error is IOException or COMException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                    {
                    // Shell object or source image is no longer available. Use its vector fallback.
                    }
                }
            }

            if (!Directory.Exists(directory))
                return;
            foreach (var path in Directory.EnumerateFiles(directory, "*.fkwi"))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(path);
                if (name.Length == 69 && name.AsSpan(0, 64).IndexOfAnyExcept("0123456789ABCDEF".AsSpan()) < 0 && !keep.Contains(name))
                    File.Delete(path);
            }
        }
        finally
        {
            Writer.Release();
        }
    }, token);

    internal static ShellFileIcon.Pixels? Read(WheelAction action, string directory) =>
        Source(action)is { } source ? Read(Path.Combine(directory, Name(source, !string.IsNullOrEmpty(action.IconPath))), null) : null;

    internal static ShellFileIcon.Pixels? ReadBrandIcon(string? source, int maxDimension = 40)
    {
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
            return null;
        try
        {
            return Task.Run(async () =>
            {
                using var file = File.OpenRead(source);
                using var stream = file.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
                uint w = decoder.PixelWidth, h = decoder.PixelHeight;
                if (w == 0 || h == 0 || w > 2048 || h > 2048)
                    return null;
                double scale = Math.Min(1, (double)maxDimension / Math.Max(w, h));
                var transform = new BitmapTransform
                {
                    ScaledWidth = Math.Max(1, (uint)Math.Round(w * scale)),
                    ScaledHeight = Math.Max(1, (uint)Math.Round(h * scale)),
                    InterpolationMode = BitmapInterpolationMode.Fant
                };
                var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
                return new ShellFileIcon.Pixels((int)transform.ScaledWidth, (int)transform.ScaledHeight, pixels.DetachPixelData());
            }).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is IOException or COMException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static ShellFileIcon.Pixels? Read(string path, (long Stamp, long Length)? expected)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> header = stackalloc byte[HeaderSize];
            file.ReadExactly(header);
            int w = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]), h = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic || w is < 1 or > 32 || h is < 1 or > 32 ||
                file.Length != HeaderSize + w * h * 4 || expected is { } state &&
                (BinaryPrimitives.ReadInt64LittleEndian(header[8..]) != state.Stamp || BinaryPrimitives.ReadInt64LittleEndian(header[16..]) != state.Length))
                return null;
            var bgra = new byte[w * h * 4];
            file.ReadExactly(bgra);
            return new(w, h, bgra);
        }
        catch (Exception error)when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<ShellFileIcon.Pixels?> ReadUpload(string source, CancellationToken token)
    {
        using var file = File.OpenRead(source);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(token).ConfigureAwait(false);
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        if (w == 0 || h == 0 || w > 256 || h > 256)
            return null;
        double scale = Math.Min(1, 32d / Math.Max(w, h));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(w * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(h * scale))
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(token).ConfigureAwait(false);
        return new((int)transform.ScaledWidth, (int)transform.ScaledHeight, pixels.DetachPixelData());
    }
}
