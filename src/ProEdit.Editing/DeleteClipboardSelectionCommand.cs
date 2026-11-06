using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>删除开始剪切时捕获的选区，避免异步剪贴板等待期间的焦点变化导致漏删。</summary>
public sealed class DeleteClipboardSelectionCommand : IEditorUndoableCommand
{
    private readonly Document _document;
    private readonly TableSelectionBookmark? _table;
    private readonly TextRange[] _ranges;

    /// <summary>捕获当前文本或完整单元格选区，不修改文档。</summary>
    public DeleteClipboardSelectionCommand(IEditorSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _document = session.Document;
        _table = TableSelectionBookmark.Capture(session);
        _ranges = new TextRange[session.SelectionRanges.Count];
        for (var index = 0; index < _ranges.Length; index++) _ranges[index] = session.SelectionRanges[index].Normalize();
        Array.Sort(_ranges, static (left, right) => left.Start.CompareTo(right.Start));
    }

    /// <inheritdoc />
    public bool IsUndoable => true;

    /// <inheritdoc />
    public void Execute(IEditorMutableSession session)
    {
        // 切换文档后不应将旧选区应用到新文档。
        if (!ReferenceEquals(_document, session.Document)) return;
        if (_table is { } bookmark && bookmark.Restore(session))
        {
            session.Backspace();
            return;
        }
        for (var index = _ranges.Length - 1; index >= 0; index--)
        {
            if (_ranges[index].IsEmpty) continue;
            session.SetSelection(_ranges[index]);
            session.Backspace();
        }
    }
}
