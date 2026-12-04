namespace ProEdit.Editing;

/// <summary>图片资源检查结果：无效时调用方不得把数据写入文档模型。</summary>
public readonly record struct ImageAssetInspection(
    bool IsValid,
    int PixelWidth,
    int PixelHeight,
    string? ContentType,
    string? Error)
{
    public static ImageAssetInspection Invalid(string error)
    {
        return new ImageAssetInspection(false, 0, 0, null, error);
    }

    public static ImageAssetInspection Valid(int width, int height, string contentType)
    {
        return new ImageAssetInspection(true, width, height, contentType, null);
    }
}

/// <summary>插入图片前检查格式、尺寸与像素预算；平台或宿主的解码器可实现该接口。</summary>
public interface IImageAssetInspector
{
    ImageAssetInspection Inspect(ReadOnlySpan<byte> data, string? declaredContentType = null);
}
