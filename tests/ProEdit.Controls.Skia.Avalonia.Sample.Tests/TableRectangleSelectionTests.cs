using Avalonia.Headless.XUnit;
using ProEdit.Documents;
using ProEdit.Editing;
using SkiaSharp;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

public sealed class TableRectangleSelectionTests
{
    // 撤销之后继续编辑，选区仍须限制在原来的列内。
    [AvaloniaFact]
    public async Task UndoRestoresColumnSelectionBeforeFurtherEditing()
    {
        using var host = CreateHost();
        Drag(host, 0, 1, 2, 1);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(3, host.EditorSession.SelectedTableCells.Count);
        host.Backspace();
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
            Assert.Equal(col == 1 ? "" : $"R{row}C{col}", DocumentEditHelpers.GetParagraphText(table.Rows[row].Cells[col].Paragraphs[0]));
    }

    [AvaloniaFact]
    public void ReverseColumnDragAndClickRestoreNormalTextSelection()
    {
        using var host = CreateHost();
        Drag(host, 2, 1, 0, 1);
        Assert.Equal(3, host.EditorSession.SelectedTableCells.Count);
        var line = host.Layout.Tables[0].Cells[0].Lines[0];
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, line.X + 0.1f, line.Y + line.LineHeight / 2f, EditorPointerButton.Primary, EditorModifiers.None, 1));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, line.X + line.Width / 2f, line.Y + line.LineHeight / 2f, EditorPointerButton.Primary, EditorModifiers.None, 0));
        Assert.Empty(host.EditorSession.SelectedTableCells);
        Assert.True(host.EditorSession.Selection.End.Offset < line.Length);
    }

    [AvaloniaFact]
    public void RectangleIncludesMergedOriginAndExcludesNeighbouringColumn()
    {
        using var host = CreateHost();
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        table.Rows[0].Cells[0].VerticalMerge = TableCellVerticalMerge.Restart;
        table.Rows[1].Cells[0].VerticalMerge = TableCellVerticalMerge.Continue;
        table.Rows[1].Cells[0].Paragraphs[0].Inlines.Clear();
        table.Rows[1].Cells[0].Paragraphs[0].Text = "";
        host.EditorSession.RefreshLayout();
        Drag(host, 0, 0, 1, 1);
        var selected = Assert.Single(host.EditorSession.TableSelections);
        Assert.Equal((0, 1, 0, 1), (selected.RowStart, selected.RowEnd, selected.ColumnStart, selected.ColumnEnd));
        Assert.Contains(table.Rows[0].Cells[0], host.EditorSession.SelectedTableCells);
        Assert.DoesNotContain(table.Rows[0].Cells[2], host.EditorSession.SelectedTableCells);
    }

    [AvaloniaFact]
    public async Task ColumnFormattingAndDeletionDoNotTouchNeighbouringCells()
    {
        using var host = CreateHost();
        Drag(host, 0, 1, 2, 1);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle);
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
        {
            var run = Assert.IsType<RunInline>(table.Rows[row].Cells[col].Paragraphs[0].Inlines[0]);
            Assert.Equal(col == 1, run.Style?.FontWeight == DocFontWeight.Bold);
        }
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle);
        for (var row = 0; row < 3; row++)
            Assert.NotEqual(DocFontWeight.Bold, Assert.IsType<RunInline>(table.Rows[row].Cells[1].Paragraphs[0].Inlines[0]).Style?.FontWeight);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Paragraph.AlignCenter);
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
            Assert.Equal(col == 1, table.Rows[row].Cells[col].Paragraphs[0].Properties.Alignment == ParagraphAlignment.Center);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Font.ChangeCaseLower);
        host.Document.Styles.ParagraphStyles["Chosen"] = new ParagraphStyleDefinition("Chosen");
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Styles.Apply, "Chosen");
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
        {
            Assert.Equal(col == 1 ? $"r{row}c{col}" : $"R{row}C{col}", DocumentEditHelpers.GetParagraphText(table.Rows[row].Cells[col].Paragraphs[0]));
            Assert.Equal(col == 1, table.Rows[row].Cells[col].Paragraphs[0].StyleId == "Chosen");
        }
        host.Backspace();
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
            Assert.Equal(col == 1 ? "" : $"R{row}C{col}", DocumentEditHelpers.GetParagraphText(table.Rows[row].Cells[col].Paragraphs[0]));
        Assert.Empty(host.EditorSession.SelectedTableCells);
    }

    [AvaloniaFact]
    public void VerticalDragSelectsOnlyTheTargetColumn()
    {
        using var host = CreateHost();
        Drag(host, 0, 1, 2, 1);
        Assert.True(host.TryGetService<ISelectionTextService>(out var service));
        Assert.True(service.TryGetSelectionText(out var text));
        Assert.Contains("R0C1", text);
        Assert.Contains("R1C1", text);
        Assert.Contains("R2C1", text);
        Assert.DoesNotContain("R0C2", text);
        Assert.DoesNotContain("R1C0", text);
    }

    [AvaloniaFact]
    public void DragStartingAtCellTextEndIncludesTheStartingCell()
    {
        using var host = CreateHost();
        Drag(host, 1, 0, 1, 2, true);
        Assert.True(host.TryGetService<ISelectionTextService>(out var service));
        Assert.True(service.TryGetSelectionText(out var text));
        Assert.Contains("R1C0", text);
        Assert.Contains("R1C1", text);
        Assert.Contains("R1C2", text);
    }

    [AvaloniaFact]
    public void CrossCellSelectionHighlightsEmptyCellArea()
    {
        using var host = CreateHost();
        Drag(host, 0, 1, 2, 1);
        var cell = host.Layout.Tables[0].Cells.Single(item => item.RowIndex == 1 && item.ColumnIndex == 1);
        using var bitmap = new SKBitmap(1000, 1200);
        using var canvas = new SKCanvas(bitmap);
        host.Render(canvas, bitmap.Width, bitmap.Height);
        var pixel = bitmap.GetPixel((int)cell.Bounds.Right - 8, (int)cell.Bounds.Bottom - 3);
        Assert.True(pixel.Blue > pixel.Red + 25, "单元格空白区域也应显示选中高亮。");
    }

    private static ProEditDocumentHost CreateHost()
    {
        var document = new Document();
        document.Blocks.Clear();
        var rows = new List<TableRow>();
        for (var row = 0; row < 3; row++)
        {
            var cells = new List<TableCell>();
            for (var column = 0; column < 3; column++) cells.Add(new TableCell(new[] { new ParagraphBlock($"R{row}C{column}") }));
            rows.Add(new TableRow(cells));
        }
        var table = new TableBlock(rows);
        table.Properties.LayoutMode = TableLayoutMode.Fixed;
        table.Properties.ColumnWidths.AddRange(new[] { 100f, 100f, 100f });
        document.Blocks.Add(table);
        var host = new ProEditDocumentHost { IsReadOnly = false, ShowLayout = false };
        host.LoadDocument(document);
        return host;
    }

    private static void Drag(ProEditDocumentHost host, int fromRow, int fromColumn, int toRow, int toColumn, bool fromTextEnd = false)
    {
        var cells = host.Layout.Tables[0].Cells;
        var first = cells.Single(cell => cell.RowIndex == fromRow && cell.ColumnIndex == fromColumn).Lines[0];
        var last = cells.Single(cell => cell.RowIndex == toRow && cell.ColumnIndex == toColumn).Lines[0];
        // 模拟真实鼠标拖选，起点可以在文字末端之后的单元格空白处。
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, first.X + (fromTextEnd ? first.Width + 2f : 1f), first.Y + first.LineHeight / 2f, EditorPointerButton.Primary, EditorModifiers.None, 1));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, last.X + last.Width / 2f, last.Y + last.LineHeight / 2f, EditorPointerButton.Primary, EditorModifiers.None, 0));
    }
}


