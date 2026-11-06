using ProEdit.Documents;

namespace ProEdit.Editing;

// 仅负责表格片段到目标网格的映射，格式、资源合并与撤销由调用方负责。
internal static class TableClipboardPaste
{
    public static bool TryPaste(IEditorMutableSession session, TableBlock source, bool validateOnly = false)
    {
        if (source.Rows.Count == 0 || session.Document.ParagraphCount == 0) return false;
        var location = session.Document.GetParagraphLocation(session.Caret.ParagraphIndex);
        var target = location.Table;
        if (target is null || location.Cell is null) return false;
        var geometry = new TableSelectionGeometry(target);
        var anchor = geometry.GetCellRange(location.Cell);
        if (session.SelectedTableCells.Count > 0)
            foreach (var selected in session.TableSelections)
                if (ReferenceEquals(selected.Table, target)) { anchor = selected; break; }
        var startRow = anchor.RowStart;
        var startColumn = anchor.ColumnStart;
        var width = new TableSelectionGeometry(source).ColumnCount;
        var endRow = startRow + source.Rows.Count - 1;
        var endColumn = startColumn + width - 1;

        // 预先检查跨边界合并格，避免只覆盖其一部分后产生无效的合并结构。
        for (var rowIndex = startRow; rowIndex <= Math.Min(endRow, target.Rows.Count - 1); rowIndex++)
        foreach (var cell in target.Rows[rowIndex].Cells)
        {
            var area = geometry.GetCellRange(cell);
            if (area.ColumnEnd < startColumn || area.ColumnStart > endColumn) continue;
            if (area.ColumnStart < startColumn || area.ColumnEnd > endColumn || area.RowStart < startRow || area.RowEnd > endRow)
                throw new InvalidOperationException("粘贴范围跨越目标合并单元格边界，请先拆分目标单元格，或粘贴与合并区域匹配的网格。");
        }
        if (validateOnly) return true;

        var columns = Math.Max(geometry.ColumnCount, endColumn + 1);
        // 不足的行列按需补齐，原有范围外的单元格保持原对象和内容。
        while (target.Rows.Count <= endRow) target.Rows.Add(new TableRow());
        if (columns > geometry.ColumnCount)
            foreach (var row in target.Rows) CompleteRow(row, columns);
        else
            for (var rowIndex = startRow; rowIndex <= endRow; rowIndex++) CompleteRow(target.Rows[rowIndex], columns);
        for (var offset = 0; offset < source.Rows.Count; offset++)
        {
            var row = target.Rows[startRow + offset];
            var column = 0;
            var first = 0;
            while (first < row.Cells.Count && column < startColumn) column += Math.Max(1, row.Cells[first++].ColumnSpan);
            var last = first;
            while (last < row.Cells.Count && column <= endColumn) column += Math.Max(1, row.Cells[last++].ColumnSpan);
            var sourceRow = source.Rows[offset];
            CompleteRow(sourceRow, width);
            row.Cells.RemoveRange(first, last - first);
            row.Cells.InsertRange(first, sourceRow.Cells);
        }
        if (target.Properties.ColumnWidths.Count > 0)
            while (target.Properties.ColumnWidths.Count < columns)
            {
                var index = target.Properties.ColumnWidths.Count - startColumn;
                target.Properties.ColumnWidths.Add(index >= 0 && index < source.Properties.ColumnWidths.Count
                    ? source.Properties.ColumnWidths[index] : target.Properties.ColumnWidths[^1]);
            }

        // 先刷新段落索引，再将光标放回粘贴起点，防止沿用旧索引定位到相邻表格。
        var firstCell = source.Rows[0].Cells[0];
        var paragraph = firstCell.Paragraphs.Count > 0 ? firstCell.Paragraphs[0] : null;
        session.RefreshLayout();
        if (paragraph is not null)
            for (var index = 0; index < session.Document.ParagraphCount; index++)
                if (ReferenceEquals(session.Document.GetParagraph(index), paragraph))
                {
                    var position = new TextPosition(index, 0);
                    session.SetSelection(new TextRange(position, position));
                    break;
                }
        return true;
    }

    private static void CompleteRow(TableRow row, int columns)
    {
        // 将省略网格补成空格，保证新插入的片段拥有明确的逻辑列边界。
        var before = Math.Max(0, row.Properties.GridBefore ?? 0);
        for (var index = 0; index < before; index++) row.Cells.Insert(0, EmptyCell());
        row.Properties.GridBefore = null;
        row.Properties.GridAfter = null;
        var used = 0;
        foreach (var cell in row.Cells) used += Math.Max(1, cell.ColumnSpan);
        while (used++ < columns) row.Cells.Add(EmptyCell());
    }

    private static TableCell EmptyCell() => new(new[] { new ParagraphBlock() });
}
