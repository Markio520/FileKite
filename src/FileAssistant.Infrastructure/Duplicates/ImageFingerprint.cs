using System.Numerics;
using FileAssistant.Infrastructure.Engines.Images;
using ImageMagick;

namespace FileAssistant.Infrastructure.Duplicates;

internal readonly record struct ImageFingerprint(ulong Difference, ulong Perceptual, byte R, byte G, byte B, uint Width, uint Height)
{
    private static readonly double[,] Cosines = MakeCosines();

    public int Similarity(ImageFingerprint other)
    {
        int bits = Math.Max(BitOperations.PopCount(Difference ^ other.Difference), BitOperations.PopCount(Perceptual ^ other.Perceptual));
        int color = Math.Max(Math.Abs(R-other.R),Math.Max(Math.Abs(G-other.G),Math.Abs(B-other.B)));
        return 100 - Math.Max((bits*100+63)/64,(color*100+254)/255);
    }

    public static ImageFingerprint Read(string path, Stream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var image = MagickImageEngine.Read(path, input, out var dimensions, previewEdge: 160, token: token);
        image.Resize(new MagickGeometry(32, 32) { IgnoreAspectRatio = true });
        image.Depth = 8;
        var rgb = image.ToByteArray(MagickFormat.Rgb);
        Span<double> gray = stackalloc double[32 * 32];
        int r = 0, g = 0, b = 0;
        for (int y = 0, i = 0; y < 32; y++)
            for (int x = 0; x < 32; x++, i += 3)
            {
                r += rgb[i]; g += rgb[i + 1]; b += rgb[i + 2];
                gray[y * 32 + x] = (299 * rgb[i] + 587 * rgb[i + 1] + 114 * rgb[i + 2]) / 1000d;
            }
        Span<double> coefficients = stackalloc double[64];
        for (int v = 0; v < 8; v++)
        {
            token.ThrowIfCancellationRequested();
            for (int u = 0; u < 8; u++)
            {
                double sum = 0;
                for (int y = 0; y < 32; y++)
                    for (int x = 0; x < 32; x++) sum += gray[y * 32 + x] * Cosines[u, x] * Cosines[v, y];
                coefficients[v * 8 + u] = Math.Round(sum, 4);
            }
        }
        Span<double> sorted = stackalloc double[63];
        coefficients[1..].CopyTo(sorted);
        sorted.Sort();
        double median = sorted[31];
        ulong perceptual = 0, difference = 0;
        for (int i = 1; i < 64; i++) if (coefficients[i] > median) perceptual |= 1UL << i;
        image.ColorSpace = ColorSpace.Gray;
        image.Resize(new MagickGeometry(9, 8) { IgnoreAspectRatio = true });
        var pixels = image.ToByteArray(MagickFormat.Gray);
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                if (pixels[y * 9 + x] > pixels[y * 9 + x + 1]) difference |= 1UL << (y * 8 + x);
        return new(difference, perceptual, (byte)(r / 1024), (byte)(g / 1024), (byte)(b / 1024), dimensions.Width, dimensions.Height);
    }

    private static double[,] MakeCosines()
    {
        var result = new double[8, 32];
        for (int k = 0; k < 8; k++)
            for (int x = 0; x < 32; x++) result[k, x] = Math.Cos((2 * x + 1) * k * Math.PI / 64);
        return result;
    }
}
