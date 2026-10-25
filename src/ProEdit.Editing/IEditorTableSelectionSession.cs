namespace ProEdit.Editing;

/// <summary>允许平台交互按网格范围选择完整的表格单元格。</summary>
public interface IEditorTableSelectionSession
{
    /// <summary>选择范围及其相交的完整合并区域。</summary>
    void SelectTableRange(TableSelectionRange range);
}
