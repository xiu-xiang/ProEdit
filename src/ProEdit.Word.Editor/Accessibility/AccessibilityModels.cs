using ProEdit.Documents;

namespace ProEdit.Word.Editor.Accessibility;

/// <summary>规则检查器可识别的无障碍规则。</summary>
public enum AccessibilityRuleKind
{
    MissingAlternativeText,
    HeadingLevelSkip,
    MissingTableHeader
}

/// <summary>问题严重级别。</summary>
public enum AccessibilitySeverity
{
    Warning,
    Error
}

/// <summary>问题所属元素类型。</summary>
public enum AccessibilityElementKind
{
    Image,
    Chart,
    Shape,
    Paragraph,
    Table
}

/// <summary>一条可定位、可修复（部分规则）的无障碍规则问题。</summary>
public sealed record AccessibilityIssue(
    string Id,
    AccessibilityRuleKind Rule,
    AccessibilitySeverity Severity,
    string Message,
    int? ParagraphIndex,
    int? TableIndex,
    Guid? InlineId,
    AccessibilityElementKind ElementKind,
    bool CanFix,
    string? SuggestedFix);

/// <summary>无障碍规则检查报告；仅声明规则检查结果，不宣称符合任何无障碍认证标准。</summary>
public sealed class AccessibilityReport
{
    public AccessibilityReport(IReadOnlyList<AccessibilityIssue> issues)
    {
        Issues = issues ?? throw new ArgumentNullException(nameof(issues));
    }

    public IReadOnlyList<AccessibilityIssue> Issues { get; }

    public bool HasIssues => Issues.Count > 0;
}

/// <summary>无障碍修复命令载荷。</summary>
public sealed record AccessibilityFixRequest(AccessibilityIssue Issue, string? AlternativeText = null);

/// <summary>修复结果；失败时说明原因，不静默忽略。</summary>
public sealed record AccessibilityFixResult(bool Succeeded, string Message);
