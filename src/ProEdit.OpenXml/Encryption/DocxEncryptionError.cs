namespace ProEdit.OpenXml.Encryption;

/// <summary>OOXML 文档加解密失败的明确分类，便于宿主按场景给出不同提示。</summary>
public enum DocxEncryptionError
{
    /// <summary>输入是加密容器，但本次未提供密码。</summary>
    PasswordRequired,

    /// <summary>提供的密码无法通过文档内的校验值验证。</summary>
    InvalidPassword,

    /// <summary>加密数据完整性（HMAC）校验失败，文件可能已被篡改或损坏。</summary>
    IntegrityFailed,

    /// <summary>加密容器或加密内容被截断。</summary>
    Truncated,

    /// <summary>复合文档容器或 EncryptionInfo 结构损坏。</summary>
    CorruptedContainer,

    /// <summary>加密格式版本不是受支持的 Agile 4.4。</summary>
    UnsupportedVersion,

    /// <summary>加密算法、哈希算法或密钥长度不受支持。</summary>
    UnsupportedAlgorithm,

    /// <summary>输入不是 OOXML 加密容器。</summary>
    NotEncrypted
}
