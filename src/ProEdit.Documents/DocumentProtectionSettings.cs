namespace ProEdit.Documents;

public sealed class DocumentProtectionSettings
{
    public string? EditMode { get; set; }
    public bool? Enforcement { get; set; }
    public bool? Formatting { get; set; }
    public string? CryptProviderType { get; set; }
    public string? CryptAlgorithmClass { get; set; }
    public string? CryptAlgorithmType { get; set; }
    public int? CryptAlgorithmSid { get; set; }
    public int? CryptSpinCount { get; set; }
    public string? Hash { get; set; }
    public string? Salt { get; set; }

    /// <summary>按 w:edit 解析出的保护模式。</summary>
    public EditProtectionMode Mode => EditProtectionModeMapper.Parse(EditMode);

    /// <summary>保护是否生效；未显式指定 enforcement 时按 OOXML 默认视为启用。</summary>
    public bool IsEnforced => Mode != EditProtectionMode.None && (Enforcement ?? true);

    /// <summary>是否设置了密码哈希；存在哈希时取消保护需要宿主凭据校验。</summary>
    public bool HasPassword => !string.IsNullOrWhiteSpace(Hash);

    public bool HasValues =>
        !string.IsNullOrWhiteSpace(EditMode)
        || Enforcement.HasValue
        || Formatting.HasValue
        || !string.IsNullOrWhiteSpace(CryptProviderType)
        || !string.IsNullOrWhiteSpace(CryptAlgorithmClass)
        || !string.IsNullOrWhiteSpace(CryptAlgorithmType)
        || CryptAlgorithmSid.HasValue
        || CryptSpinCount.HasValue
        || !string.IsNullOrWhiteSpace(Hash)
        || !string.IsNullOrWhiteSpace(Salt);

    public DocumentProtectionSettings Clone()
    {
        return new DocumentProtectionSettings
        {
            EditMode = EditMode,
            Enforcement = Enforcement,
            Formatting = Formatting,
            CryptProviderType = CryptProviderType,
            CryptAlgorithmClass = CryptAlgorithmClass,
            CryptAlgorithmType = CryptAlgorithmType,
            CryptAlgorithmSid = CryptAlgorithmSid,
            CryptSpinCount = CryptSpinCount,
            Hash = Hash,
            Salt = Salt
        };
    }
}
