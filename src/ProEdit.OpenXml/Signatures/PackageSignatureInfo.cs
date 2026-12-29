using System.Security.Cryptography.X509Certificates;

namespace ProEdit.OpenXml.Signatures;

/// <summary>
/// 一次数字签名验证的完整输出：状态、覆盖范围、证书链结果、验证到的签名时间与失败原因。
/// 哈希/签名匹配且证书链不受信任时状态为 <see cref="PackageSignatureStatus.UntrustedCertificate"/>，
/// 不将“哈希匹配”等同于“可信”。
/// </summary>
public sealed class PackageSignatureInfo
{
    private PackageSignatureInfo(
        PackageSignatureStatus status,
        string? failureReason,
        string? signerSubject,
        string? signerThumbprint,
        DateTimeOffset? signingTime,
        IReadOnlyList<string> coveredParts,
        IReadOnlyList<string> uncoveredParts,
        PackageSignatureCoverage coverage,
        bool isCertificateChainTrusted,
        X509ChainStatusFlags chainStatusFlags,
        string? chainStatusText,
        string? signatureMethod,
        string? signaturePart)
    {
        Status = status;
        FailureReason = failureReason;
        SignerSubject = signerSubject;
        SignerThumbprint = signerThumbprint;
        SigningTime = signingTime;
        CoveredParts = coveredParts;
        UncoveredParts = uncoveredParts;
        Coverage = coverage;
        IsCertificateChainTrusted = isCertificateChainTrusted;
        ChainStatusFlags = chainStatusFlags;
        ChainStatusText = chainStatusText;
        SignatureMethod = signatureMethod;
        SignaturePart = signaturePart;
    }

    /// <summary>验证状态。</summary>
    public PackageSignatureStatus Status { get; }

    /// <summary>失败或不受信任时的可读原因；通过时为 null。</summary>
    public string? FailureReason { get; }

    /// <summary>签名证书主题。</summary>
    public string? SignerSubject { get; }

    /// <summary>签名证书 SHA-1 指纹。</summary>
    public string? SignerThumbprint { get; }

    /// <summary>签名部件中记录的签名时间（UTC）；缺失或格式错误时为 null。</summary>
    public DateTimeOffset? SigningTime { get; }

    /// <summary>签名覆盖的部件名（以 / 开头）。</summary>
    public IReadOnlyList<string> CoveredParts { get; }

    /// <summary>包内存在但未被签名覆盖的可签名部件名。</summary>
    public IReadOnlyList<string> UncoveredParts { get; }

    /// <summary>覆盖范围。</summary>
    public PackageSignatureCoverage Coverage { get; }

    /// <summary>是否完整覆盖全部可签名部件。</summary>
    public bool CoversAllParts => Coverage == PackageSignatureCoverage.Complete;

    /// <summary>证书链是否受当前系统/宿主策略信任。</summary>
    public bool IsCertificateChainTrusted { get; }

    /// <summary>证书链构建状态标志。</summary>
    public X509ChainStatusFlags ChainStatusFlags { get; }

    /// <summary>证书链状态的可读文本。</summary>
    public string? ChainStatusText { get; }

    /// <summary>签名算法 URI。</summary>
    public string? SignatureMethod { get; }

    /// <summary>包含该签名的签名部件路径；未签名时为 null。</summary>
    public string? SignaturePart { get; }

    /// <summary>
    /// 包内是否实际找到签名部件（无论签名是否有效）。仅“无法验证”（如加密文档未解密）时不视为存在签名。
    /// </summary>
    public bool HasSignature => SignaturePart is not null;

    /// <summary>构造一个“不支持验证”的结果，例如加密文档无法在未解密状态下验证签名。</summary>
    public static PackageSignatureInfo Unsupported(string reason)
    {
        return Failure(PackageSignatureStatus.Unsupported, reason);
    }

    internal static PackageSignatureInfo NotSigned()
    {
        return new PackageSignatureInfo(
            PackageSignatureStatus.NotSigned,
            failureReason: null,
            signerSubject: null,
            signerThumbprint: null,
            signingTime: null,
            Array.Empty<string>(),
            Array.Empty<string>(),
            PackageSignatureCoverage.None,
            isCertificateChainTrusted: false,
            X509ChainStatusFlags.NoError,
            chainStatusText: null,
            signatureMethod: null,
            signaturePart: null);
    }

    internal static PackageSignatureInfo Failure(
        PackageSignatureStatus status,
        string reason,
        string? signaturePart = null,
        IReadOnlyList<string>? coveredParts = null,
        IReadOnlyList<string>? uncoveredParts = null,
        PackageSignatureCoverage coverage = PackageSignatureCoverage.None,
        string? signerSubject = null,
        string? signerThumbprint = null,
        DateTimeOffset? signingTime = null,
        bool isChainTrusted = false,
        X509ChainStatusFlags chainFlags = X509ChainStatusFlags.NoError,
        string? chainStatusText = null,
        string? signatureMethod = null)
    {
        return new PackageSignatureInfo(
            status,
            reason,
            signerSubject,
            signerThumbprint,
            signingTime,
            coveredParts ?? Array.Empty<string>(),
            uncoveredParts ?? Array.Empty<string>(),
            coverage,
            isChainTrusted,
            chainFlags,
            chainStatusText,
            signatureMethod,
            signaturePart);
    }

    internal static PackageSignatureInfo Success(
        PackageSignatureStatus status,
        string? signerSubject,
        string? signerThumbprint,
        DateTimeOffset? signingTime,
        IReadOnlyList<string> coveredParts,
        IReadOnlyList<string> uncoveredParts,
        PackageSignatureCoverage coverage,
        bool isChainTrusted,
        X509ChainStatusFlags chainFlags,
        string? chainStatusText,
        string? signatureMethod,
        string signaturePart,
        string? untrustedReason)
    {
        return new PackageSignatureInfo(
            status,
            untrustedReason,
            signerSubject,
            signerThumbprint,
            signingTime,
            coveredParts,
            uncoveredParts,
            coverage,
            isChainTrusted,
            chainFlags,
            chainStatusText,
            signatureMethod,
            signaturePart);
    }
}
