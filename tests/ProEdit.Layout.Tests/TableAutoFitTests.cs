using ProEdit.Documents;
using ProEdit.Layout;
using Xunit;

namespace ProEdit.Layout.Tests;

public sealed class TableAutoFitTests
{
    [Fact]
    public void AutoFitTable_WithOversizedPreferredCells_FitsAvailableWidth()
    {
        // 对应报告中的自动表格：单元格首选宽度总和大于页面宽度。
        var document = new Document();
        document.Blocks.Clear();
        var cells = new[] { new TableCell(new[] { new ParagraphBlock("left") }), new TableCell(new[] { new ParagraphBlock("right") }) };
        foreach (var cell in cells)
        {
            cell.Properties.PreferredWidth = 300f;
            cell.Properties.PreferredWidthUnit = TableWidthUnit.Dxa;
        }
        document.Blocks.Add(new TableBlock(new[] { new TableRow(cells) }));
        var settings = new LayoutSettings { UsePagination = false, ViewportWidth = 200f, MarginLeft = 0, MarginRight = 0 };
        var layout = new DocumentLayouter().Layout(document, settings, new TestTextMeasurer());
        Assert.True(Assert.Single(layout.Tables).Bounds.Width <= 200.01f);
    }

    [Fact]
    public void VerticalMergeContinuation_PreservesDocumentParagraphIndices()
    {
        // 合并延续格虽然不显示文本，其段落仍占据文档中的索引。
        var document = new Document();
        document.Blocks.Clear();
        var origin = new TableCell(new[] { new ParagraphBlock("merged") }) { VerticalMerge = TableCellVerticalMerge.Restart };
        var continuation = new TableCell(new[] { new ParagraphBlock() }) { VerticalMerge = TableCellVerticalMerge.Continue };
        var target = new ParagraphBlock("target");
        document.Blocks.Add(new TableBlock(new[]
        {
            new TableRow(new[] { origin, new TableCell(new[] { new ParagraphBlock("first") }) }),
            new TableRow(new[] { continuation, new TableCell(new[] { target }) })
        }));
        document.Blocks.Add(new ParagraphBlock("after table"));
        var layout = new DocumentLayouter().Layout(document, new LayoutSettings(), new TestTextMeasurer());
        foreach (var line in layout.Lines)
            Assert.Equal(document.GetParagraph(line.ParagraphIndex).Text, line.Text);
    }

    [Fact]
    public void AutoFitTable_UsesMaxWordWidthPerColumn()
    {
        var document = new Document();
        document.Blocks.Clear();

        var cellA = new TableCell(new[] { new ParagraphBlock("tiny") });
        var cellB = new TableCell(new[] { new ParagraphBlock("elephant") });
        var row = new TableRow(new[] { cellA, cellB });
        document.Blocks.Add(new TableBlock(new[] { row }));

        var settings = new LayoutSettings
        {
            UsePagination = false,
            ViewportWidth = 200f,
            ViewportHeight = 200f,
            MarginLeft = 0f,
            MarginRight = 0f,
            MarginTop = 0f,
            MarginBottom = 0f,
            TableCellPadding = 0f
        };

        var layout = new DocumentLayouter().Layout(document, settings, new TestTextMeasurer());
        var table = Assert.Single(layout.Tables);

        Assert.Equal(2, table.ColumnWidths.Count);
        Assert.Equal((float)"tiny".Length, table.ColumnWidths[0], 3);
        Assert.Equal((float)"elephant".Length, table.ColumnWidths[1], 3);
    }
}
