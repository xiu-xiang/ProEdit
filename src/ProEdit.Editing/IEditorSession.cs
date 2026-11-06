using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Primitives;

namespace ProEdit.Editing;

public interface IEditorSession
{
    Document Document { get; }
    LayoutSettings LayoutSettings { get; }
    DocumentLayout Layout { get; }
    TextPosition Caret { get; }
    TextRange Selection { get; }
    IReadOnlyList<TextRange> SelectionRanges { get; }
    IReadOnlyList<TableSelectionRange> TableSelections { get; }
    /// <summary>完整选中的表格单元格；普通文字选区返回空集合。</summary>
    IReadOnlyList<TableCell> SelectedTableCells => Array.Empty<TableCell>();
    /// <summary>完整单元格选区的交互来源；普通文本选区按单元格处理。</summary>
    TableSelectionKind TableSelectionKind => TableSelectionKind.Cells;
    Guid? SelectedFloatingObjectId { get; }
    IReadOnlyList<Guid> SelectedFloatingObjectIds { get; }
    IReadOnlyList<int> DirtyPages { get; }
    long DirtyVersion { get; }

    event EventHandler? Changed;

    bool TryGetCaretPoint(out DocPoint point, out int lineIndex);
    /// <summary>查询任意文档位置的光标几何；不支持的会话仅能查询当前插入点。</summary>
    bool TryGetCaretPoint(TextPosition position, out DocPoint point, out int lineIndex)
    {
        if (position.Equals(Caret)) return TryGetCaretPoint(out point, out lineIndex);
        point = default; lineIndex = -1; return false;
    }
}

public interface IEditorMutableSession : IEditorSession
{
    void UpdateLayout(float viewportWidth, float viewportHeight);
    void RefreshLayout();

    void InsertText(ReadOnlySpan<char> text);
    void InsertEquation(MathElement root, TextStyleProperties? style = null, string? styleId = null);
    void InsertParagraphBreak();
    void InsertInline(Inline inline);
    void InsertInlines(IReadOnlyList<Inline> inlines);
    void InsertBlock(Block block);

    void Backspace();
    void DeleteForward();

    void MoveLeft(bool extendSelection);
    void MoveRight(bool extendSelection);
    void MoveUp(bool extendSelection);
    void MoveDown(bool extendSelection);
    void MoveLineStart(bool extendSelection);
    void MoveLineEnd(bool extendSelection);
    void MoveDocumentStart(bool extendSelection);
    void MoveDocumentEnd(bool extendSelection);
    void MovePageUp(bool extendSelection);
    void MovePageDown(bool extendSelection);
    void SelectAll();

    void SetCaretFromPoint(float x, float y, bool extendSelection);
    void SetCaretFromPoint(float x, float y, SelectionUpdateMode mode);
    /// <summary>恢复完整单元格矩形选区；不支持的会话退回普通文字选区。</summary>
    void RestoreTableSelection(TextRange selection) => SetSelection(selection);
    void SetSelection(TextRange selection);
    void SetSelection(TextRange selection, SelectionUpdateMode mode);
    bool TrySelectWordFromPoint(float x, float y, SelectionUpdateMode mode);
    bool TrySelectParagraphFromPoint(float x, float y, SelectionUpdateMode mode);
    bool TrySelectFirstFloatingObject();
}
