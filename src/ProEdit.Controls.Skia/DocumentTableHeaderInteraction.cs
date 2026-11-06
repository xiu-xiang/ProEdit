using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using SkiaSharp;

namespace ProEdit.Controls.Skia;

// 表格上沿与左沿的轻量选择条，不占用文档布局或修改保存内容。
internal sealed class DocumentTableHeaderInteraction(ProEditDocumentHost host) : IDisposable
{
    private DocumentLayout? _layout;
    private readonly List<Info> _tables = new();
    private readonly Dictionary<TableCell, TableBlock> _sources = new();
    private Hit? _anchor;
    private readonly SKPaint _paint = new() { Color = new SKColor(90, 112, 135, 180), IsAntialias = true };
    public void Cancel() => _anchor = null;
    public bool IsHandle(float x, float y) => FindHit(x, y).HasValue;

    public bool Handle(in EditorPointerEvent pointer)
    {
        if (host.EditorSession is not IEditorTableSelectionSession selection) return false;
        if (pointer.Kind == EditorPointerKind.Down && pointer.Button == EditorPointerButton.Primary)
        {
            _anchor = FindHit(pointer.X, pointer.Y);
            if (_anchor is not { } hit) return false;
            selection.SelectTableRange(hit.Range, SelectionKind(hit.Kind));
            return true;
        }
        if (_anchor is not { } anchor) return false;
        if (pointer.Kind == EditorPointerKind.Move && pointer.Button == EditorPointerButton.Primary)
        {
            var end = FindHit(pointer.X, pointer.Y);
            if (end is { } last && last.Kind == anchor.Kind && ReferenceEquals(last.Range.Table, anchor.Range.Table))
                selection.SelectTableRange(anchor.Range with
                {
                    RowStart = Math.Min(anchor.Range.RowStart, last.Range.RowStart), RowEnd = Math.Max(anchor.Range.RowEnd, last.Range.RowEnd),
                    ColumnStart = Math.Min(anchor.Range.ColumnStart, last.Range.ColumnStart), ColumnEnd = Math.Max(anchor.Range.ColumnEnd, last.Range.ColumnEnd)
                }, SelectionKind(anchor.Kind));
            return true;
        }
        if (pointer.Kind == EditorPointerKind.Up) { Cancel(); return true; }
        return false;
    }

    // 行列头意图独立于合并后的矩形边界。
    private static TableSelectionKind SelectionKind(int kind) => kind switch
    {
        1 => TableSelectionKind.Columns,
        2 => TableSelectionKind.Rows,
        _ => TableSelectionKind.Table
    };

    private Hit? FindHit(float x, float y)
    {
        EnsureTables();
        var unit = 1f / host.Zoom;
        // 优先内层表格，选择范围仍对应其实际源表格。
        for (var index = _tables.Count - 1; index >= 0; index--)
        {
            var info = _tables[index]; var table = info.Layout;
            var top = y >= table.Bounds.Top - 14 * unit && y <= table.Bounds.Top - 5 * unit;
            var left = x >= table.Bounds.Left - 14 * unit && x <= table.Bounds.Left - 5 * unit;
            if (top && left) return new Hit(new TableSelectionRange(info.Table, 0, info.Table.Rows.Count - 1, 0, info.Geometry.ColumnCount - 1), 0);
            if (top && x >= table.Bounds.Left && x <= table.Bounds.Right)
            {
                var edge = table.Bounds.Left + table.CellSpacing;
                for (var column = 0; column < table.ColumnWidths.Count; column++)
                {
                    edge += table.ColumnWidths[column];
                    if (x <= edge) return new Hit(new TableSelectionRange(info.Table, 0, info.Table.Rows.Count - 1, column, column), 1);
                    edge += table.CellSpacing;
                }
            }
            if (left && y >= table.Bounds.Top && y <= table.Bounds.Bottom)
            {
                var edge = table.Bounds.Top + table.CellSpacing;
                for (var row = 0; row < table.RowHeights.Count; row++)
                {
                    edge += table.RowHeights[row];
                    if (y <= edge) return new Hit(new TableSelectionRange(info.Table, info.Rows[row], info.Rows[row], 0, info.Geometry.ColumnCount - 1), 2);
                    edge += table.CellSpacing;
                }
            }
        }
        return null;
    }

    public void Draw(SKCanvas canvas)
    {
        EnsureTables();
        var unit = 1f / host.Zoom;
        _paint.StrokeWidth = unit;
        var clip = canvas.LocalClipBounds;
        foreach (var info in _tables)
        {
            var table = info.Layout;
            if (table.Bounds.Bottom < clip.Top || table.Bounds.Top - 14 * unit > clip.Bottom || table.Bounds.Right < clip.Left || table.Bounds.Left - 14 * unit > clip.Right) continue;
            // 用箭头标识可点击的列头、行头，避免创建额外的 Avalonia 控件。
            var x = table.Bounds.Left + table.CellSpacing;
            foreach (var width in table.ColumnWidths)
            {
                var center = x + width / 2f;
                canvas.DrawLine(center - 3 * unit, table.Bounds.Top - 11 * unit, center, table.Bounds.Top - 7 * unit, _paint);
                canvas.DrawLine(center, table.Bounds.Top - 7 * unit, center + 3 * unit, table.Bounds.Top - 11 * unit, _paint);
                x += width + table.CellSpacing;
            }
            var y = table.Bounds.Top + table.CellSpacing;
            foreach (var height in table.RowHeights)
            {
                var center = y + height / 2f;
                canvas.DrawLine(table.Bounds.Left - 11 * unit, center - 3 * unit, table.Bounds.Left - 7 * unit, center, _paint);
                canvas.DrawLine(table.Bounds.Left - 7 * unit, center, table.Bounds.Left - 11 * unit, center + 3 * unit, _paint);
                y += height + table.CellSpacing;
            }
            canvas.DrawRect(table.Bounds.Left - 12 * unit, table.Bounds.Top - 12 * unit, 6 * unit, 6 * unit, _paint);
        }
    }

    private void EnsureTables()
    {
        if (ReferenceEquals(_layout, host.Layout)) return;
        _layout = host.Layout;
        _tables.Clear();
        _sources.Clear();
        AddSources(host.Document.Blocks);
        AddTables(host.Layout.Tables);
    }

    private void AddSources(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is not TableBlock table) continue;
            foreach (var row in table.Rows)
            foreach (var cell in row.Cells)
            {
                _sources[cell] = table;
                AddSources(cell.Blocks);
            }
        }
    }

    private void AddTables(IReadOnlyList<TableLayout> layouts)
    {
        foreach (var layout in layouts)
        {
            TableBlock? source = null;
            foreach (var cell in layout.Cells)
            {
                if (cell.SourceCell is null) continue;
                _sources.TryGetValue(cell.SourceCell, out source);
                if (source is not null) break;
            }
            if (source is not null)
            {
                var geometry = new TableSelectionGeometry(source);
                var rows = new int[layout.RowHeights.Count];
                var y = layout.Bounds.Top + layout.CellSpacing;
                for (var row = 0; row < rows.Length; row++)
                {
                    var center = y + layout.RowHeights[row] / 2f;
                    var bestSpan = int.MaxValue;
                    foreach (var cell in layout.Cells)
                        if (cell.Bounds.Top <= center && cell.Bounds.Bottom >= center && cell.RowSpan < bestSpan)
                        { rows[row] = cell.RowIndex; bestSpan = cell.RowSpan; }
                    rows[row] = Math.Clamp(rows[row], 0, source.Rows.Count - 1);
                    y += layout.RowHeights[row] + layout.CellSpacing;
                }
                _tables.Add(new Info(layout, source, geometry, rows));
            }
            foreach (var cell in layout.Cells) AddTables(cell.Tables);
        }
    }

    public void Dispose() => _paint.Dispose();
    private sealed record Info(TableLayout Layout, TableBlock Table, TableSelectionGeometry Geometry, int[] Rows);
    private readonly record struct Hit(TableSelectionRange Range, int Kind);
}
