using System.Security.Cryptography.X509Certificates;

namespace ProEdit.OpenXml.Signatures;

/// <summary>
/// 数字签名验证策略。默认使用操作系统/宿主证书存储判断信任；
/// 宿主可注入自定义信任根与中间证书，用于私有 PKI 或隔离环境。
/// </summary>
public sealed class DocxSignatureVerificationOptions
{
    /// <summary>宿主指定的自定义信任根集合；设置后使用自定义根信任模式。</summary>
    public X509Certificate2Collection? CustomTrustStore { get; init; }

    /// <summary>附加中间证书集合。</summary>
    public X509Certificate2Collection? ExtraStore { get; init; }

    /// <summary>吊销检查模式；默认不联网检查，由宿主策略决定。</summary>
    public X509RevocationMode RevocationMode { get; init; } = X509RevocationMode.NoCheck;
}
