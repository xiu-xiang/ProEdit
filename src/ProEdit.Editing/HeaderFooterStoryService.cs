using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>
/// 页眉页脚故事解析：未定义的节沿用前一节内容（链接到前一节），
/// 取消链接时把有效内容深复制到当前节，后续编辑不再影响前一节。
/// </summary>
public static class HeaderFooterStoryService
{
    /// <summary>取得指定页眉/页脚变体在节内的容器（可能为空）。</summary>
    public static HeaderFooter ResolveContainer(DocumentSection section, HeaderFooterVariant variant, bool footer)
    {
        return variant switch
        {
            HeaderFooterVariant.First => footer ? section.FirstFooter : section.FirstHeader,
            HeaderFooterVariant.Even => footer ? section.EvenFooter : section.EvenHeader,
            _ => footer ? section.Footer : section.Header
        };
    }

    /// <summary>沿节向前查找实际生效的页眉页脚容器。</summary>
    public static HeaderFooter ResolveEffective(
        Document document,
        int sectionIndex,
        HeaderFooterVariant variant,
        bool footer,
        out int sourceSectionIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = Math.Clamp(sectionIndex, 0, Math.Max(0, document.SectionCount - 1));
        for (var candidate = index; candidate >= 0; candidate--)
        {
            var container = ResolveContainer(document.GetSection(candidate), variant, footer);
            if (!IsEmpty(container))
            {
                sourceSectionIndex = candidate;
                return container;
            }
        }

        sourceSectionIndex = index;
        return ResolveContainer(document.GetSection(index), variant, footer);
    }

    /// <summary>当前节是否仍在沿用前一节内容。</summary>
    public static bool IsLinked(Document document, int sectionIndex, HeaderFooterVariant variant, bool footer)
    {
        if (sectionIndex <= 0)
        {
            return false;
        }

        var own = ResolveContainer(document.GetSection(sectionIndex), variant, footer);
        if (!IsEmpty(own))
        {
            return false;
        }

        ResolveEffective(document, sectionIndex, variant, footer, out var sourceSectionIndex);
        return sourceSectionIndex != sectionIndex;
    }

    /// <summary>
    /// 确保当前节拥有独立容器：若仍链接则深复制有效内容到当前节并标记已定义。
    /// 返回当前节容器；unlinked 表示本次是否发生了取消链接。
    /// </summary>
    public static HeaderFooter EnsureOwned(
        Document document,
        int sectionIndex,
        HeaderFooterVariant variant,
        bool footer,
        out bool unlinked)
    {
        ArgumentNullException.ThrowIfNull(document);
        var index = Math.Clamp(sectionIndex, 0, Math.Max(0, document.SectionCount - 1));
        var own = ResolveContainer(document.GetSection(index), variant, footer);
        unlinked = false;
        if (!IsEmpty(own) || index == 0)
        {
            return own;
        }

        var effective = ResolveEffective(document, index, variant, footer, out var sourceSectionIndex);
        if (sourceSectionIndex == index)
        {
            return own;
        }

        own.Blocks.Clear();
        foreach (var block in effective.Blocks)
        {
            own.Blocks.Add(DocumentClone.CloneBlock(block));
        }

        own.IsDefined = true;
        unlinked = true;
        return own;
    }

    private static bool IsEmpty(HeaderFooter container)
    {
        return !container.IsDefined && container.Blocks.Count == 0;
    }
}
