using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F19 收尾：表格结构命令与撤销/重做必须发布位置结果，
/// 可线性换算时给出映射，内容跨格移动或整体替换时声明失效。
/// </summary>
public sealed class TablePositionMapTests
{
    [Fact]
    public async Task InsertRowBelow_PublishesParagraphShift()
    {
        var harness = CreateHarness(CreateTable(new[] { "A" }, new[] { "B" }));
        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.InsertBelow));

        var map = Assert.Single(maps);
        Assert.Empty(invalidations);
        Assert.Equal(harness.Session.StoryId, map.StoryId);
        // 插入行落在第一行之后，边界右侧与后续段落整体后移一段。
        Assert.Equal(new TextPosition(2, 0), map.Map(harness.Session.StoryId, new TextPosition(1, 0), AnchorAffinity.Right));
        Assert.Equal(new TextPosition(3, 0), map.Map(harness.Session.StoryId, new TextPosition(2, 0), AnchorAffinity.Right));
    }

    [Fact]
    public async Task DeleteRow_PublishesParagraphCollapse()
    {
        var harness = CreateHarness(CreateTable(new[] { "A" }, new[] { "B" }, new[] { "C" }));
        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[1].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 1, 1, 0, 0));

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.Delete));

        var map = Assert.Single(maps);
        Assert.Empty(invalidations);
        Assert.Equal(new TextPosition(1, 1), map.Map(harness.Session.StoryId, new TextPosition(2, 1), AnchorAffinity.Right));
    }

    [Fact]
    public async Task DeleteRow_WithVerticalMergeRestart_InvalidatesPositions()
    {
        var harness = CreateHarness(CreateTable(new[] { "A" }, new[] { "B" }, new[] { "C" }));
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 0, 1, 0, 0));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));

        Assert.Equal(3, harness.Table.Rows.Count);
        Assert.Equal(TableCellVerticalMerge.Restart, harness.Table.Rows[0].Cells[0].VerticalMerge);
        Assert.Equal(TableCellVerticalMerge.Continue, harness.Table.Rows[1].Cells[0].VerticalMerge);

        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        // 光标单独定位到合并起始行，结构命令才会删除锚行而不是延续行。
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);
        Assert.Equal(0, harness.Session.Caret.ParagraphIndex);

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Rows.Delete));

        Assert.Empty(maps);
        Assert.Single(invalidations);
    }

    [Fact]
    public async Task InsertColumn_PublishesOneMapPerInsertedCell()
    {
        var harness = CreateHarness(CreateTable(new[] { "A", "B" }, new[] { "C", "D" }));
        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 0, 0, 0, 0));

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Columns.InsertRight));

        Assert.Empty(invalidations);
        Assert.Equal(2, maps.Count);
        // 每行新增单元格的段落位置在插入后按当前文档顺序发布。
        Assert.Equal(new TextPosition(2, 0), maps[0].Map(harness.Session.StoryId, new TextPosition(1, 0), AnchorAffinity.Right));
        Assert.Equal(new TextPosition(5, 0), maps[1].Map(harness.Session.StoryId, new TextPosition(4, 0), AnchorAffinity.Right));
    }

    [Fact]
    public async Task DeleteColumn_PublishesCollapseForRemovedCells()
    {
        var harness = CreateHarness(CreateTable(new[] { "A", "B" }, new[] { "C", "D" }));
        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[0].Cells[1]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 0, 0, 1, 1));

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Columns.Delete));

        Assert.Empty(invalidations);
        Assert.Equal(2, maps.Count);
        Assert.Equal(new TextPosition(1, 0), maps[0].Map(harness.Session.StoryId, new TextPosition(2, 0), AnchorAffinity.Right));
        Assert.Equal(new TextPosition(2, 0), maps[1].Map(harness.Session.StoryId, new TextPosition(3, 0), AnchorAffinity.Right));
    }

    [Fact]
    public async Task MergeCells_InvalidatesPositions()
    {
        var harness = CreateHarness(CreateTable(new[] { "A", "B" }));
        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 0, 0, 0, 1));

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));

        Assert.Empty(maps);
        Assert.Single(invalidations);
    }

    [Fact]
    public async Task SplitCells_InvalidatesPositions()
    {
        var harness = CreateHarness(CreateTable(new[] { "A", "B" }));
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 0, 0, 0, 1));
        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Cells));

        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);
        harness.Session.SelectTableRange(new TableSelectionRange(harness.Table, 0, 0, 0, 0));

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Merge.Split));

        Assert.Empty(maps);
        Assert.Single(invalidations);
    }

    [Fact]
    public async Task DeleteTable_InvalidatesPositions()
    {
        var harness = CreateHarness(CreateTable(new[] { "A" }));
        var maps = new List<DocumentPositionMap>();
        var invalidations = new List<DocumentStoryId>();
        Subscribe(harness.Session, maps, invalidations);
        SetCaret(harness, harness.Table.Rows[0].Cells[0]);

        Assert.True(await harness.Router.ExecuteAsync(EditorTableCommandIds.Delete.Table));

        Assert.Empty(maps);
        Assert.Single(invalidations);
    }

    [Fact]
    public async Task UndoAndRedo_InvalidatePositions()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("abcd"));
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(session);
        var invalidations = new List<DocumentStoryId>();
        ((IEditorPositionMapSource)session).PositionsInvalidated += invalidations.Add;

        history.ExecuteWithHistory(session, new InsertTextCommand("X"), () => session.InsertText("X"));
        Assert.Empty(invalidations);

        await history.UndoAsync();
        Assert.Single(invalidations);

        await history.RedoAsync();
        Assert.Equal(2, invalidations.Count);
        Assert.All(invalidations, storyId => Assert.Equal(session.StoryId, storyId));
    }

    private static void Subscribe(
        EditorController session,
        List<DocumentPositionMap> maps,
        List<DocumentStoryId> invalidations)
    {
        var source = (IEditorPositionMapSource)session;
        source.PositionsMapped += maps.Add;
        source.PositionsInvalidated += invalidations.Add;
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

    private sealed record TableHarness(
        Document Document,
        EditorController Session,
        EditorCommandHistory History,
        EditorCommandRouterAdapter Router,
        TableBlock Table);
}
