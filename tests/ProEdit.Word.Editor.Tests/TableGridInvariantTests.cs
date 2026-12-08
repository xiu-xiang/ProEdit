using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F10 表格网格不变量：合并/拆分/插删行列不得产生重叠网格或丢失文本，
/// 所有操作经正式命令路由执行并可一次撤销。
/// </summary>
public sealed class TableGridInvariantTests
{
    [Fact]
    public async Task MergeCells_PreservesAllContentInRowMajorOrder()
    {
        var harness = CreateHarness(CreateTable(
            new[] { "A", "B" },
            new[] { "C", "D" }));
        var table = harness.Table;

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 1, 0, 1));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));

        Assert.Equal(2, table.Rows.Count);
        Assert.Single(table.Rows[0].Cells);
        Assert.Single(table.Rows[1].Cells);
        Assert.Equal(2, table.Rows[0].Cells[0].ColumnSpan);
        Assert.Equal(TableCellVerticalMerge.Restart, table.Rows[0].Cells[0].VerticalMerge);
        Assert.Equal(TableCellVerticalMerge.Continue, table.Rows[1].Cells[0].VerticalMerge);

        Assert.Equal(new[] { "A", string.Empty, "B", string.Empty, "C", string.Empty, "D" },
            table.Rows[0].Cells[0].Paragraphs.Select(GetText).ToArray());
        // 延续格只保留占位段落，文本已迁移到起始格，避免拆分后重复。
        Assert.Equal(string.Empty, GetCellText(table.Rows[1].Cells[0]));

        await harness.History.UndoAsync();
        var restored = GetTable(harness.Document);
        Assert.Equal(2, restored.Rows.Count);
        Assert.Equal(2, restored.Rows[0].Cells.Count);
        Assert.Equal(new[] { "A", "B" }, restored.Rows[0].Cells.Select(GetCellText).ToArray());
        Assert.Equal(new[] { "C", "D" }, restored.Rows[1].Cells.Select(GetCellText).ToArray());

        await harness.History.RedoAsync();
        var redone = GetTable(harness.Document);
        Assert.Single(redone.Rows[0].Cells);
        Assert.Equal("ABCD", GetCellText(redone.Rows[0].Cells[0]));
    }

    [Fact]
    public async Task DeleteRow_WithVerticalMergeRestart_MigratesAnchorContent()
    {
        var harness = CreateHarness(CreateTable(
            new[] { "A" },
            new[] { "B" },
            new[] { "C" }));
        var table = harness.Table;

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 2, 0, 0));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));
        Assert.Equal("ABC", GetCellText(table.Rows[0].Cells[0]));

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 0, 0, 0));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.Delete));

        var remaining = GetTable(harness.Document);
        Assert.Equal(2, remaining.Rows.Count);
        Assert.Equal(TableCellVerticalMerge.Restart, remaining.Rows[0].Cells[0].VerticalMerge);
        Assert.Equal(TableCellVerticalMerge.Continue, remaining.Rows[1].Cells[0].VerticalMerge);
        Assert.Equal("ABC", GetCellText(remaining.Rows[0].Cells[0]));
    }

    [Fact]
    public async Task SplitCells_RestoresGridAndKeepsMergedTextOnce()
    {
        var harness = CreateHarness(CreateTable(new[] { "A", "B" }));
        var table = harness.Table;

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 0, 0, 1));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));
        Assert.Single(table.Rows[0].Cells);
        Assert.Equal("AB", GetCellText(table.Rows[0].Cells[0]));

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 0, 0, 0));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Split));

        Assert.Equal(2, table.Rows[0].Cells.Count);
        Assert.All(table.Rows[0].Cells, cell => Assert.Equal(1, cell.ColumnSpan));
        Assert.Equal("AB", GetCellText(table.Rows[0].Cells[0]));
        Assert.Equal(string.Empty, GetCellText(table.Rows[0].Cells[1]));
        AssertGridHasNoOverlap(table);
    }

    [Fact]
    public async Task InsertRow_InsideVerticalMerge_CreatesContinuationRow()
    {
        var harness = CreateHarness(CreateTable(
            new[] { "A" },
            new[] { "B" }));
        var table = harness.Table;

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 1, 0, 0));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));

        SetCaret(harness, table.Rows[1].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 1, 1, 0, 0));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.InsertAbove));

        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(TableCellVerticalMerge.Restart, table.Rows[0].Cells[0].VerticalMerge);
        Assert.All(table.Rows.Skip(1), row => Assert.Equal(TableCellVerticalMerge.Continue, row.Cells[0].VerticalMerge));
        Assert.Equal("AB", GetCellText(table.Rows[0].Cells[0]));
        AssertGridHasNoOverlap(table);
    }

    [Fact]
    public async Task InsertRowAndUndo_ResolveBookmarkInItsOriginalCell()
    {
        var harness = CreateHarness(CreateTable(new[] { "AB" }, new[] { "CD" }));
        var cell = harness.Table.Rows[0].Cells[0];
        var paragraph = cell.Paragraphs[0];
        paragraph.Inlines.Add(new RunInline("A"));
        paragraph.Inlines.Add(new BookmarkStartInline(1, "CellTarget"));
        paragraph.Inlines.Add(new BookmarkEndInline(1));
        paragraph.Inlines.Add(new RunInline("B"));
        harness.Session.RefreshLayout();
        SetCaret(harness, cell);

        // 通过正式表格命令插行，书签位置随原单元格移动。
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.InsertAbove));
        Assert.True(DocumentBookmarkIndex.TryFindBodyPosition(harness.Document, "CellTarget", out var moved));
        Assert.Equal(new TextPosition(1, 1), moved);
        Assert.Same(paragraph, harness.Document.GetParagraph(moved.ParagraphIndex));

        await harness.History.UndoAsync();
        Assert.True(DocumentBookmarkIndex.TryFindBodyPosition(harness.Document, "CellTarget", out var restored));
        Assert.Equal(new TextPosition(0, 1), restored);
    }

    [Fact]
    public void HyperlinkHitTest_UsesTheClickedColumnOnASharedRow()
    {
        var table = CreateTable(new[] { "Left", "Right" });
        var paragraph = table.Rows[0].Cells[1].Paragraphs[0];
        paragraph.Inlines.Add(new RunInline("Right") { Hyperlink = new HyperlinkInfo(null, "Target", null) });
        var harness = CreateHarness(table);
        var line = harness.Session.Layout.Lines.First(item => item.ParagraphIndex == 1 && item.IsInTable);

        // 右列和左列的行高重叠，命中仍应根据横向位置选对列。
        var hit = harness.Session.FindHyperlinkAtPoint(line.X + line.Runs[0].Width / 3, line.Y + line.LineHeight / 2);
        Assert.Equal("Target", hit?.Anchor);
    }

    [Fact]
    public async Task InsertColumn_NextToMergedSpan_KeepsGridValid()
    {
        var harness = CreateHarness(CreateTable(
            new[] { "A", "B" },
            new[] { "C", "D" }));
        var table = harness.Table;

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 0, 0, 1));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));

        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 0, 0, 1));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Columns.InsertRight));

        Assert.All(table.Rows, row => Assert.Equal(3, GetRowSpan(row)));
        AssertGridHasNoOverlap(table);
    }

    [Fact]
    public async Task DeleteTable_NestedTable_RemovesInnerOnly()
    {
        var inner = CreateTable(new[] { "Inner" });
        var hostCell = new TableCell(new[] { new ParagraphBlock("Outer") });
        hostCell.Blocks.Add(inner);
        var outer = new TableBlock(new[] { new TableRow(new[] { hostCell }) });
        var harness = CreateHarness(outer);

        var innerParagraphIndex = FindParagraphIndex(harness.Document, inner.Rows[0].Cells[0]);
        var point = new TextPosition(innerParagraphIndex, 0);
        harness.Session.SetSelection(new TextRange(point, point));

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Delete.Table));

        var remaining = GetTable(harness.Document);
        Assert.Same(outer, remaining);
        Assert.DoesNotContain(inner, remaining.Rows[0].Cells[0].Blocks);
        Assert.Contains(remaining.Rows[0].Cells[0].Blocks, block => block is ParagraphBlock paragraph && GetText(paragraph) == "Outer");
    }

    [Fact]
    public async Task StructuralCommands_AreUnavailable_WhenTrackChangesEnabled()
    {
        var harness = CreateHarness(CreateTable(
            new[] { "A", "B" }));
        var table = harness.Table;
        harness.Document.TrackChangesEnabled = true;
        SetCaret(harness, table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(table, 0, 0, 0, 1));

        Assert.False(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.InsertBelow));
        Assert.False(await harness.Router.ExecuteAsync(EditorTableCommandIds.Columns.InsertRight));
        Assert.False(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));
        Assert.False(await harness.Router.ExecuteAsync(EditorTableCommandIds.Delete.Table));

        Assert.Single(table.Rows);
        Assert.Equal(2, table.Rows[0].Cells.Count);
        Assert.Equal(new[] { "A", "B" }, table.Rows[0].Cells.Select(GetCellText).ToArray());
    }

    private static TableHarness CreateHarness(TableBlock table)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(table);

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(session);
        var dispatcher = new EditorCommandDispatcher { History = history };
        var router = new EditorCommandRouterAdapter(dispatcher, session);
        new EditorTableCommandMap(router, session).Register();
        return new TableHarness(document, session, history, router, table);
    }

    private static TableBlock CreateTable(params string[][] rows)
    {
        var table = new TableBlock();
        foreach (var texts in rows)
        {
            var row = new TableRow();
            foreach (var text in texts)
            {
                row.Cells.Add(new TableCell(new[] { new ParagraphBlock(text) }));
            }

            table.Rows.Add(row);
        }

        table.Properties.ColumnWidths.Add(100f);
        if (rows.Length > 0)
        {
            for (var index = 1; index < rows[0].Length; index++)
            {
                table.Properties.ColumnWidths.Add(100f);
            }
        }

        return table;
    }

    private static void SetCaret(TableHarness harness, TableCell cell)
    {
        var paragraphIndex = FindParagraphIndex(harness.Document, cell);
        var point = new TextPosition(paragraphIndex, 0);
        harness.Session.SetSelection(new TextRange(point, point));
    }

    private static int FindParagraphIndex(Document document, TableCell cell)
    {
        for (var index = 0; index < document.ParagraphCount; index++)
        {
            if (ReferenceEquals(document.GetParagraphLocation(index).Cell, cell))
            {
                return index;
            }
        }

        throw new InvalidOperationException("单元格不在文档中。");
    }

    private static TableBlock GetTable(Document document)
    {
        return document.Blocks.OfType<TableBlock>().First();
    }

    private static string GetCellText(TableCell cell)
    {
        return string.Concat(cell.Paragraphs.Select(GetText));
    }

    private static string GetText(ParagraphBlock paragraph)
    {
        return DocumentEditHelpers.GetParagraphText(paragraph);
    }

    private static int GetRowSpan(TableRow row)
    {
        var span = Math.Max(0, row.Properties.GridBefore ?? 0);
        foreach (var cell in row.Cells)
        {
            span += Math.Max(1, cell.ColumnSpan);
        }

        return span + Math.Max(0, row.Properties.GridAfter ?? 0);
    }

    private static void AssertGridHasNoOverlap(TableBlock table)
    {
        var maxColumns = table.Rows.Max(GetRowSpan);
        foreach (var row in table.Rows)
        {
            var cursor = Math.Max(0, row.Properties.GridBefore ?? 0);
            Assert.True(cursor <= maxColumns);
            foreach (var cell in row.Cells)
            {
                var span = Math.Max(1, cell.ColumnSpan);
                Assert.True(span >= 1);
                Assert.True(cursor + span <= maxColumns);
                cursor += span;
            }

            Assert.InRange(cursor + Math.Max(0, row.Properties.GridAfter ?? 0), 1, maxColumns);
        }
    }

    private sealed record TableHarness(
        Document Document,
        EditorController Session,
        EditorCommandHistory History,
        EditorCommandRouterAdapter Router,
        TableBlock Table);
}
