using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.Primitives;
using SkiaSharp;

namespace ProEdit.Controls.Skia;

// 表格边线交互只负责命中、预览和手势状态；最终修改交给共享表格命令及撤销栈。
internal sealed class DocumentTableResizeInteraction(ProEditDocumentHost host) : IDisposable
{
    private Hit? _active;
    private float _position;
    private readonly SKPaint _guide = new() { Color = new SKColor(45, 115, 210), StrokeWidth = 1, IsAntialias = true };
    public bool IsActive => _active.HasValue;
    public DocumentTableResizeAxis AxisAt(float x, float y) => _active?.Axis ?? FindHit(host.Layout.Tables, x, y)?.Axis ?? DocumentTableResizeAxis.None;
    public void Cancel() => _active = null;

    public bool Handle(in EditorPointerEvent pointer)
    {
        if (host.IsReadOnly) { Cancel(); return false; }
        if (pointer.Kind == EditorPointerKind.Down && pointer.Button == EditorPointerButton.Primary && pointer.Modifiers == EditorModifiers.None)
        {
            _active = FindHit(host.Layout.Tables, pointer.X, pointer.Y);
            if (_active is not { } hit) return false;
            _position = hit.Position;
            host.EditorSession.SetSelection(new TextRange(hit.Anchor, hit.Anchor));
            return true;
        }
        if (_active is not { } active) return false;
        if (pointer.Kind is not (EditorPointerKind.Move or EditorPointerKind.Up)) return false;
        var raw = active.Axis == DocumentTableResizeAxis.Column ? pointer.X : pointer.Y;
        var delta = raw - active.Position;
        if (active.Axis == DocumentTableResizeAxis.Column)
        {
            var widths = active.Layout.ColumnWidths;
            var minimum = active.Index + 1 < widths.Count ? MathF.Min(24f, (widths[active.Index] + widths[active.Index + 1]) / 2f) : 24f;
            delta = MathF.Max(minimum - widths[active.Index], delta);
            if (active.Index + 1 < widths.Count) delta = MathF.Min(widths[active.Index + 1] - minimum, delta);
        }
        else delta = MathF.Max(16f - active.Height, delta);
        _position = active.Position + delta;
        if (pointer.Kind == EditorPointerKind.Up)
        {
            Cancel();
            // 释放时才提交尺寸，预览阶段不修改模型，取消及丢失捕获无需回滚。
            if (MathF.Abs(delta) < 1f / host.Zoom) return true;
            if (active.Axis == DocumentTableResizeAxis.Column)
            {
                var widths = active.Layout.ColumnWidths.ToArray();
                widths[active.Index] += delta;
                if (active.Index + 1 < widths.Length) widths[active.Index + 1] -= delta;
                host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Layout.ColumnWidthsSet,
                    new EditorTableColumnWidthsRequest(widths)).GetAwaiter().GetResult();
            }
            else host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Layout.RowHeightSet,
                new EditorTableRowHeightRequest(active.Index, active.Height + delta, TableRowHeightRule.AtLeast)).GetAwaiter().GetResult();
        }
        return true;
    }

    public void Draw(SKCanvas canvas)
    {
        if (_active is not { } hit) return;
        _guide.StrokeWidth = 1f / host.Zoom;
        if (hit.Axis == DocumentTableResizeAxis.Column) canvas.DrawLine(_position, hit.Layout.Bounds.Top, _position, hit.Layout.Bounds.Bottom, _guide);
        else canvas.DrawLine(hit.Layout.Bounds.Left, _position, hit.Layout.Bounds.Right, _position, _guide);
    }

    private Hit? FindHit(IReadOnlyList<TableLayout> tables, float x, float y)
    {
        var tolerance = 4f / host.Zoom;
        foreach (var table in tables)
        {
            foreach (var cell in table.Cells)
            {
                var nested = FindHit(cell.Tables, x, y);
                if (nested.HasValue) return nested;
            }
            if (x < table.Bounds.Left - tolerance || x > table.Bounds.Right + tolerance || y < table.Bounds.Top - tolerance || y > table.Bounds.Bottom + tolerance) continue;
            TableCellLine? anchor = null;
            foreach (var cell in table.Cells) if (cell.Lines.Count > 0) { anchor = cell.Lines[0]; break; }
            if (anchor is null) continue;
            var position = new TextPosition(anchor.ParagraphIndex, anchor.StartOffset);
            // 无内边距的单元格文字可能紧贴边线，优先保留文字点击和拖选。
            var overText = false;
            foreach (var cell in table.Cells)
            foreach (var line in cell.Lines)
                if (x > line.X + 0.5f && x < line.X + line.Width && y > line.Y + 2f && y < line.Y + line.LineHeight - 2f) overText = true;
            if (overText) continue;
            var boundary = table.Bounds.Left + table.CellSpacing;
            for (var column = 0; column < table.ColumnWidths.Count; column++)
            {
                boundary += table.ColumnWidths[column];
                if (MathF.Abs(x - boundary) <= tolerance)
                    foreach (var cell in table.Cells)
                        if (cell.ColumnIndex + cell.ColumnSpan - 1 == column && y >= cell.Bounds.Top && y <= cell.Bounds.Bottom)
                            return new Hit(table, DocumentTableResizeAxis.Column, column, boundary, 0, position);
                boundary += table.CellSpacing;
            }
            boundary = table.Bounds.Top + table.CellSpacing;
            for (var row = 0; row < table.RowHeights.Count; row++)
            {
                boundary += table.RowHeights[row];
                // 分页截断处不是实际行底边，避免把跨页片段高度写回整行。
                if (!(table.ContinuesOnNext && row == table.RowHeights.Count - 1) && MathF.Abs(y - boundary) <= tolerance)
                    foreach (var cell in table.Cells)
                        if (MathF.Abs(cell.Bounds.Bottom - boundary) < 1 && x >= cell.Bounds.Left && x <= cell.Bounds.Right)
                            return new Hit(table, DocumentTableResizeAxis.Row, cell.RowIndex + cell.RowSpan - 1, boundary, table.RowHeights[row], position);
                boundary += table.CellSpacing;
            }
        }
        return null;
    }

    public void Dispose() => _guide.Dispose();
    private readonly record struct Hit(TableLayout Layout, DocumentTableResizeAxis Axis, int Index, float Position, float Height, TextPosition Anchor);
}

/// <summary>鼠标命中的表格边线方向。</summary>
public enum DocumentTableResizeAxis
{
    /// <summary>未命中表格边线。</summary>
    None,
    /// <summary>调整列宽。</summary>
    Column,
    /// <summary>调整行高。</summary>
    Row
}
