using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace FileAssistant.Infrastructure.Windows;

// The Shell image factory honors shortcut IconLocation (including the resource index) and file associations.
public static class ShellFileIcon
{
    public sealed record Pixels(int Width, int Height, byte[] Bgra);

    private const int CacheCapacity = 96;
    private static readonly ConcurrentDictionary<string, Pixels> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> CacheOrder = new();

    public static void ReleaseCache()
    {
        while (CacheOrder.TryDequeue(out var key)) Cache.TryRemove(key, out _);
    }

    private static readonly HashSet<string> InstanceSpecificExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".url", ".scr", ".ani", ".cur", ".cpl", ".msc", ".appref-ms", ".msi"
    };

    public static string GetCacheKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var ext = Path.GetExtension(path);
        // Generic file extensions resolve to class-associated icons under SIIGBF_ICONONLY (flags = 4).
        if (ext.Length > 1 && !InstanceSpecificExtensions.Contains(ext) && !Directory.Exists(path))
            return "ext:" + ext;
        return "path:" + path;
    }

    public static Pixels? Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var key = GetCacheKey(path);
        if (key.Length > 0 && Cache.TryGetValue(key, out var cached))
            return cached;

        var pixels = ReadUncached(path);
        if (pixels is not null && key.Length > 0)
        {
            if (Cache.TryAdd(key, pixels))
            {
                CacheOrder.Enqueue(key);
                while (Cache.Count > CacheCapacity && CacheOrder.TryDequeue(out var oldest))
                    Cache.TryRemove(oldest, out _);
            }
        }
        return pixels;
    }

    private static Pixels? ReadUncached(string path)
    {
        var iid = typeof(IImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, 0, ref iid, out var factory) < 0) return null;
        nint bitmap = 0, dc = 0;
        try
        {
            if (factory.GetImage(new(32, 32), 4, out bitmap) < 0 || bitmap == 0) return null;
            if (GetObjectW(bitmap, Marshal.SizeOf<Bitmap>(), out var image) == 0) return null;
            if (image.Width is <= 0 or > 256 || image.Height is <= 0 or > 256) return null;
            var data = new byte[image.Width * image.Height * 4];
            var header = new BitmapInfo { Size = (uint)Marshal.SizeOf<BitmapInfo>(), Width = image.Width, Height = -image.Height, Planes = 1, Bits = 32 };
            dc = CreateCompatibleDC(0);
            if (GetDIBits(dc, bitmap, 0, (uint)image.Height, data, ref header, 0) != image.Height) return null;
            return new(image.Width, image.Height, data);
        }
        finally
        {
            if (dc != 0) DeleteDC(dc);
            if (bitmap != 0) DeleteObject(bitmap);
            Marshal.FinalReleaseComObject(factory);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct Size(int Width, int Height);
    [StructLayout(LayoutKind.Sequential)] private struct Bitmap { public int Type, Width, Height, WidthBytes; public ushort Planes, Bits; public nint Data; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, Bits;
        public uint Compression, ImageSize; public int XResolution, YResolution; public uint Colors, Important;
    }
    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageFactory { [PreserveSig] int GetImage(Size size, uint flags, out nint bitmap); }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IImageFactory factory);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(nint obj, int size, out Bitmap info);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] data, ref BitmapInfo info, uint use);
}
