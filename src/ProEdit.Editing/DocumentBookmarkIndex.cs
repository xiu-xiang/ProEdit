using ProEdit.Documents;
using ProEdit.Primitives;

namespace ProEdit.Editing;

/// <summary>跨正文、表格和文档故事查询书签标记。</summary>
public static class DocumentBookmarkIndex
{
    /// <summary>获取文档已使用书签的起点。</summary>
    public static IEnumerable<BookmarkStartInline> GetStarts(Document document)
    {
        return GetParagraphs(document).SelectMany(paragraph => paragraph.Inlines.OfType<BookmarkStartInline>());
    }

    /// <summary>查找正文故事中的书签起点，包含普通与嵌套表格内的段落。</summary>
    public static bool TryFindBodyPosition(Document document, string name, out TextPosition position)
    {
        return TryFindStoryPosition(document.Blocks, name, out position);
    }

    /// <summary>按指定故事自己的段落顺序定位书签。</summary>
    public static bool TryFindStoryPosition(IReadOnlyList<Block> blocks, string name, out TextPosition position)
    {
        var paragraphIndex = 0;
        foreach (var paragraph in GetParagraphs(blocks))
        {
            var offset = 0;
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is BookmarkStartInline start && string.Equals(start.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    position = new TextPosition(paragraphIndex, offset);
                    return true;
                }
                offset += DocumentEditHelpers.GetInlineLength(inline);
            }
            paragraphIndex++;
        }
        position = default;
        return false;
    }

    private static IEnumerable<ParagraphBlock> GetParagraphs(Document document)
    {
        var stories = new HashSet<IEnumerable<Block>>(ReferenceEqualityComparer.Instance) { document.Blocks };
        foreach (var section in document.Sections)
        {
            stories.Add(section.Header.Blocks);
            stories.Add(section.Footer.Blocks);
            stories.Add(section.FirstHeader.Blocks);
            stories.Add(section.FirstFooter.Blocks);
            stories.Add(section.EvenHeader.Blocks);
            stories.Add(section.EvenFooter.Blocks);
        }
        foreach (var note in document.Footnotes.Values) stories.Add(note.Blocks);
        foreach (var note in document.Endnotes.Values) stories.Add(note.Blocks);
        foreach (var comment in document.Comments.Values) stories.Add(comment.Blocks);
        return stories.SelectMany(GetParagraphs);
    }

    private static IEnumerable<ParagraphBlock> GetParagraphs(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is ParagraphBlock paragraph)
            {
                yield return paragraph;
            }
            else if (block is TableBlock table)
            {
                foreach (var row in table.Rows)
                foreach (var cell in row.Cells)
                foreach (var child in GetParagraphs(cell.Blocks))
                {
                    yield return child;
                }
            }
        }
    }

    internal static void RemapClipboardBookmarks(IReadOnlyList<Block> blocks, Document target)
    {
        var paragraphs = GetParagraphs(blocks).ToArray();
        var starts = paragraphs.SelectMany(paragraph => paragraph.Inlines.OfType<BookmarkStartInline>()).ToArray();
        var ends = paragraphs.SelectMany(paragraph => paragraph.Inlines.OfType<BookmarkEndInline>())
            .Select(end => end.Id).ToHashSet();
        if (starts.Length == 0 && ends.Count == 0)
        {
            return;
        }

        var used = GetStarts(target).ToArray();
        var ids = used.Select(start => start.Id).ToHashSet();
        var names = used.Select(start => start.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var replacements = new Dictionary<int, BookmarkStartInline>();
        var replacedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nextId = 1;
        foreach (var start in starts)
        {
            if (!ends.Contains(start.Id) || replacements.ContainsKey(start.Id))
            {
                continue;
            }
            while (ids.Contains(nextId) || nextId == start.Id) nextId++;
            var name = start.Name;
            for (var suffix = 1; !names.Add(name); suffix++)
            {
                name = $"{start.Name}_{suffix}";
            }
            replacements.Add(start.Id, new BookmarkStartInline(nextId, name));
            replacedNames.TryAdd(start.Name, name);
            ids.Add(nextId++);
        }

        // 仅保留完整标记对，链接随复制的书签名称一起重映射。
        foreach (var paragraph in paragraphs)
        {
            var inlines = paragraph.Inlines;
            for (var index = inlines.Count - 1; index >= 0; index--)
            {
                var inline = inlines[index];
                switch (inline)
                {
                    case BookmarkStartInline start when replacements.TryGetValue(start.Id, out var replacement):
                        inlines[index] = replacement;
                        break;
                    case BookmarkEndInline end when replacements.TryGetValue(end.Id, out var replacement):
                        inlines[index] = new BookmarkEndInline(replacement.Id);
                        break;
                    case BookmarkStartInline or BookmarkEndInline:
                        inlines.RemoveAt(index);
                        break;
                    default:
                        if (inline.Hyperlink is { Uri: null, Anchor: { } anchor } link
                            && replacedNames.TryGetValue(anchor, out var name))
                        {
                            inline.Hyperlink = link with { Anchor = name };
                        }
                        break;
                }
            }
        }
    }
}
