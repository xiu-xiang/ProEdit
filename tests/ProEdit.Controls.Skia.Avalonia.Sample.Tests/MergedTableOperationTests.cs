using System.IO;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Rendering.Skia;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 合并范围、行列头选择和结构删除共用实际编辑会话，避免只检查菜单是否存在。
public sealed class MergedTableOperationTests
{
    [AvaloniaFact]
    public void TextMeasurementCacheTracksChangesToFontStyleAndShaping()
    {
        const string text = "AV 表格";
        using var host = new ProEditDocumentHost();
        var measurer = host.TextMeasurer;
        var style = new TextStyle { FontFamily = "Segoe UI", FontSize = 18f };
        var initial = measurer.MeasureText(text, style);
        Assert.Equal(initial, measurer.MeasureText(text.AsSpan(), style));

        // 复用同一个可变样式，避免缓存误用字号或字距设置变更前的测量结果。
        style.FontSize *= 2;
        var resized = measurer.MeasureText(text, style);
        Assert.True(resized.Height > initial.Height);
        style.HorizontalScale = 1.5f;
        Assert.True(measurer.MeasureText(text, style).Width > resized.Width);
        style.Kerning = 100f;
        var uncached = new SkiaTextMeasurer { TypefaceResolver = measurer.TypefaceResolver };
        Assert.Equal(uncached.MeasureText(text, style), measurer.MeasureText(text, style));

        // 字形引擎切换后，缓存测量应与同一字体配置下的首次测量一致。
        measurer.UseHarfBuzz = false;
        uncached.UseHarfBuzz = false;
        style.Kerning = null;
        Assert.Equal(uncached.MeasureText(text, style), measurer.MeasureText(text, style));

        // 字体解析器释放后，即使此前缓存过该文本也会报告释放错误。
        using var resolver = new SkiaDocumentFontResolver(host.Document.Fonts);
        measurer.TypefaceResolver = resolver;
        measurer.MeasureText(text, style);
        resolver.Dispose();
        Assert.Throws<ObjectDisposedException>(() => measurer.MeasureText(text, style));
    }

    // 标题与表格同页时，输入后立即检查布局，无需切换选区。
    [AvaloniaTheory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void TypingInTableAfterKeepWithNextParagraphUpdatesLayout(int row, int column)
    {
        using var host = Host();
        var document = host.Document;
        var heading = new ParagraphBlock("表格标题");
        heading.Properties.KeepWithNext = true;
        document.Blocks.Insert(0, heading);
        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        stream.Position = 0;
        host.LoadDocument(new DocxImporter().Load(stream));
        var cell = Table(host).Rows[row].Cells[column];
        Caret(host, cell);
        var paragraphIndex = host.EditorSession.Caret.ParagraphIndex;

        Assert.True(host.HandleTextInput("X".AsSpan(), EditorModifiers.None));
        Assert.StartsWith("X", cell.Paragraphs[0].Text);
        Assert.Contains(host.Layout.Tables.SelectMany(table => table.Cells).SelectMany(item => item.Lines),
            line => line.ParagraphIndex == paragraphIndex && line.Text.StartsWith("X", StringComparison.Ordinal));

        // 保存并重开后，确认输入和合并属性都保留。
        using var saved = new MemoryStream();
        new DocxExporter().Save(host.Document, saved);
        saved.Position = 0;
        var reopened = Assert.Single(new DocxImporter().Load(saved).Blocks.OfType<TableBlock>());
        var reopenedCell = reopened.Rows[row].Cells[column];
        Assert.StartsWith("X", reopenedCell.Paragraphs[0].Text);
        Assert.Equal(cell.ColumnSpan, reopenedCell.ColumnSpan);
        Assert.Equal(cell.VerticalMerge, reopenedCell.VerticalMerge);
    }

    // 选中的合并格跨多个网格时，一次插入仍只新增一行或一列。
    [AvaloniaFact]
    public async Task SelectedMergedAreaInsertsOneRowOrColumn()
    {
        foreach (var command in new[] { EditorTableCommandIds.Rows.InsertAbove, EditorTableCommandIds.Rows.InsertBelow,
                     EditorTableCommandIds.Columns.InsertLeft, EditorTableCommandIds.Columns.InsertRight })
        foreach (var vertical in new[] { false, true })
        {
            using var host = Host();
            var table = Table(host);
            ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(vertical
                ? new TableSelectionRange(table, 0, 2, 2, 2)
                : new TableSelectionRange(table, 0, 0, 0, 1));
            await host.CommandRouter.ExecuteAsync(command);
            var rowCommand = command == EditorTableCommandIds.Rows.InsertAbove || command == EditorTableCommandIds.Rows.InsertBelow;
            Assert.Equal(rowCommand ? 5 : 4, table.Rows.Count);
            Assert.Equal(rowCommand ? 3 : 4, table.Properties.ColumnWidths.Count);
            // 插入结果保存重开后保持网格数量，一次撤销恢复原始表格。
            using var stream = new MemoryStream();
            new DocxExporter().Save(host.Document, stream);
            stream.Position = 0;
            var saved = Assert.Single(new DocxImporter().Load(stream).Blocks.OfType<TableBlock>());
            Assert.Equal(table.Rows.Count, saved.Rows.Count);
            Assert.Equal(table.Properties.ColumnWidths.Count, saved.Properties.ColumnWidths.Count);
            await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
            Assert.Equal(4, Table(host).Rows.Count);
            Assert.Equal(3, Table(host).Properties.ColumnWidths.Count);
            Assert.Equal(2, Table(host).Rows[0].Cells[0].ColumnSpan);
        }
    }

    [AvaloniaFact]
    public void DragAlongColumnHeadersSelectsMultipleColumns()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        var y = layout.Bounds.Top - 8;
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, layout.Bounds.Left + 200, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, layout.Bounds.Left + 40, y, EditorPointerButton.Primary, EditorModifiers.None, 0));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, layout.Bounds.Left + 40, y, EditorPointerButton.Primary, EditorModifiers.None, 0));
        var selected = Assert.Single(host.EditorSession.TableSelections);
        Assert.Equal((0, 3, 0, 2), (selected.RowStart, selected.RowEnd, selected.ColumnStart, selected.ColumnEnd));
        Assert.Contains(Table(host).Rows[3].Cells[2], host.EditorSession.SelectedTableCells);
    }

    [AvaloniaFact]
    public async Task ParentTableSelectionContainingNestedParagraphsSurvivesUndo()
    {
        using var host = Host();
        var parent = Table(host);
        var last = parent.Rows[3].Cells[2];
        last.Blocks.Clear();
        last.Blocks.Add(new TableBlock(new[] { new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("内层") }) }) }));
        host.EditorSession.RefreshLayout();
        ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(new TableSelectionRange(parent, 0, 3, 0, 2));
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Delete.Table);
        Assert.Empty(host.Document.Blocks.OfType<TableBlock>());
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Same(Table(host), Assert.Single(host.EditorSession.TableSelections).Table);
        Assert.Contains(Table(host).Rows[0].Cells[0], host.EditorSession.SelectedTableCells);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Delete.Table);
        Assert.Empty(host.Document.Blocks.OfType<TableBlock>());
    }

    [AvaloniaFact]
    public async Task InsertRightUsesMergedGridBoundaryAndInsertsOnlyOneColumn()
    {
        using var host = Host();
        var table = Table(host);
        var merged = table.Rows[0].Cells[0];
        var right = table.Rows[0].Cells[1];
        Caret(host, merged);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Columns.InsertRight);
        Assert.Equal(4, table.Properties.ColumnWidths.Count);
        Assert.Equal(3, table.Rows[0].Cells.Count);
        Assert.Same(merged, table.Rows[0].Cells[0]);
        Assert.Same(right, table.Rows[0].Cells[2]);
        Assert.Equal(2, merged.ColumnSpan);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        table = Table(host);
        Caret(host, table.Rows[0].Cells[0]);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Columns.InsertLeft);
        Assert.Equal(1, table.Rows[0].Cells[0].ColumnSpan);
        Assert.Equal(2, table.Rows[0].Cells[1].ColumnSpan);
    }

    [AvaloniaFact]
    public async Task InsertBelowUsesWholeVerticalMergeEvenFromContinuationCell()
    {
        using var host = Host();
        var table = Table(host);
        var following = table.Rows[3];
        Caret(host, table.Rows[1].Cells[2]);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Rows.InsertBelow);
        Assert.Equal(5, table.Rows.Count);
        Assert.Same(following, table.Rows[4]);
        Assert.Equal(TableCellVerticalMerge.None, table.Rows[3].Cells[2].VerticalMerge);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        table = Table(host);
        var origin = table.Rows[0];
        Caret(host, table.Rows[2].Cells[2]);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Rows.InsertAbove);
        Assert.Equal(5, table.Rows.Count);
        Assert.Same(origin, table.Rows[1]);
    }

    [AvaloniaFact]
    public async Task ColumnHeaderIncludesHorizontalMergeAndDeletionRoundTripsAndUndoes()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        Click(host, layout.Bounds.Left + 120, layout.Bounds.Top - 8);
        var selected = Assert.Single(host.EditorSession.TableSelections);
        Assert.Equal((0, 3, 0, 1), (selected.RowStart, selected.RowEnd, selected.ColumnStart, selected.ColumnEnd));
        Assert.Contains(Table(host).Rows[0].Cells[0], host.EditorSession.SelectedTableCells);
        Assert.DoesNotContain(Table(host).Rows[0].Cells[1], host.EditorSession.SelectedTableCells);
        var count = host.EditorSession.SelectedTableCells.Count;
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, layout.Bounds.Right, layout.Bounds.Top, EditorPointerButton.Secondary, EditorModifiers.None, 1));
        Assert.Equal(count, host.EditorSession.SelectedTableCells.Count);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Columns.Delete);
        Assert.Equal(4, Table(host).Rows.Count);
        Assert.All(Table(host).Rows, row => Assert.Single(row.Cells));
        Assert.Equal(80f, host.Layout.Tables[0].Bounds.Width, 2);
        Assert.Empty(host.EditorSession.SelectedTableCells);
        using var stream = new MemoryStream();
        new DocxExporter().Save(host.Document, stream); stream.Position = 0;
        var reopened = new DocxImporter().Load(stream);
        var saved = Assert.Single(reopened.Blocks.OfType<TableBlock>());
        Assert.Equal("R3C2", DocumentEditHelpers.GetParagraphText(saved.Rows[3].Cells[0].Paragraphs[0]));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(count, host.EditorSession.SelectedTableCells.Count);
        Assert.Equal(2, Table(host).Rows[0].Cells[0].ColumnSpan);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Columns.Delete);
        Assert.All(Table(host).Rows, row => Assert.Single(row.Cells));
    }

    [AvaloniaFact]
    public async Task RowHeaderIncludesVerticalMergeAndDeletesWholeMergedRows()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        Click(host, layout.Bounds.Left - 8, layout.Bounds.Top + layout.RowHeights[0] + layout.RowHeights[1] / 2);
        var selected = Assert.Single(host.EditorSession.TableSelections);
        Assert.Equal((0, 2, 0, 2), (selected.RowStart, selected.RowEnd, selected.ColumnStart, selected.ColumnEnd));
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Rows.Delete);
        var row = Assert.Single(Table(host).Rows);
        Assert.Equal("R3C0", DocumentEditHelpers.GetParagraphText(row.Cells[0].Paragraphs[0]));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(4, Table(host).Rows.Count);
        Assert.NotEmpty(host.EditorSession.SelectedTableCells);
    }

    [AvaloniaFact]
    public async Task SelectingAllThenDeletingRowsRemovesTableAndUndoRestoresSelection()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        Click(host, layout.Bounds.Left - 8, layout.Bounds.Top - 8);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Rows.Delete);
        Assert.Empty(host.Document.Blocks.OfType<TableBlock>());
        Assert.Single(host.Document.Blocks.OfType<ParagraphBlock>());
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(4, Table(host).Rows.Count);
        Assert.NotEmpty(host.EditorSession.SelectedTableCells);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Columns.Delete);
        Assert.Empty(host.Document.Blocks.OfType<TableBlock>());
    }

    [AvaloniaFact]
    public async Task EmptySingleCellSelectionIsRestoredAndNestedTableDeleteKeepsParent()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        var cell = new TableCell(new[] { new ParagraphBlock("") });
        var inner = new TableBlock(new[] { new TableRow(new[] { cell }) });
        var outerCell = new TableCell(new[] { new ParagraphBlock("外层内容") });
        outerCell.Blocks.Add(inner);
        var outer = new TableBlock(new[] { new TableRow(new[] { outerCell }) });
        var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(outer);
        host.LoadDocument(document);
        ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(new TableSelectionRange(inner, 0, 0, 0, 0));
        Assert.Single(host.EditorSession.SelectedTableCells);
        await host.CommandRouter.ExecuteAsync(EditorTableCommandIds.Delete.Table);
        Assert.Same(outer, Table(host));
        Assert.Empty(outerCell.Blocks.OfType<TableBlock>());
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Single(host.EditorSession.SelectedTableCells);
        Assert.Single(Table(host).Rows[0].Cells[0].Blocks.OfType<TableBlock>());
    }

    [AvaloniaFact]
    public void ActualHeaderClickAtZoomAndScrollHasDeleteContextMenuAndReadOnlyIsSafe()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model, Width = 1100, Height = 1000 };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var host = editor.DocumentHost;
            using var source = Host();
            host.LoadDocument(source.Document); model.Connect(host);
            host.SetZoom(1.25f); host.SetScroll(20, 10); Dispatcher.UIThread.RunJobs();
            var layout = host.Layout.Tables[0];
            var screen = host.DocumentToScreen(layout.Bounds.Left + 120, layout.Bounds.Top - 8 / host.Zoom);
            var point = editor.TranslatePoint(new Point(screen.X, screen.Y), window)!.Value;
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEmpty(host.EditorSession.SelectedTableCells);
            editor.ContextMenu!.Open(editor); Dispatcher.UIThread.RunJobs();
            foreach (var id in new[] { EditorTableCommandIds.Rows.Delete, EditorTableCommandIds.Columns.Delete, EditorTableCommandIds.Delete.Table })
                Assert.Contains(editor.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.CommandParameter, id) && ReferenceEquals(item.Command, model.ExecuteCommand));
            editor.ContextMenu.Close();
            host.IsReadOnly = true;
            model.ExecuteCommand.Execute(EditorTableCommandIds.Delete.Table).Subscribe();
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("只读", model.Status);
            Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        }
        finally { window.Close(); }
    }

    private static ProEditDocumentHost Host()
    {
        var rows = new List<TableRow>();
        for (var row = 0; row < 4; row++) rows.Add(new TableRow(Enumerable.Range(0, 3).Select(col => new TableCell(new[] { new ParagraphBlock($"R{row}C{col}") }))));
        rows[0].Cells[0].ColumnSpan = 2; rows[0].Cells.RemoveAt(1);
        rows[0].Cells[1].VerticalMerge = TableCellVerticalMerge.Restart;
        for (var row = 1; row <= 2; row++)
        { rows[row].Cells[2].VerticalMerge = TableCellVerticalMerge.Continue; rows[row].Cells[2].Paragraphs[0].Text = ""; }
        var table = new TableBlock(rows); table.Properties.LayoutMode = TableLayoutMode.Fixed;
        table.Properties.ColumnWidths.AddRange(new[] { 80f, 80f, 80f });
        table.Properties.Width = 240; table.Properties.WidthUnit = TableWidthUnit.Dxa;
        foreach (var row in table.Rows)
        foreach (var cell in row.Cells)
        { cell.Properties.PreferredWidth = 80 * cell.ColumnSpan; cell.Properties.PreferredWidthUnit = TableWidthUnit.Dxa; }
        var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(table);
        var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); return host;
    }
    private static TableBlock Table(ProEditDocumentHost host) => Assert.Single(host.Document.Blocks.OfType<TableBlock>());
    private static void Click(ProEditDocumentHost host, float x, float y)
    {
        Assert.True(host.IsTableSelectionHandle(x, y));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, x, y, EditorPointerButton.Primary, EditorModifiers.None, 0));
    }
    private static void Caret(ProEditDocumentHost host, TableCell cell)
    {
        for (var index = 0; index < host.Document.ParagraphCount; index++)
            if (ReferenceEquals(host.Document.GetParagraphLocation(index).Cell, cell))
            { var point = new TextPosition(index, 0); host.EditorSession.SetSelection(new TextRange(point, point)); return; }
        Assert.Fail("未找到单元格。");
    }
    private sealed class Platform : ISamplePlatformService
    {
        public Task<Document?> ImportAsync() => Task.FromResult<Document?>(null);
        public Task<bool> ExportAsync(Document document) => Task.FromResult(false);
        public Task<bool> SaveAsync(Document document, bool saveAs) => Task.FromResult(false);
        public void ResetSaveTarget() { }
        public Task<string?> ReadTextAsync() => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text) => Task.CompletedTask;
    }
}
