namespace ProEdit.Word.Editor.Diagnostics;

/// <summary>诊断分类，覆盖不支持能力、丢失风险、存储冲突、平台不可用与资源限制。</summary>
public enum EditorDiagnosticCategory
{
    UnsupportedFeature,
    LossySaveRisk,
    StorageConflict,
    PlatformUnavailable,
    ResourceLimit
}

/// <summary>
/// 一条可定位的诊断。禁止在消息或位置中写入文档正文、密码或密钥。
/// </summary>
public sealed record EditorDiagnostic(
    EditorDiagnosticCategory Category,
    string Message,
    string? Location = null,
    string? SuggestedAction = null,
    Guid? DocumentId = null)
{
    public override string ToString()
    {
        return $"[{Category}] {Message}";
    }
}
