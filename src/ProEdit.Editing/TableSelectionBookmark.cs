using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>不持有单元格引用的表格选区快照，支持文档克隆后的嵌套表格选区恢复。</summary>
public readonly record struct TableSelectionBookmark(int TableIndex, int RowStart, int RowEnd, int ColumnStart, int ColumnEnd)
{
    /// <summary>撤销恢复时保留行列头操作方向。</summary>
    public TableSelectionKind Kind { get; init; }
    internal static TableSelectionBookmark? Capture(IEditorSession session)
    {
        if (session.SelectedTableCells.Count == 0 || session.TableSelections.Count == 0) return null;
        var range = session.TableSelections[0];
        var index = 0;
        var tables = new List<TableBlock>();
        CollectTables(session.Document.Blocks, tables);
        foreach (var table in tables)
        {
            if (ReferenceEquals(table, range.Table)) return new TableSelectionBookmark(index, range.RowStart, range.RowEnd, range.ColumnStart, range.ColumnEnd) { Kind = session.TableSelectionKind };
            index++;
        }
        return null;
    }

    internal bool Restore(IEditorMutableSession session)
    {
        if (session is not IEditorTableSelectionSession selection) return false;
        var tables = new List<TableBlock>();
        CollectTables(session.Document.Blocks, tables);
        if ((uint)TableIndex >= (uint)tables.Count) return false;
        selection.SelectTableRange(new TableSelectionRange(tables[TableIndex], RowStart, RowEnd, ColumnStart, ColumnEnd), Kind);
        return true;
    }

    private static void CollectTables(IReadOnlyList<Block> blocks, List<TableBlock> tables)
    {
        foreach (var block in blocks)
        {
            if (block is not TableBlock table) continue;
            tables.Add(table);
            foreach (var row in table.Rows)
            foreach (var cell in row.Cells) CollectTables(cell.Blocks, tables);
        }
    }
}
