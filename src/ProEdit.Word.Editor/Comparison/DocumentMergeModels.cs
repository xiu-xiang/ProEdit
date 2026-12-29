using ProEdit.Documents;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>合并冲突类型。</summary>
public enum DocumentMergeConflictKind
{
    /// <summary>双方在同一位置插入了不同内容。</summary>
    InsertedBlocks,
    /// <summary>段落内文字插入冲突。</summary>
    ParagraphText,
    /// <summary>段落格式/样式冲突。</summary>
    ParagraphFormatting,
    /// <summary>一方删除、另一方修改同一内容。</summary>
    DeleteModify,
    /// <summary>表格结构或属性无法逐单元格合并。</summary>
    Table,
    /// <summary>块级冲突（复杂对象或类型变化）。</summary>
    Block,
    /// <summary>分节属性冲突。</summary>
    SectionFormatting,
    /// <summary>分节符类型冲突。</summary>
    SectionBreak
}

/// <summary>冲突解决选择。</summary>
public enum DocumentMergeResolutionKind
{
    /// <summary>未选择，合并结果不生成文档。</summary>
    Unresolved,
    /// <summary>采用本地文档版本。</summary>
    Local,
    /// <summary>采用对方文档版本。</summary>
    Remote,
    /// <summary>保留双方版本。</summary>
    KeepBoth
}

/// <summary>合并冲突记录。</summary>
public sealed class DocumentMergeConflict
{
    /// <summary>按文档顺序生成的稳定冲突编号（M1、M2…）。</summary>
    public string Id { get; }

    /// <summary>冲突类型。</summary>
    public DocumentMergeConflictKind Kind { get; }

    /// <summary>所在分节索引。</summary>
    public int SectionIndex { get; }

    /// <summary>基线块索引（可选）。</summary>
    public int? BaselineBlockIndex { get; }

    /// <summary>冲突位置与说明。</summary>
    public string Description { get; }

    /// <summary>基线内容摘要。</summary>
    public string BaselineText { get; }

    /// <summary>本地内容摘要。</summary>
    public string LocalText { get; }

    /// <summary>对方内容摘要。</summary>
    public string RemoteText { get; }

    /// <summary>最终解决方式；未解决时为 <see cref="DocumentMergeResolutionKind.Unresolved"/>。</summary>
    public DocumentMergeResolutionKind Resolution { get; internal set; } = DocumentMergeResolutionKind.Unresolved;

    /// <summary>创建冲突记录。</summary>
    public DocumentMergeConflict(
        string id,
        DocumentMergeConflictKind kind,
        int sectionIndex,
        int? baselineBlockIndex,
        string description,
        string baselineText,
        string localText,
        string remoteText)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Kind = kind;
        SectionIndex = sectionIndex;
        BaselineBlockIndex = baselineBlockIndex;
        Description = description ?? string.Empty;
        BaselineText = baselineText ?? string.Empty;
        LocalText = localText ?? string.Empty;
        RemoteText = remoteText ?? string.Empty;
    }
}

/// <summary>合并诊断类型。</summary>
public enum DocumentMergeDiagnosticKind
{
    /// <summary>未提供基线标识也未确认基线。</summary>
    BaselineNotConfirmed,
    /// <summary>基线内容指纹与预期不一致。</summary>
    BaselineFingerprintMismatch,
    /// <summary>输入文档带有既有修订标记。</summary>
    InputHasExistingRevisions,
    /// <summary>复杂内联/浮动对象无法细粒度合并，按块冲突处理。</summary>
    UnsupportedComplexInline,
    /// <summary>基线/本地/对方分节数量不一致，当前切片不合并。</summary>
    UnsupportedSectionStructure,
    /// <summary>页眉页脚、脚注尾注或批注差异未合并。</summary>
    UnsupportedStoryDifference
}

/// <summary>合并诊断条目。</summary>
/// <param name="Kind">诊断类型。</param>
/// <param name="Message">说明。</param>
public sealed record DocumentMergeDiagnostic(DocumentMergeDiagnosticKind Kind, string Message);

/// <summary>合并结果统计。</summary>
public sealed class DocumentMergeStatistics
{
    /// <summary>自动合并（仅一方修改或双方一致）的基线块数量。</summary>
    public int AutoMergedBlocks { get; internal set; }

    /// <summary>采用本地修改的块/分节数量。</summary>
    public int AppliedLocalChanges { get; internal set; }

    /// <summary>采用对方修改的块/分节数量。</summary>
    public int AppliedRemoteChanges { get; internal set; }

    /// <summary>生成的冲突总数。</summary>
    public int ConflictCount { get; internal set; }
}

/// <summary>以同一基线为前提的三方合并结果。</summary>
public sealed class DocumentMergeResult
{
    /// <summary>合并后的文档；存在未解决冲突或基线校验失败时为空。</summary>
    public Document? MergedDocument { get; }

    /// <summary>基线内容指纹，供宿主确认基线身份。</summary>
    public string BaselineFingerprint { get; }

    /// <summary>冲突列表（按文档顺序）。</summary>
    public IReadOnlyList<DocumentMergeConflict> Conflicts { get; }

    /// <summary>诊断列表。</summary>
    public IReadOnlyList<DocumentMergeDiagnostic> Diagnostics { get; }

    /// <summary>是否成功生成合并文档（无未解决冲突且基线有效）。</summary>
    public bool Succeeded => MergedDocument is not null;

    /// <summary>是否存在未解决冲突。</summary>
    public bool HasUnresolvedConflicts { get; }

    /// <summary>合并统计。</summary>
    public DocumentMergeStatistics Statistics { get; }

    /// <summary>创建合并结果。</summary>
    public DocumentMergeResult(
        Document? mergedDocument,
        string baselineFingerprint,
        IReadOnlyList<DocumentMergeConflict> conflicts,
        IReadOnlyList<DocumentMergeDiagnostic> diagnostics,
        bool hasUnresolvedConflicts,
        DocumentMergeStatistics statistics)
    {
        MergedDocument = mergedDocument;
        BaselineFingerprint = baselineFingerprint ?? throw new ArgumentNullException(nameof(baselineFingerprint));
        Conflicts = conflicts ?? throw new ArgumentNullException(nameof(conflicts));
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        HasUnresolvedConflicts = hasUnresolvedConflicts;
        Statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
    }
}

/// <summary>
/// 合并请求：要求提供预期基线指纹或人工确认基线；冲突可由解析回调或按冲突编号的映射选择。
/// </summary>
public sealed class DocumentMergeRequest
{
    /// <summary>共同基线文档。</summary>
    public Document Baseline { get; }

    /// <summary>本地文档。</summary>
    public Document Local { get; }

    /// <summary>对方文档。</summary>
    public Document Remote { get; }

    /// <summary>预期基线指纹（可选）；提供时必须与基线实际指纹一致。</summary>
    public string? ExpectedBaselineFingerprint { get; }

    /// <summary>是否已人工确认基线；与预期指纹二选一即可满足基线确认要求。</summary>
    public bool BaselineConfirmed { get; }

    /// <summary>按冲突编号指定的解决方式（可选，优先于解析回调）。</summary>
    public IReadOnlyDictionary<string, DocumentMergeResolutionKind>? Resolutions { get; }

    /// <summary>冲突解析回调（可选）；返回 Unresolved 视为未解决。</summary>
    public Func<DocumentMergeConflict, DocumentMergeResolutionKind>? ConflictResolver { get; }

    /// <summary>创建合并请求。</summary>
    public DocumentMergeRequest(
        Document baseline,
        Document local,
        Document remote,
        string? expectedBaselineFingerprint = null,
        bool baselineConfirmed = false,
        IReadOnlyDictionary<string, DocumentMergeResolutionKind>? resolutions = null,
        Func<DocumentMergeConflict, DocumentMergeResolutionKind>? conflictResolver = null)
    {
        Baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        Local = local ?? throw new ArgumentNullException(nameof(local));
        Remote = remote ?? throw new ArgumentNullException(nameof(remote));
        ExpectedBaselineFingerprint = expectedBaselineFingerprint;
        BaselineConfirmed = baselineConfirmed;
        Resolutions = resolutions;
        ConflictResolver = conflictResolver;
    }
}
