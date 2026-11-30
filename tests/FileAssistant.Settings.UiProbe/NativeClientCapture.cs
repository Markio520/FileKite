using System.Runtime.InteropServices;

namespace FileAssistant.Settings.UiProbe;

internal sealed partial class Probe
{
    [StructLayout(LayoutKind.Sequential)] private struct RasterHeader
    {
        public uint Size; public int Width,Height; public ushort Planes,Bits;
        public uint Compression,ImageSize; public int X,Y; public uint Colors,Important;
    }
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd,nint dc,uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc,ref RasterHeader info,uint usage,out nint pixels,nint section,uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    private static byte[]? NativeClientPixels(nint hwnd,int width,int height)
    {
        var dc = CreateCompatibleDC(0);
        if (dc == 0) return null;
        var header = new RasterHeader { Size=(uint)Marshal.SizeOf<RasterHeader>(),Width=width,Height= -height,Planes=1,Bits=32 };
        var bmp = CreateDIBSection(dc,ref header,0,out var pixels,0,0);
        var old = bmp != 0 ? SelectObject(dc,bmp) : 0;
        try
        {
            if (pixels==0 || !PrintWindow(hwnd,dc,3)) return null;
            var bytes = new byte[checked(width*height*4)];
            Marshal.Copy(pixels,bytes,0,bytes.Length);
            var colors = new HashSet<int>();
            for (int i=0;i<bytes.Length;i+=4*31) colors.Add(bytes[i]|(bytes[i+1]<<8)|(bytes[i+2]<<16));
            if (colors.Count<100) return null;
            for(int i=3;i<bytes.Length;i+=4) bytes[i]=255;
            return bytes;
        }
        finally { if (old!=0) SelectObject(dc,old); if (bmp!=0) DeleteObject(bmp); DeleteDC(dc); }
    }

    private static bool MaskRoundedWindow(nint hwnd, byte[] pixels, int width, int height)
    {
        var region = CreateRectRgn(0, 0, 0, 0);
        try
        {
            if (GetWindowRgn(hwnd, region) <= 1) return false;
            for (int y = 0; y < height; y++)
            {
                int left = 0, right = width - 1;
                while (left < width && !PtInRegion(region, left, y)) left++;
                while (right >= left && !PtInRegion(region, right, y)) right--;
                Array.Clear(pixels, y * width * 4, left * 4);
                Array.Clear(pixels, (y * width + right + 1) * 4, (width - right - 1) * 4);
            }
            return true;
        }
        finally { DeleteObject(region); }
    }
}
