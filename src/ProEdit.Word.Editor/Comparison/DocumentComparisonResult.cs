using ProEdit.Documents;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>文档比较结果统计。</summary>
public sealed class DocumentComparisonStatistics
{
    /// <summary>插入的段落/表格块数量。</summary>
    public int InsertedBlocks { get; internal set; }

    /// <summary>删除的段落/表格块数量。</summary>
    public int DeletedBlocks { get; internal set; }

    /// <summary>按段落/表格逐项比较（非整块替换）的数量。</summary>
    public int ModifiedBlocks { get; internal set; }

    /// <summary>生成的字符格式修订数量。</summary>
    public int FormatChanges { get; internal set; }

    /// <summary>生成的段落格式修订数量。</summary>
    public int ParagraphChanges { get; internal set; }

    /// <summary>生成的分节修订数量。</summary>
    public int SectionChanges { get; internal set; }
}

/// <summary>文档比较结果：包含带修订标记的第三份文档与诊断信息。</summary>
public sealed class DocumentComparisonResult
{
    /// <summary>生成的结果文档，不修改比较输入。</summary>
    public Document Document { get; }

    /// <summary>比较诊断，说明复杂对象整块替换或未处理内容。</summary>
    public IReadOnlyList<DocumentComparisonDiagnostic> Diagnostics { get; }

    /// <summary>比较统计。</summary>
    public DocumentComparisonStatistics Statistics { get; }

    /// <summary>创建比较结果。</summary>
    public DocumentComparisonResult(
        Document document,
        IReadOnlyList<DocumentComparisonDiagnostic> diagnostics,
        DocumentComparisonStatistics statistics)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        Statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
    }
}
