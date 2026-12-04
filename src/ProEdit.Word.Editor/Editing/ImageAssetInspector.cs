using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

/// <summary>
/// 通过文件头解析常见位图格式的尺寸，在写入模型前拒绝损坏或超出像素预算的数据。
/// </summary>
public sealed class ImageAssetInspector : IImageAssetInspector
{
    /// <summary>单边像素上限。</summary>
    public const int MaxPixelDimension = 30_000;

    /// <summary>总像素预算，防止超大图片拖垮排版与渲染。</summary>
    public const long MaxPixelCount = 40_000_000;

    public ImageAssetInspection Inspect(ReadOnlySpan<byte> data, string? declaredContentType = null)
    {
        if (data.IsEmpty)
        {
            return ImageAssetInspection.Invalid("图片数据为空。");
        }

        ImageAssetInspection inspection;
        if (TryReadPng(data, out var width, out var height))
        {
            inspection = ImageAssetInspection.Valid(width, height, "image/png");
        }
        else if (TryReadJpeg(data, out width, out height))
        {
            inspection = ImageAssetInspection.Valid(width, height, "image/jpeg");
        }
        else if (TryReadGif(data, out width, out height))
        {
            inspection = ImageAssetInspection.Valid(width, height, "image/gif");
        }
        else if (TryReadBmp(data, out width, out height))
        {
            inspection = ImageAssetInspection.Valid(width, height, "image/bmp");
        }
        else if (TryReadWebp(data, out width, out height))
        {
            inspection = ImageAssetInspection.Valid(width, height, "image/webp");
        }
        else
        {
            return ImageAssetInspection.Invalid("无法识别的图片格式或数据已损坏。");
        }

        if (inspection.PixelWidth <= 0 || inspection.PixelHeight <= 0)
        {
            return ImageAssetInspection.Invalid("图片尺寸无效。");
        }

        if (inspection.PixelWidth > MaxPixelDimension || inspection.PixelHeight > MaxPixelDimension)
        {
            return ImageAssetInspection.Invalid(
                $"图片尺寸 {inspection.PixelWidth}x{inspection.PixelHeight} 超过单边上限 {MaxPixelDimension}。");
        }

        if ((long)inspection.PixelWidth * inspection.PixelHeight > MaxPixelCount)
        {
            return ImageAssetInspection.Invalid(
                $"图片像素数 {inspection.PixelWidth * (long)inspection.PixelHeight} 超过预算 {MaxPixelCount}。");
        }

        return inspection;
    }

    private static bool TryReadPng(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        ReadOnlySpan<byte> signature = stackalloc byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (data.Length < 24 || !data[..8].SequenceEqual(signature))
        {
            return false;
        }

        if (ReadUInt32BigEndian(data, 8) != 13
            || data[12] != (byte)'I' || data[13] != (byte)'H' || data[14] != (byte)'D' || data[15] != (byte)'R')
        {
            return false;
        }

        width = (int)ReadUInt32BigEndian(data, 16);
        height = (int)ReadUInt32BigEndian(data, 20);
        return width > 0 && height > 0;
    }

    private static bool TryReadJpeg(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return false;
        }

        var index = 2;
        while (index + 3 < data.Length)
        {
            if (data[index] != 0xFF)
            {
                index++;
                continue;
            }

            var marker = data[index + 1];
            if (marker == 0xFF)
            {
                index++;
                continue;
            }

            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                index += 2;
                continue;
            }

            if (marker == 0xDA || marker == 0xD9)
            {
                return false;
            }

            var length = (data[index + 2] << 8) | data[index + 3];
            if (length < 2 || index + 2 + length > data.Length)
            {
                return false;
            }

            if (IsStartOfFrame(marker) && index + 9 <= data.Length)
            {
                height = (data[index + 5] << 8) | data[index + 6];
                width = (data[index + 7] << 8) | data[index + 8];
                return width > 0 && height > 0;
            }

            index += 2 + length;
        }

        return false;
    }

    private static bool IsStartOfFrame(byte marker)
    {
        return marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF;
    }

    private static bool TryReadGif(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 10
            || data[0] != (byte)'G' || data[1] != (byte)'I' || data[2] != (byte)'F' || data[3] != (byte)'8')
        {
            return false;
        }

        width = data[6] | (data[7] << 8);
        height = data[8] | (data[9] << 8);
        return width > 0 && height > 0;
    }

    private static bool TryReadBmp(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 26 || data[0] != (byte)'B' || data[1] != (byte)'M')
        {
            return false;
        }

        width = ReadInt32LittleEndian(data, 18);
        height = Math.Abs(ReadInt32LittleEndian(data, 22));
        return width > 0 && height > 0;
    }

    private static bool TryReadWebp(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (data.Length < 30
            || data[0] != (byte)'R' || data[1] != (byte)'I' || data[2] != (byte)'F' || data[3] != (byte)'F'
            || data[8] != (byte)'W' || data[9] != (byte)'E' || data[10] != (byte)'B' || data[11] != (byte)'P')
        {
            return false;
        }

        if (data[12] == (byte)'V' && data[13] == (byte)'P' && data[14] == (byte)'8' && data[15] == (byte)'X')
        {
            // VP8X：24 位小端存储 canvas 宽高减一。
            width = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
            height = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
            return width > 0 && height > 0;
        }

        if (data[12] == (byte)'V' && data[13] == (byte)'P' && data[14] == (byte)'8' && data[15] == (byte)'L')
        {
            if (data.Length < 25 || data[20] != 0x2F)
            {
                return false;
            }

            var b1 = data[21];
            var b2 = data[22];
            var b3 = data[23];
            var b4 = data[24];
            width = 1 + (((b2 & 0x3F) << 8) | b1);
            height = 1 + (((b4 & 0x0F) << 10) | (b3 << 2) | ((b2 & 0xC0) >> 6));
            return width > 0 && height > 0;
        }

        if (data[12] == (byte)'V' && data[13] == (byte)'P' && data[14] == (byte)'8' && data[15] == (byte)' ')
        {
            if (data.Length < 30 || data[23] != 0x9D || data[24] != 0x01 || data[25] != 0x2A)
            {
                return false;
            }

            width = data[26] | (data[27] << 8);
            height = data[28] | (data[29] << 8);
            return width > 0 && height > 0;
        }

        return false;
    }

    private static uint ReadUInt32BigEndian(ReadOnlySpan<byte> data, int offset)
    {
        return ((uint)data[offset] << 24)
               | ((uint)data[offset + 1] << 16)
               | ((uint)data[offset + 2] << 8)
               | data[offset + 3];
    }

    private static int ReadInt32LittleEndian(ReadOnlySpan<byte> data, int offset)
    {
        return data[offset]
               | (data[offset + 1] << 8)
               | (data[offset + 2] << 16)
               | (data[offset + 3] << 24);
    }
}
