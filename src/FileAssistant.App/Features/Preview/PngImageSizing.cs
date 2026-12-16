using System.Buffers.Binary;
#if WINDOWS
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
#endif

namespace FileAssistant.App.Features.Preview;

/// <summary>
/// Reads PNG IHDR dimensions and computes safe BitmapImage decode constraints
/// without ever upscaling narrow portrait images or small thumbnails.
/// </summary>
public static class PngImageSizing
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public readonly record struct DecodeTarget(int? DecodeWidth, int? DecodeHeight, int Width, int Height);

    public static bool TryReadDimensions(ReadOnlySpan<byte> png, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (png.Length < 24) return false;
        if (!png[..8].SequenceEqual(PngSignature)) return false;
        // Chunk type at bytes 12..15 must be "IHDR".
        if (png[12] != (byte)'I' || png[13] != (byte)'H' || png[14] != (byte)'D' || png[15] != (byte)'R') return false;
        int w = BinaryPrimitives.ReadInt32BigEndian(png.Slice(16, 4));
        int h = BinaryPrimitives.ReadInt32BigEndian(png.Slice(20, 4));
        if (w <= 0 || h <= 0) return false;
        width = w;
        height = h;
        return true;
    }

    // Bucket by physical pixels so small layout changes share the same disk entry.
    public static int DisplayEdge(double width, double height, double scale, int fallback)
    {
        var edge = Math.Max(width, height) * scale;
        if (!double.IsFinite(edge) || edge <= 0) return fallback;
        return (int)Math.Clamp(Math.Ceiling(edge / 64) * 64, 128, 2048);
    }

    public static DecodeTarget ComputeDecodeTarget(ReadOnlySpan<byte> png, int maxEdge)
    {
        if (maxEdge <= 0 || !TryReadDimensions(png, out int w, out int h))
            return new(null, null, 0, 0);

        if (w <= maxEdge && h <= maxEdge)
            return new(null, null, w, h);

        return w >= h
            ? new(maxEdge, null, w, h)
            : new(null, maxEdge, w, h);
    }

#if WINDOWS
    // Only small, already decoded tiles stay warm on the UI thread. Content keys
    // prevent a path reused by a different file from returning a stale bitmap.
    private static readonly Dictionary<(string Digest, int Edge), (BitmapImage Bitmap, int Cost)> tiles = [];
    private static int tileBytes;
    private const int TileBudget = 4 * 1024 * 1024;
    internal static void ReleaseIdleCache()
    {
        tiles.Clear();
        tileBytes = 0;
    }

    /// <summary>
    /// Decodes an in-memory PNG byte buffer into a WinUI <see cref="BitmapImage"/> with physical pixel sizing (never upscaling small images).
    /// </summary>
    public static async Task<(BitmapImage Bitmap, DecodeTarget Target)> DecodeBitmapAsync(
        byte[] png,
        int maxPhysicalEdge,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var target = ComputeDecodeTarget(png, maxPhysicalEdge);
        var small = target.Width is > 0 and <= 512 && target.Height is > 0 and <= 512 && png.Length <= 512 * 1024;
        var key = small ? (System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)), maxPhysicalEdge) : default;
        if (small && tiles.TryGetValue(key, out var hit)) return (hit.Bitmap, target);
        using var input = new MemoryStream(png, writable: false);
        using var stream = input.AsRandomAccessStream();
        var bitmap = new BitmapImage();
        if (target.DecodeWidth is { } dw)
        {
            bitmap.DecodePixelWidth = dw;
            bitmap.DecodePixelType = DecodePixelType.Physical;
        }
        else if (target.DecodeHeight is { } dh)
        {
            bitmap.DecodePixelHeight = dh;
            bitmap.DecodePixelType = DecodePixelType.Physical;
        }
        await bitmap.SetSourceAsync(stream).AsTask(token);
        token.ThrowIfCancellationRequested();
        if (small && !tiles.ContainsKey(key))
        {
            var cost = target.Width * target.Height * 4;
            while (tiles.Count >= 48 || tileBytes + cost > TileBudget)
            {
                var first = tiles.First();
                tiles.Remove(first.Key);
                tileBytes -= first.Value.Cost;
            }
            tiles.Add(key, (bitmap, cost));
            tileBytes += cost;
        }
        return (bitmap, target);
    }
#endif

    /// <summary>Reads original pixel dimensions for common raster formats directly from the file header.</summary>
    public static bool TryReadSourceImageDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[32];
            int read = fs.Read(header);
            if (read < 10) return false;

            // PNG
            if (read >= 24 && TryReadDimensions(header[..read], out width, out height))
                return true;

            // GIF
            if (read >= 10 && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F')
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(6, 2));
                height = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(8, 2));
                return width > 0 && height > 0;
            }

            // BMP
            if (read >= 26 && header[0] == (byte)'B' && header[1] == (byte)'M')
            {
                width = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(header.Slice(18, 4)));
                height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(header.Slice(22, 4)));
                return width > 0 && height > 0;
            }

            // WebP (RIFF....WEBP)
            if (read >= 30 && header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F' &&
                header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P')
            {
                if (header[12] == (byte)'V' && header[13] == (byte)'P' && header[14] == (byte)'8' && header[15] == (byte)'X')
                {
                    width = 1 + (header[24] | (header[25] << 8) | (header[26] << 16));
                    height = 1 + (header[27] | (header[28] << 8) | (header[29] << 16));
                    return width > 0 && height > 0;
                }
                if (header[12] == (byte)'V' && header[13] == (byte)'P' && header[14] == (byte)'8' && header[15] == (byte)' ' &&
                    header[23] == 0x9D && header[24] == 0x01 && header[25] == 0x2A)
                {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(26, 2)) & 0x3FFF;
                    height = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(28, 2)) & 0x3FFF;
                    return width > 0 && height > 0;
                }
                if (header[12] == (byte)'V' && header[13] == (byte)'P' && header[14] == (byte)'8' && header[15] == (byte)'L' &&
                    header[20] == 0x2F)
                {
                    uint bits = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(21, 4));
                    width = (int)((bits & 0x3FFF) + 1);
                    height = (int)(((bits >> 14) & 0x3FFF) + 1);
                    return width > 0 && height > 0;
                }
            }

            // JPEG (scan SOF markers)
            if (header[0] == 0xFF && header[1] == 0xD8)
            {
                fs.Position = 2;
                Span<byte> buf = stackalloc byte[8];
                while (fs.Position < fs.Length)
                {
                    int b = fs.ReadByte();
                    if (b < 0) break;
                    if (b != 0xFF) continue;
                    int marker = fs.ReadByte();
                    while (marker == 0xFF) marker = fs.ReadByte();
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA) break;
                    if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) continue;
                    if (fs.Read(buf[..2]) != 2) break;
                    int segLen = BinaryPrimitives.ReadUInt16BigEndian(buf[..2]);
                    if (segLen < 2) break;
                    if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
                    {
                        if (fs.Read(buf[..5]) != 5) break;
                        height = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(1, 2));
                        width = BinaryPrimitives.ReadUInt16BigEndian(buf.Slice(3, 2));
                        return width > 0 && height > 0;
                    }
                    fs.Position += segLen - 2;
                }
            }
        }
        catch { }
        return false;
    }
}
