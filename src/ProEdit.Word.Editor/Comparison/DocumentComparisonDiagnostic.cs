namespace ProEdit.Word.Editor.Comparison;

/// <summary>比较过程中无法以细粒度修订表达时记录诊断。</summary>
public enum DocumentComparisonDiagnosticKind
{
    /// <summary>段落包含形状、域、图表等复杂内联，首版按整块替换处理。</summary>
    UnsupportedComplexInline,
    /// <summary>段落包含浮动对象，首版按整块替换处理。</summary>
    UnsupportedFloatingObject,
    /// <summary>表格结构或属性变化，首版按整表替换处理。</summary>
    TableReplaced,
    /// <summary>页眉页脚差异未合并到比较结果。</summary>
    UnsupportedHeaderFooterDifference,
    /// <summary>脚注、尾注或批注差异未合并到比较结果。</summary>
    UnsupportedStoryDifference,
    /// <summary>块类型变化或暂不支持细粒度比较，按整块替换处理。</summary>
    UnsupportedBlock,
    /// <summary>输入文档本身带有修订标记，可能影响比较基线。</summary>
    InputHasExistingRevisions
}

/// <summary>文档比较诊断条目，说明被降级为整块替换或未处理的内容。</summary>
/// <param name="Kind">诊断类型。</param>
/// <param name="Message">面向用户的诊断说明。</param>
/// <param name="SectionIndex">所属分节索引（可选）。</param>
/// <param name="SourceBlockIndex">源文档块索引（可选）。</param>
/// <param name="TargetBlockIndex">目标文档块索引（可选）。</param>
public sealed record DocumentComparisonDiagnostic(
    DocumentComparisonDiagnosticKind Kind,
    string Message,
    int? SectionIndex = null,
    int? SourceBlockIndex = null,
    int? TargetBlockIndex = null);
