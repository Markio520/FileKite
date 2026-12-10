using System.Buffers.Binary;
using FileAssistant.App.Features.Preview;

namespace FileAssistant.App.Tests;

public sealed class PngImageSizingTests
{
    private static byte[] MakePngHeader(int width, int height)
    {
        var bytes = new byte[24];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        bytes[12] = (byte)'I';
        bytes[13] = (byte)'H';
        bytes[14] = (byte)'D';
        bytes[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        return bytes;
    }

    [Fact]
    public void PortraitTallImageConstrainsHeightAndNeverUpscalesWidth()
    {
        var png = MakePngHeader(120, 1200);
        var target = PngImageSizing.ComputeDecodeTarget(png, 240);
        Assert.Null(target.DecodeWidth);
        Assert.Equal(240, target.DecodeHeight);
        Assert.Equal(120, target.Width);
        Assert.Equal(1200, target.Height);
    }

    [Fact]
    public void SmallImageWithinLimitLeavesDecodeSizeUnconstrained()
    {
        var png = MakePngHeader(100, 180);
        var target = PngImageSizing.ComputeDecodeTarget(png, 240);
        Assert.Null(target.DecodeWidth);
        Assert.Null(target.DecodeHeight);
        Assert.Equal(100, target.Width);
        Assert.Equal(180, target.Height);
    }

    [Fact]
    public void LandscapeWideImageConstrainsWidth()
    {
        var png = MakePngHeader(1920, 1080);
        var target = PngImageSizing.ComputeDecodeTarget(png, 640);
        Assert.Equal(640, target.DecodeWidth);
        Assert.Null(target.DecodeHeight);
    }

    [Fact]
    public void InvalidDataDoesNotThrowOrForceUpscale()
    {
        var target = PngImageSizing.ComputeDecodeTarget([1, 2, 3, 4], 240);
        Assert.Null(target.DecodeWidth);
        Assert.Null(target.DecodeHeight);
        Assert.Equal(0, target.Width);
        Assert.Equal(0, target.Height);
    }
}
