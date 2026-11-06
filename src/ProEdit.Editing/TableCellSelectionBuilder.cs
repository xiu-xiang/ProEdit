using ProEdit.Documents;
using ProEdit.Layout;

namespace ProEdit.Editing;

// 负责表格几何选区到文档文本范围的映射；缓存随排版快照失效，拖动时复用集合。
internal sealed class TableCellSelectionBuilder(Document document)
{
    private DocumentLayout? _layout;
    private TableBlock? _table;
    private readonly List<CellEntry> _entries = new();

    private TableSelectionGeometry? _geometry;

    public bool TryBuild(DocumentLayout layout, TextPosition anchor, TextPosition caret,
        List<TextRange> ranges, List<TableCell> cells, out TableSelectionRange rectangle, bool includeSingleCell = false)
    {
        if (!TryGetRectangle(layout, anchor, caret, out rectangle, includeSingleCell)) return false;
        return TryBuild(layout, rectangle, ranges, cells, out rectangle);
    }

    // 先仅计算几何范围，供拖动路径跳过未改变的选区，避免重建文本范围和高亮集合。
    public bool TryGetRectangle(DocumentLayout layout, TextPosition anchor, TextPosition caret,
        out TableSelectionRange rectangle, bool includeSingleCell = false)
    {
        rectangle = default;
        var first = document.GetParagraphLocation(anchor.ParagraphIndex);
        var last = document.GetParagraphLocation(caret.ParagraphIndex);
        if (first.Table is null || !ReferenceEquals(first.Table, last.Table) || first.Cell is null || last.Cell is null) return false;
        if (!includeSingleCell && ReferenceEquals(first.Cell, last.Cell)) return false;
        EnsureEntries(layout, first.Table);
        var start = _geometry!.GetCellRange(first.Cell);
        var end = _geometry.GetCellRange(last.Cell);
        rectangle = _geometry.Expand(new TableSelectionRange(first.Table, Math.Min(start.RowStart, end.RowStart), Math.Max(start.RowEnd, end.RowEnd),
            Math.Min(start.ColumnStart, end.ColumnStart), Math.Max(start.ColumnEnd, end.ColumnEnd)));
        return true;
    }

    // 行列头同样先归一化合并范围，再决定是否需要通知界面。
    public TableSelectionRange Expand(DocumentLayout layout, TableSelectionRange requested)
    {
        EnsureEntries(layout, requested.Table);
        return _geometry!.Expand(requested);
    }

    public bool TryBuild(DocumentLayout layout, TableSelectionRange requested,
        List<TextRange> ranges, List<TableCell> cells, out TableSelectionRange rectangle)
    {
        EnsureEntries(layout, requested.Table);
        rectangle = _geometry!.Expand(requested);
        ranges.Clear();
        cells.Clear();
        foreach (var entry in _entries)
        {
            var area = entry.Area;
            if (area.RowStart > rectangle.RowEnd || area.RowEnd < rectangle.RowStart || area.ColumnStart > rectangle.ColumnEnd || area.ColumnEnd < rectangle.ColumnStart) continue;
            AddSelectedCells(entry.Cell, cells);
            if (entry.Count == 0) continue;
            var finalIndex = entry.Start + entry.Count - 1;
            ranges.Add(new TextRange(new TextPosition(entry.Start, 0),
                new TextPosition(finalIndex, DocumentEditHelpers.GetParagraphLength(document.GetParagraph(finalIndex)))));
        }
        return ranges.Count > 0;
    }

    private void EnsureEntries(DocumentLayout layout, TableBlock table)
    {
        if (!ReferenceEquals(layout, _layout) || !ReferenceEquals(table, _table)) BuildEntries(layout, table);
    }

    private static void AddSelectedCells(TableCell cell, List<TableCell> cells)
    {
        cells.Add(cell);
        foreach (var block in cell.Blocks)
        {
            if (block is not TableBlock nested) continue;
            foreach (var row in nested.Rows)
            foreach (var child in row.Cells) AddSelectedCells(child, cells);
        }
    }

    private void BuildEntries(DocumentLayout layout, TableBlock table)
    {
        _layout = layout;
        _table = table;
        _geometry = new TableSelectionGeometry(table);
        _entries.Clear();
        var index = 0;
        FindTableStart(document.Blocks, table, ref index);
        foreach (var row in table.Rows)
        foreach (var cell in row.Cells)
        {
            var count = CountParagraphs(cell.Blocks);
            _entries.Add(new CellEntry(cell, _geometry.GetCellRange(cell), index, count));
            index += count;
        }
    }

    private static bool FindTableStart(IReadOnlyList<Block> blocks, TableBlock target, ref int index)
    {
        foreach (var block in blocks)
        {
            if (ReferenceEquals(block, target)) return true;
            if (block is ParagraphBlock) index++;
            else if (block is TableBlock table)
                foreach (var row in table.Rows)
                foreach (var cell in row.Cells)
                    if (FindTableStart(cell.Blocks, target, ref index)) return true;
        }
        return false;
    }

    private static int CountParagraphs(IReadOnlyList<Block> blocks)
    {
        var count = 0;
        foreach (var block in blocks)
        {
            if (block is ParagraphBlock) count++;
            else if (block is TableBlock table)
                foreach (var row in table.Rows)
                foreach (var cell in row.Cells) count += CountParagraphs(cell.Blocks);
        }
        return count;
    }

    private sealed record CellEntry(TableCell Cell, TableSelectionRange Area, int Start, int Count);
}
