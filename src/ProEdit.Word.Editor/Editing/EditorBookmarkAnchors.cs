using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;

namespace ProEdit.Word.Editor.Editing;

internal static class EditorBookmarkAnchors
{
    public static void Insert(Document document, TextRange range, int id, string name)
    {
        var start = new BookmarkStartInline(id, name);
        var end = new BookmarkEndInline(id);
        var first = document.GetParagraph(range.Start.ParagraphIndex);
        if (range.IsEmpty)
        {
            // 空书签由相邻的零宽标记构成，不插入可见占位文字。
            InsertMarkers(first, range.Start.Offset, [start, end]);
            return;
        }

        InsertMarkers(document.GetParagraph(range.End.ParagraphIndex), range.End.Offset, [end]);
        InsertMarkers(first, range.Start.Offset, [start]);
    }

    private static void InsertMarkers(ParagraphBlock paragraph, int offset, Inline[] markers)
    {
        if (paragraph.Inlines.Count == 0 && !string.IsNullOrEmpty(paragraph.Text))
        {
            paragraph.Inlines.Add(new RunInline(paragraph.Text));
        }

        var position = 0;
        for (var index = 0; index < paragraph.Inlines.Count; index++)
        {
            var inline = paragraph.Inlines[index];
            if (position >= offset)
            {
                paragraph.Inlines.InsertRange(index, markers);
                return;
            }

            var length = DocumentEditHelpers.GetInlineLength(inline);
            if (inline is RunInline run && offset < position + length)
            {
                var split = offset - position;
                // 拆分文本时保留链接、样式和原有字符内容。
                paragraph.Inlines[index] = Slice(run, 0, split);
                paragraph.Inlines.InsertRange(index + 1, markers);
                paragraph.Inlines.Insert(index + 1 + markers.Length, Slice(run, split, length - split));
                return;
            }
            position += length;
        }

        paragraph.Inlines.AddRange(markers);
    }

    private static RunInline Slice(RunInline run, int start, int length)
    {
        return new RunInline(run.Text.SliceBuffer(start, length), run.Style)
        {
            StyleId = run.StyleId,
            Hyperlink = run.Hyperlink
        };
    }
}
