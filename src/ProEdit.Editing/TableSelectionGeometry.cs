using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>按表格网格计算完整单元格范围，统一处理横向与纵向合并。</summary>
public sealed class TableSelectionGeometry
{
    private readonly TableBlock _table;
    private readonly List<Cell> _cells = new();
    private readonly Dictionary<TableCell, Cell> _byCell = new();
    /// <summary>网格列数，包括行前、行后省略网格。</summary>
    public int ColumnCount { get; }

    /// <summary>从当前表格模型建立几何快照；结构变化后应重新创建。</summary>
    public TableSelectionGeometry(TableBlock table)
    {
        _table = table;
        var columns = table.Properties.ColumnWidths.Count;
        for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            var row = table.Rows[rowIndex];
            var column = Math.Max(0, row.Properties.GridBefore ?? 0);
            foreach (var source in row.Cells)
            {
                var cell = new Cell(source, rowIndex, column, Math.Max(1, source.ColumnSpan));
                if (source.VerticalMerge == TableCellVerticalMerge.Continue)
                    for (var index = _cells.Count - 1; index >= 0; index--)
                    {
                        var prior = _cells[index];
                        if (prior.Row != rowIndex - 1 || prior.Column != column || prior.Right != cell.Right) continue;
                        var origin = prior.Origin ?? prior;
                        if (origin.Source.VerticalMerge == TableCellVerticalMerge.Restart)
                        { cell.Origin = origin; origin.Bottom = rowIndex; }
                        break;
                    }
                _cells.Add(cell);
                _byCell.Add(source, cell);
                column = cell.Right + 1;
            }
            columns = Math.Max(columns, column + Math.Max(0, row.Properties.GridAfter ?? 0));
        }
        ColumnCount = Math.Max(1, columns);
    }

    /// <summary>取得单元格所属完整合并区域，延续格返回合并起始格范围。</summary>
    public TableSelectionRange GetCellRange(TableCell source)
    {
        if (_byCell.TryGetValue(source, out var item))
        {
            var origin = item.Origin ?? item;
            return new TableSelectionRange(_table, origin.Row, origin.Bottom, origin.Column, origin.Right);
        }
        throw new ArgumentException("单元格不属于当前表格。", nameof(source));
    }

    /// <summary>将范围扩展到相交合并格的完整边界，直至范围稳定。</summary>
    public TableSelectionRange Expand(TableSelectionRange requested)
    {
        if (!ReferenceEquals(requested.Table, _table)) throw new ArgumentException("选区不属于当前表格。", nameof(requested));
        var range = requested.Normalize();
        range = range with { RowStart = Math.Clamp(range.RowStart, 0, Math.Max(0, _table.Rows.Count - 1)), RowEnd = Math.Clamp(range.RowEnd, 0, Math.Max(0, _table.Rows.Count - 1)), ColumnStart = Math.Clamp(range.ColumnStart, 0, ColumnCount - 1), ColumnEnd = Math.Clamp(range.ColumnEnd, 0, ColumnCount - 1) };
        bool changed;
        do
        {
            changed = false;
            foreach (var cell in _cells)
            {
                if (cell.Origin is not null || cell.Row > range.RowEnd || cell.Bottom < range.RowStart || cell.Column > range.ColumnEnd || cell.Right < range.ColumnStart) continue;
                var next = range with { RowStart = Math.Min(range.RowStart, cell.Row), RowEnd = Math.Max(range.RowEnd, cell.Bottom), ColumnStart = Math.Min(range.ColumnStart, cell.Column), ColumnEnd = Math.Max(range.ColumnEnd, cell.Right) };
                changed |= next != range;
                range = next;
            }
        } while (changed);
        return range;
    }

    private sealed class Cell(TableCell source, int row, int column, int span)
    {
        public TableCell Source { get; } = source;
        public int Row { get; } = row;
        public int Bottom { get; set; } = row;
        public int Column { get; } = column;
        public int Right { get; } = column + span - 1;
        public Cell? Origin { get; set; }
    }
}
