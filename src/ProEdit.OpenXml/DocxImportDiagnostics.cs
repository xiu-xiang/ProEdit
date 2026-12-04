namespace ProEdit.OpenXml;

/// <summary>DOCX 导入资源预算；宿主可提高上限，超过时返回资源限制结果而不是静默截断。</summary>
public sealed class DocxImportOptions
{
    /// <summary>压缩输入上限，默认 100 MiB。</summary>
    public long MaxCompressedBytes { get; set; } = 100L * 1024 * 1024;

    /// <summary>累计解压大小上限，默认 512 MiB。</summary>
    public long MaxUncompressedBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>包内条目数上限。</summary>
    public int MaxEntries { get; set; } = 4096;

    public void Normalize()
    {
        MaxCompressedBytes = Math.Max(1, MaxCompressedBytes);
        MaxUncompressedBytes = Math.Max(1, MaxUncompressedBytes);
        MaxEntries = Math.Max(1, MaxEntries);
    }
}

public enum DocxImportDiagnosticKind
{
    ResourceLimit,
    ExternalRelationship,
    Macro,
    UnknownPart
}

/// <summary>导入诊断：记录来源 part、关系 ID 与原因，不执行外部内容或宏。</summary>
public sealed record DocxImportDiagnostic(
    DocxImportDiagnosticKind Kind,
    string PartUri,
    string? RelationshipId,
    string Message);

/// <summary>导入结果包装；资源超限时 Document 为 null。</summary>
public sealed class DocxImportResult
{
    public DocxImportResult(
        Documents.Document? document,
        IReadOnlyList<DocxImportDiagnostic> diagnostics,
        bool resourceLimitExceeded)
    {
        Document = document;
        Diagnostics = diagnostics ?? Array.Empty<DocxImportDiagnostic>();
        ResourceLimitExceeded = resourceLimitExceeded;
    }

    public Documents.Document? Document { get; }
    public IReadOnlyList<DocxImportDiagnostic> Diagnostics { get; }
    public bool ResourceLimitExceeded { get; }
    public bool Succeeded => Document is not null;
}

/// <summary>导入资源超过宿主预算时抛出；调用方也可使用 LoadWithDiagnostics 获取结果。</summary>
public sealed class DocumentResourceLimitException : Exception
{
    public DocumentResourceLimitException(string message) : base(message)
    {
    }
}
