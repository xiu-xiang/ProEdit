using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

// 在已有格式/段落聚合流程中排除矩形选区之外的段落，普通文字选区保持原有规则。
internal static class EditorSelectedParagraphs
{
    public static bool Contains(IEditorSession session, int index)
    {
        if (session.SelectedTableCells.Count == 0) return true;
        var ranges = session.SelectionRanges;
        for (var i = 0; i < ranges.Count; i++)
        {
            var range = ranges[i].Normalize();
            if (index >= range.Start.ParagraphIndex && index <= range.End.ParagraphIndex) return true;
        }
        return false;
    }
}
