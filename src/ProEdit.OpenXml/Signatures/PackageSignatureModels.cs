namespace ProEdit.OpenXml.Signatures;

/// <summary>数字签名验证结果分类；明确区分未签名、有效、证书不受信任、被篡改与格式不支持。</summary>
public enum PackageSignatureStatus
{
    /// <summary>包内没有数字签名部件。</summary>
    NotSigned,

    /// <summary>摘要、签名与证书链均验证通过。</summary>
    Valid,

    /// <summary>摘要与签名值正确，但证书链不受宿主/系统信任（例如自签名证书）。</summary>
    UntrustedCertificate,

    /// <summary>签名覆盖的部件缺失、内容被修改或签名值无效。</summary>
    Invalid,

    /// <summary>签名使用了不受支持的算法或结构。</summary>
    Unsupported,

    /// <summary>包或签名 XML 结构损坏，无法解析。</summary>
    Malformed
}

/// <summary>签名覆盖范围：完整覆盖所有非签名基础设施部件，或仅覆盖部分部件。</summary>
public enum PackageSignatureCoverage
{
    /// <summary>没有可评估的覆盖部件。</summary>
    None,

    /// <summary>仅覆盖包内部分可签名部件。</summary>
    Partial,

    /// <summary>覆盖包内全部可签名部件。</summary>
    Complete
}

/// <summary>数字签名写入失败的明确分类。</summary>
public enum DocxSignatureError
{
    /// <summary>输入或输出不是有效的 OOXML 包。</summary>
    InvalidPackage,

    /// <summary>指定要签名的部件不存在。</summary>
    MissingPart,

    /// <summary>证书不包含私钥，无法签名。</summary>
    CertificateHasNoPrivateKey,

    /// <summary>证书私钥算法不受支持（仅支持 RSA 与 ECDSA）。</summary>
    UnsupportedKeyAlgorithm,

    /// <summary>密码学操作失败（例如私钥不可用或签名计算异常）。</summary>
    CryptoFailure,

    /// <summary>目标文档受密码加密，当前流程不支持直接对其写入签名。</summary>
    EncryptedPackageUnsupported
}
