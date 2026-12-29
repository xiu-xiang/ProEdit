using System.Globalization;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Accessibility;

/// <summary>
/// 无障碍规则检查器（只做规则检查，不做合规认证）：检测缺失替代文本、标题层级跳级与表头语义缺失；
/// 提供定位范围与可撤销的修复操作。
/// </summary>
public sealed class AccessibilityRuleService
{
    private const string RuleMissingAlt = "alt-text";
    private const string RuleHeadingSkip = "heading-skip";
    private const string RuleTableHeader = "table-header";

    /// <summary>检查文档正文与表格单元格内的段落、内联/浮动图片、图表和形状。</summary>
    public AccessibilityReport Analyze(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var issues = new List<AccessibilityIssue>();
        var state = new TraversalState(issues);
        TraverseBlocks(document.Blocks, state);
        return new AccessibilityReport(issues);
    }

    /// <summary>
    /// 修复指定问题：缺失替代文本写入给定文本（未提供时使用元素名称或通用描述），
    /// 标题跳级调整到上一级 +1，缺表头把首行设为重复标题行。
    /// </summary>
    public AccessibilityFixResult ApplyFix(
        Document document,
        AccessibilityIssue issue,
        string? alternativeText = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(issue);

        if (!issue.CanFix)
        {
            return new AccessibilityFixResult(false, "该问题不支持自动修复，请手动处理。");
        }

        return issue.Rule switch
        {
            AccessibilityRuleKind.MissingAlternativeText => ApplyAltTextFix(document, issue, alternativeText),
            AccessibilityRuleKind.HeadingLevelSkip => ApplyHeadingFix(document, issue),
            AccessibilityRuleKind.MissingTableHeader => ApplyTableHeaderFix(document, issue),
            _ => new AccessibilityFixResult(false, "未知的无障碍规则，无法修复。")
        };
    }

    /// <summary>计算问题的文本定位范围（用于选中并导航到问题所在段落/元素）。</summary>
    public bool TryGetNavigationRange(Document document, AccessibilityIssue issue, out TextRange range)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(issue);
        range = default;

        if (issue.ParagraphIndex is not { } paragraphIndex || paragraphIndex < 0)
        {
            return false;
        }

        var paragraphs = new List<TraversalParagraph>();
        var state = new TraversalState(new List<AccessibilityIssue>(), paragraphs);
        TraverseBlocks(document.Blocks, state);
        if (paragraphIndex >= paragraphs.Count)
        {
            return false;
        }

        var paragraph = paragraphs[paragraphIndex].Paragraph;
        var startOffset = 0;
        var endOffset = 0;
        if (issue.InlineId is { } inlineId)
        {
            var offset = 0;
            foreach (var inline in EnumerateInlines(paragraph))
            {
                var length = DocumentEditHelpers.GetInlineLength(inline);
                if (GetElementId(inline) == inlineId)
                {
                    startOffset = offset;
                    endOffset = offset + Math.Max(1, length);
                    break;
                }

                offset += length;
            }
        }

        if (endOffset <= startOffset)
        {
            endOffset = Math.Max(1, DocumentEditHelpers.GetParagraphText(paragraph).Length);
        }

        range = new TextRange(
            new TextPosition(paragraphIndex, startOffset),
            new TextPosition(paragraphIndex, endOffset));
        return true;
    }

    private AccessibilityFixResult ApplyAltTextFix(
        Document document,
        AccessibilityIssue issue,
        string? alternativeText)
    {
        if (issue.InlineId is not { } inlineId)
        {
            return new AccessibilityFixResult(false, "问题缺少元素标识，无法写入替代文本。");
        }

        foreach (var inline in EnumerateAllInlines(document.Blocks))
        {
            if (GetElementId(inline) != inlineId)
            {
                continue;
            }

            var text = string.IsNullOrWhiteSpace(alternativeText)
                ? ResolveDefaultAltText(inline)
                : alternativeText.Trim();
            switch (inline)
            {
                case ImageInline image:
                    image.AlternativeText = text;
                    return new AccessibilityFixResult(true, $"已为图片设置替代文本“{text}”。");
                case ChartInline chart:
                    chart.AlternativeText = text;
                    return new AccessibilityFixResult(true, $"已为图表设置替代文本“{text}”。");
                case ShapeInline shape:
                    shape.AlternativeText = text;
                    return new AccessibilityFixResult(true, $"已为形状设置替代文本“{text}”。");
            }
        }

        return new AccessibilityFixResult(false, "未找到对应的图片、图表或形状元素。");
    }

    private AccessibilityFixResult ApplyHeadingFix(Document document, AccessibilityIssue issue)
    {
        if (issue.ParagraphIndex is not { } paragraphIndex)
        {
            return new AccessibilityFixResult(false, "问题缺少段落位置，无法调整标题层级。");
        }

        var paragraphs = new List<TraversalParagraph>();
        TraverseBlocks(document.Blocks, new TraversalState(new List<AccessibilityIssue>(), paragraphs));
        if (paragraphIndex < 0 || paragraphIndex >= paragraphs.Count)
        {
            return new AccessibilityFixResult(false, "目标段落已不存在，无法调整标题层级。");
        }

        var previousLevel = 0;
        for (var i = 0; i < paragraphIndex; i++)
        {
            if (TryGetHeadingLevel(paragraphs[i].Paragraph.StyleId, out var level))
            {
                previousLevel = level;
            }
        }

        var expectedLevel = Math.Min(9, previousLevel + 1);
        var styleId = $"Heading{expectedLevel}";
        paragraphs[paragraphIndex].Paragraph.StyleId = styleId;
        return new AccessibilityFixResult(true, $"已将标题层级调整为 {expectedLevel} 级（{styleId}）。");
    }

    private AccessibilityFixResult ApplyTableHeaderFix(Document document, AccessibilityIssue issue)
    {
        if (issue.TableIndex is not { } tableIndex)
        {
            return new AccessibilityFixResult(false, "问题缺少表格位置，无法设置表头行。");
        }

        var tables = new List<TableBlock>();
        CollectTables(document.Blocks, tables);
        if (tableIndex < 0 || tableIndex >= tables.Count)
        {
            return new AccessibilityFixResult(false, "目标表格已不存在，无法设置表头行。");
        }

        var table = tables[tableIndex];
        if (table.Rows.Count == 0)
        {
            return new AccessibilityFixResult(false, "表格没有行，无法设置表头行。");
        }

        table.Rows[0].Properties.RepeatOnEachPage = true;
        return new AccessibilityFixResult(true, "已将表格首行设为跨页重复的标题行。");
    }

    private void TraverseBlocks(IReadOnlyList<Block> blocks, TraversalState state)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    AnalyzeParagraph(paragraph, state);
                    break;
                case TableBlock table:
                    var tableIndex = state.Tables.Count;
                    state.Tables.Add(table);
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            TraverseBlocks(cell.Blocks, state);
                        }
                    }

                    if (table.Rows.Count > 0 && table.Rows[0].Properties.RepeatOnEachPage != true)
                    {
                        var firstParagraph = table.Rows[0].Cells.FirstOrDefault()?.Paragraphs.FirstOrDefault();
                        state.Issues.Add(new AccessibilityIssue(
                            $"table-header-{tableIndex}",
                            AccessibilityRuleKind.MissingTableHeader,
                            AccessibilitySeverity.Warning,
                            "表格未声明标题行（首行未设置为跨页重复标题行），表头语义可能缺失。",
                            firstParagraph is null ? null : FindParagraphIndex(state, firstParagraph),
                            tableIndex,
                            null,
                            AccessibilityElementKind.Table,
                            true,
                            "将首行设为标题行"));
                    }

                    break;
            }
        }
    }

    private void AnalyzeParagraph(ParagraphBlock paragraph, TraversalState state)
    {
        var paragraphIndex = state.Paragraphs.Count;
        state.Paragraphs.Add(new TraversalParagraph(paragraph, paragraphIndex));

        if (TryGetHeadingLevel(paragraph.StyleId, out var level))
        {
            if (level > state.LastHeadingLevel + 1)
            {
                state.Issues.Add(new AccessibilityIssue(
                    $"heading-skip-{paragraphIndex}",
                    AccessibilityRuleKind.HeadingLevelSkip,
                    AccessibilitySeverity.Warning,
                    $"标题层级从 {state.LastHeadingLevel} 跳到 {level}，请补齐中间级别。",
                    paragraphIndex,
                    null,
                    null,
                    AccessibilityElementKind.Paragraph,
                    true,
                    $"调整到 {state.LastHeadingLevel + 1} 级标题"));
            }

            state.LastHeadingLevel = level;
        }

        foreach (var inline in EnumerateInlines(paragraph))
        {
            AnalyzeInline(inline, paragraphIndex, state);
        }
    }


    private int? FindParagraphIndex(TraversalState state, ParagraphBlock paragraph)
    {
        for (var i = 0; i < state.Paragraphs.Count; i++)
        {
            if (ReferenceEquals(state.Paragraphs[i].Paragraph, paragraph))
            {
                return i;
            }
        }

        return null;
    }

    private void AnalyzeInline(Inline inline, int paragraphIndex, TraversalState state)
    {
        string? altText;
        AccessibilityElementKind kind;
        string label;
        switch (inline)
        {
            case ImageInline image:
                altText = image.AlternativeText;
                kind = AccessibilityElementKind.Image;
                label = "图片";
                break;
            case ChartInline chart:
                altText = chart.AlternativeText;
                kind = AccessibilityElementKind.Chart;
                label = "图表";
                break;
            case ShapeInline shape:
                altText = shape.AlternativeText;
                kind = AccessibilityElementKind.Shape;
                label = "形状";
                break;
            default:
                return;
        }

        if (!string.IsNullOrWhiteSpace(altText))
        {
            return;
        }

        state.Issues.Add(new AccessibilityIssue(
            $"alt-text-{GetElementId(inline):N}",
            AccessibilityRuleKind.MissingAlternativeText,
            AccessibilitySeverity.Warning,
            $"{label}缺少替代文本，屏幕阅读器无法描述该对象。",
            paragraphIndex,
            null,
            GetElementId(inline),
            kind,
            true,
            $"为{label}添加替代文本"));
    }

    private static Guid GetElementId(Inline inline)
    {
        return inline switch
        {
            ImageInline image => image.Id,
            ChartInline chart => chart.Id,
            ShapeInline shape => shape.Id,
            _ => inline.NodeId
        };
    }

    private static string ResolveDefaultAltText(Inline inline)
    {
        return inline switch
        {
            ImageInline image => !string.IsNullOrWhiteSpace(image.AlternativeText)
                ? image.AlternativeText!
                : (image.EmbeddedObject?.ProgId is { Length: > 0 } progId ? progId : "Image"),
            ChartInline chart => !string.IsNullOrWhiteSpace(chart.Name) ? chart.Name! : "Chart",
            ShapeInline shape => !string.IsNullOrWhiteSpace(shape.Name) ? shape.Name! : "Shape",
            _ => "Object"
        };
    }

    private static IEnumerable<Inline> EnumerateInlines(ParagraphBlock paragraph)
    {
        foreach (var inline in paragraph.Inlines)
        {
            yield return inline;
        }

        foreach (var floating in paragraph.FloatingObjects)
        {
            yield return floating.Content;
        }
    }

    private static IEnumerable<Inline> EnumerateAllInlines(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    foreach (var inline in EnumerateInlines(paragraph))
                    {
                        yield return inline;
                    }

                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            foreach (var inline in EnumerateAllInlines(cell.Blocks))
                            {
                                yield return inline;
                            }
                        }
                    }

                    break;
            }
        }
    }

    private static void CollectTables(IReadOnlyList<Block> blocks, List<TableBlock> tables)
    {
        foreach (var block in blocks)
        {
            if (block is not TableBlock table)
            {
                continue;
            }

            tables.Add(table);
            foreach (var row in table.Rows)
            {
                foreach (var cell in row.Cells)
                {
                    CollectTables(cell.Blocks, tables);
                }
            }
        }
    }

    private static bool TryGetHeadingLevel(string? styleId, out int level)
    {
        level = 0;
        if (string.IsNullOrWhiteSpace(styleId)
            || !styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = styleId.Substring("Heading".Length).Trim();
        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out level)
               && level is >= 1 and <= 9;
    }

    private sealed class TraversalState
    {
        public TraversalState(List<AccessibilityIssue> issues, List<TraversalParagraph>? paragraphs = null)
        {
            Issues = issues;
            Paragraphs = paragraphs ?? new List<TraversalParagraph>();
        }

        public List<AccessibilityIssue> Issues { get; }
        public List<TraversalParagraph> Paragraphs { get; }
        public List<TableBlock> Tables { get; } = new();
        public int LastHeadingLevel { get; set; }
    }

    private readonly record struct TraversalParagraph(ParagraphBlock Paragraph, int Index);
}
