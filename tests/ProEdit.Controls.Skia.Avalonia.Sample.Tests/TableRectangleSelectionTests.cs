using Avalonia.Headless.XUnit;
using ProEdit.Documents;
using ProEdit.Editing;
using SkiaSharp;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

public sealed class TableRectangleSelectionTests
{
    // 直接走列头指针及 Delete 键路径，检查相邻列保留。
    [AvaloniaFact]
    public void HeaderSelectedColumnDeleteClearsOnlySelectedCells()
    {
        using var host = CreateHost();
        var layout = host.Layout.Tables[0];
        var x = layout.Bounds.Left + layout.CellSpacing + layout.ColumnWidths[0] + layout.CellSpacing + layout.ColumnWidths[1] / 2;
        var y = layout.Bounds.Top - 8 / host.Zoom;
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
        Assert.Equal(3, host.EditorSession.SelectedTableCells.Count);
        // 先建立页面缓存，删除后的首帧必须与强制完整排版后的画面一致。
        using var bitmap = new SKBitmap(1000, 1200);
        using var canvas = new SKCanvas(bitmap);
        host.Render(canvas, bitmap.Width, bitmap.Height);
        host.HandleKey(EditorKey.Delete, EditorKeyEventKind.Down, EditorModifiers.None);
        host.Render(canvas, bitmap.Width, bitmap.Height);
        var immediate = bitmap.Pixels;
        host.EditorSession.RefreshLayout();
        host.Render(canvas, bitmap.Width, bitmap.Height);
        Assert.Equal(immediate, bitmap.Pixels);
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        for (var row = 0; row < 3; row++)
        for (var col = 0; col < 3; col++)
            Assert.Equal(col == 1 ? "" : $"R{row}C{col}", DocumentEditHelpers.GetParagraphText(table.Rows[row].Cells[col].Paragraphs[0]));
    }
    // 同一选区内持续移动不应反复通知 UI 和重建高亮。
    [AvaloniaFact]
    public void MovingWithinSelectedCellDoesNotRefreshSelection()
    {
        using var host = CreateHost();
        Drag(host, 0, 1, 2, 1);
        var changed = 0;
        host.Changed += (_, _) => changed++;
        var line = host.Layout.Tables[0].Cells.Single(cell => cell.RowIndex == 2 && cell.ColumnIndex == 1).Lines[0];
        for (var i = 0; i < 100; i++)
            host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, line.X + 1 + i % 15,
                line.Y + line.LineHeight / 2, EditorPointerButton.Primary, EditorModifiers.None, 0));
        Assert.Equal(0, changed);
        // 离开原矩形后必须更新；返回起点时应恢复普通文字选区。
        var next = host.Layout.Tables[0].Cells.Single(cell => cell.RowIndex == 2 && cell.ColumnIndex == 2).Lines[0];
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, next.X + 1, next.Y + next.LineHeight / 2,
            EditorPointerButton.Primary, EditorModifiers.None, 0));
        Assert.Equal(6, host.EditorSession.SelectedTableCells.Count);
        Assert.True(changed > 0);
        var origin = host.Layout.Tables[0].Cells.Single(cell => cell.RowIndex == 0 && cell.ColumnIndex == 1).Lines[0];
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, origin.X + 1, origin.Y + origin.LineHeight / 2,
            EditorPointerButton.Primary, EditorModifiers.None, 0));
        Assert.Empty(host.EditorSession.SelectedTableCells);
    }

    // 行列头重复命中也复用选区，布局刷新后重新构建，防止缓存旧文本长度。
    [AvaloniaFact]
    public void RepeatedHeaderRangeIsSkippedButLayoutChangeRebuildsSelection()
    {
        using var host = CreateHost();
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        var range = new TableSelectionRange(table, 0, 2, 1, 1);
        var selection = (IEditorTableSelectionSession)host.EditorSession;
        selection.SelectTableRange(range);
        var changed = 0;
        host.Changed += (_, _) => changed++;
        for (var i = 0; i < 100; i++) selection.SelectTableRange(range);
        Assert.Equal(0, changed);
        table.Rows[2].Cells[1].Paragraphs[0].Text = "更新后的较长文本";
        table.Rows[2].Cells[1].Paragraphs[0].Inlines.Clear();
        host.EditorSession.RefreshLayout();
        selection.SelectTableRange(range);
        Assert.Equal("更新后的较长文本".Length, host.EditorSession.Selection.End.Offset);
    }

    // 段间空白应命中最近的段落，不能突然跳到单元格最后一段。
    [AvaloniaFact]
    public void ClickingParagraphGapChoosesNearestLine()
    {
        using var host = CreateHost();
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        var cell = table.Rows[0].Cells[0];
        cell.Paragraphs[0].Properties.SpacingAfter = 30;
        cell.Blocks.Add(new ParagraphBlock("第二段"));
        cell.Blocks.Add(new ParagraphBlock("第三段"));
        host.EditorSession.RefreshLayout();
        var first = host.Layout.Tables[0].Cells[0].Lines[0];
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, first.X + 1, first.Y + first.LineHeight + 1,
            EditorPointerButton.Primary, EditorModifiers.None, 1));
        Assert.Equal(first.ParagraphIndex, host.EditorSession.Caret.ParagraphIndex);
    }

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

    // 本机文档诊断入口，通过环境变量指定样本，不改写原始文件。
    [AvaloniaFact]
    public void LocalDocumentDeleteRefreshesImmediately()
    {
        var path = Environment.GetEnvironmentVariable("PROEDIT_DELETE_DOCUMENT");
        if (string.IsNullOrEmpty(path)) return;
        using var stream = System.IO.File.OpenRead(path);
        var document = new ProEdit.OpenXml.DocxImporter().Load(stream);
        using var host = new ProEditDocumentHost { IsReadOnly = false, ShowLayout = false };
        host.LoadDocument(document);
        using var bitmap = new SKBitmap(1400, 1800);
        using var canvas = new SKCanvas(bitmap);
        var layout = host.Layout.Tables[0];
        var x = layout.Bounds.Left + layout.CellSpacing;
        for (var i = 0; i < 2; i++) x += layout.ColumnWidths[i] + layout.CellSpacing;
        x += layout.ColumnWidths[2] / 2;
        var y = layout.Bounds.Top - 8 / host.Zoom;        // 行列头使用同一份文档，比较合并格范围与刷新耗时。
        if (Environment.GetEnvironmentVariable("PROEDIT_DELETE_AXIS") == "row")
        {
            x = layout.Bounds.Left - 8 / host.Zoom;
            y = layout.Bounds.Top + layout.CellSpacing + layout.RowHeights[0] / 2;
        }
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
        Assert.NotEmpty(host.EditorSession.SelectedTableCells);
        host.Render(canvas, bitmap.Width, bitmap.Height);
        System.Console.WriteLine($"选区={host.EditorSession.TableSelectionKind}，单元格={host.EditorSession.SelectedTableCells.Count}，独立范围={host.EditorSession.SelectionRanges.Count}");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        host.HandleKey(EditorKey.Delete, EditorKeyEventKind.Down, EditorModifiers.None);
        var deleted = watch.ElapsedMilliseconds;
        host.Render(canvas, bitmap.Width, bitmap.Height);
        var rendered = watch.ElapsedMilliseconds;
        var immediate = bitmap.Pixels;
        host.EditorSession.RefreshLayout();
        host.Render(canvas, bitmap.Width, bitmap.Height);
        Assert.Equal(immediate, bitmap.Pixels);
        System.Console.WriteLine($"删除耗时={deleted}ms，含首帧={rendered}ms");
    }
    // 小数视口在合成线程取整绘制时，不应触发额外排版或变更通知。
    [AvaloniaFact]
    public void CompositeRenderPreservesFractionalViewport()
    {
        using var host = CreateHost();
        host.SetViewport(1000.25f, 700.5f);
        var layout = host.Layout;
        var changes = 0;
        host.Changed += (_, _) => changes++;
        using var bitmap = new SKBitmap(1001, 701);
        using var canvas = new SKCanvas(bitmap);
        for (var i = 0; i < 3; i++)
        {
            host.Render(canvas, 1001, 701, updateViewport: false);
            host.SetViewport(1000.25f, 700.5f);
        }
        Assert.Same(layout, host.Layout);
        Assert.Equal(0, changes);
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
