using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>调整指定段落内图片尺寸，作为单次操作记录撤销。</summary>
public sealed class ResizeImageCommand(int paragraphIndex, int inlineIndex, float width, float height) : IEditorUndoableCommand
{
    /// <inheritdoc />
    public bool IsUndoable => true;
    /// <inheritdoc />
    public void Execute(IEditorMutableSession session)
    {
        // 尺寸必须有效，防止非法几何进入排版与 DOCX 序列化。
        if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0 || width > 10000 || height > 10000)
            throw new ArgumentOutOfRangeException(nameof(width), "图片宽高必须在 0 至 10000 DIP 范围内。");
        if ((uint)paragraphIndex >= (uint)session.Document.ParagraphCount) return;
        var paragraph = session.Document.GetParagraph(paragraphIndex);
        if ((uint)inlineIndex >= (uint)paragraph.Inlines.Count || paragraph.Inlines[inlineIndex] is not ImageInline image) return;
        image.Width = width;
        image.Height = height;
        session.RefreshLayout();
    }
}
