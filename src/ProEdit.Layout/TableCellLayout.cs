using ProEdit.Documents;
using ProEdit.Primitives;

namespace ProEdit.Layout;

public sealed record TableCellLayout(
    int RowIndex,
    int ColumnIndex,
    int ColumnSpan,
    int RowSpan,
    DocRect Bounds,
    IReadOnlyList<TableCellLine> Lines,
    IReadOnlyList<TableLayout> Tables,
    TableCellProperties Properties,
    DocThickness Padding,
    bool IsMergeContinuation = false,
    int MergeOriginRowIndex = -1,
    int MergeOriginColumnIndex = -1)
{
    /// <summary>对应的文档单元格；分页合并延续区域指向合并起始格。</summary>
    public TableCell? SourceCell { get; init; }
}
