namespace ProEdit.Editing;

/// <summary>表格选区的交互来源，用于限制行列头的结构操作。</summary>
public enum TableSelectionKind
{
    /// <summary>单元格矩形选区。</summary>
    Cells,
    /// <summary>行头选择。</summary>
    Rows,
    /// <summary>列头选择。</summary>
    Columns,
    /// <summary>左上角选择整个表格。</summary>
    Table
}

/// <summary>允许平台交互按网格范围选择完整的表格单元格。</summary>
public interface IEditorTableSelectionSession
{
    /// <summary>选择范围及其相交的完整合并区域。</summary>
    void SelectTableRange(TableSelectionRange range);
    /// <summary>选择网格范围并记录行头、列头或单元格来源。</summary>
    void SelectTableRange(TableSelectionRange range, TableSelectionKind kind) => SelectTableRange(range);
}
