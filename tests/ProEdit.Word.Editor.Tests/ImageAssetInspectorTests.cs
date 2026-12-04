using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F11 图片插入前置检查：格式识别、损坏数据与像素预算。
/// </summary>
public sealed class ImageAssetInspectorTests
{
    private readonly ImageAssetInspector _inspector = new();

    [Fact]
    public void Inspect_Png_ReturnsDimensionsAndContentType()
    {
        var result = _inspector.Inspect(BuildPng(320, 200));

        Assert.True(result.IsValid);
        Assert.Equal(320, result.PixelWidth);
        Assert.Equal(200, result.PixelHeight);
        Assert.Equal("image/png", result.ContentType);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Inspect_Jpeg_ReturnsDimensionsAndContentType()
    {
        var result = _inspector.Inspect(BuildJpeg(640, 480));

        Assert.True(result.IsValid);
        Assert.Equal(640, result.PixelWidth);
        Assert.Equal(480, result.PixelHeight);
        Assert.Equal("image/jpeg", result.ContentType);
    }

    [Fact]
    public void Inspect_GifAndBmp_ReturnsDimensions()
    {
        var gif = _inspector.Inspect(BuildGif(48, 32));
        Assert.True(gif.IsValid);
        Assert.Equal(48, gif.PixelWidth);
        Assert.Equal(32, gif.PixelHeight);
        Assert.Equal("image/gif", gif.ContentType);

        var bmp = _inspector.Inspect(BuildBmp(24, 16));
        Assert.True(bmp.IsValid);
        Assert.Equal(24, bmp.PixelWidth);
        Assert.Equal(16, bmp.PixelHeight);
        Assert.Equal("image/bmp", bmp.ContentType);
    }

    [Fact]
    public void Inspect_WebpVp8x_ReturnsCanvasSize()
    {
        var result = _inspector.Inspect(BuildWebpVp8x(300, 150));

        Assert.True(result.IsValid);
        Assert.Equal(300, result.PixelWidth);
        Assert.Equal(150, result.PixelHeight);
        Assert.Equal("image/webp", result.ContentType);
    }

    [Fact]
    public void Inspect_CorruptOrEmptyData_IsInvalid()
    {
        Assert.False(_inspector.Inspect(ReadOnlySpan<byte>.Empty).IsValid);
        Assert.False(_inspector.Inspect(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }).IsValid);
        var truncatedPng = BuildPng(10, 10)[..12];
        Assert.False(_inspector.Inspect(truncatedPng).IsValid);
    }

    [Fact]
    public void Inspect_OverBudgetOrOversized_IsInvalid()
    {
        var tooWide = _inspector.Inspect(BuildPng(ImageAssetInspector.MaxPixelDimension + 1, 10));
        Assert.False(tooWide.IsValid);
        Assert.NotNull(tooWide.Error);

        var tooManyPixels = _inspector.Inspect(BuildPng(20000, 20000));
        Assert.False(tooManyPixels.IsValid);
        Assert.NotNull(tooManyPixels.Error);

        var atBudget = _inspector.Inspect(BuildPng(8000, 5000));
        Assert.True(atBudget.IsValid);
        Assert.Equal(ImageAssetInspector.MaxPixelCount, atBudget.PixelWidth * (long)atBudget.PixelHeight);
    }

    internal static byte[] BuildPng(int width, int height)
    {
        var data = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(data, 0);
        data[11] = 13;
        data[12] = (byte)'I';
        data[13] = (byte)'H';
        data[14] = (byte)'D';
        data[15] = (byte)'R';
        WriteUInt32BigEndian(data, 16, (uint)width);
        WriteUInt32BigEndian(data, 20, (uint)height);
        return data;
    }

    private static byte[] BuildJpeg(int width, int height)
    {
        var data = new byte[32];
        data[0] = 0xFF;
        data[1] = 0xD8;
        data[2] = 0xFF;
        data[3] = 0xC0;
        data[4] = 0x00;
        data[5] = 0x11;
        data[6] = 0x08;
        data[7] = (byte)(height >> 8);
        data[8] = (byte)height;
        data[9] = (byte)(width >> 8);
        data[10] = (byte)width;
        return data;
    }

    private static byte[] BuildGif(int width, int height)
    {
        var data = new byte[13];
        "GIF89a"u8.CopyTo(data);
        data[6] = (byte)width;
        data[7] = (byte)(width >> 8);
        data[8] = (byte)height;
        data[9] = (byte)(height >> 8);
        return data;
    }

    private static byte[] BuildBmp(int width, int height)
    {
        var data = new byte[26];
        data[0] = (byte)'B';
        data[1] = (byte)'M';
        WriteInt32LittleEndian(data, 18, width);
        WriteInt32LittleEndian(data, 22, height);
        return data;
    }

    private static byte[] BuildWebpVp8x(int width, int height)
    {
        var data = new byte[30];
        "RIFF"u8.CopyTo(data);
        "WEBP"u8.CopyTo(data.AsSpan(8));
        "VP8X"u8.CopyTo(data.AsSpan(12));
        var canvasWidth = width - 1;
        var canvasHeight = height - 1;
        data[24] = (byte)canvasWidth;
        data[25] = (byte)(canvasWidth >> 8);
        data[26] = (byte)(canvasWidth >> 16);
        data[27] = (byte)canvasHeight;
        data[28] = (byte)(canvasHeight >> 8);
        data[29] = (byte)(canvasHeight >> 16);
        return data;
    }

    private static void WriteUInt32BigEndian(byte[] data, int offset, uint value)
    {
        data[offset] = (byte)(value >> 24);
        data[offset + 1] = (byte)(value >> 16);
        data[offset + 2] = (byte)(value >> 8);
        data[offset + 3] = (byte)value;
    }

    private static void WriteInt32LittleEndian(byte[] data, int offset, int value)
    {
        data[offset] = (byte)value;
        data[offset + 1] = (byte)(value >> 8);
        data[offset + 2] = (byte)(value >> 16);
        data[offset + 3] = (byte)(value >> 24);
    }
}
