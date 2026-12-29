namespace ProEdit.OpenXml.Signatures;

/// <summary>写入 OPC 数字签名的选项。</summary>
public sealed class DocxPackageSigningOptions
{
    /// <summary>
    /// 要签名的部件名集合（可带或不带开头的 /）；为 null 时签名全部可签名部件。
    /// 指定部件缺失时签名失败并返回 <see cref="DocxSignatureError.MissingPart"/>。
    /// </summary>
    public IReadOnlyCollection<string>? PartsToSign { get; init; }

    /// <summary>写入签名部件的签名时间（UTC）；为 null 时使用当前时间。</summary>
    public DateTimeOffset? SigningTime { get; init; }
}
