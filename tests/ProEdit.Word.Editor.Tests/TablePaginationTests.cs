using ProEdit.Documents;
using ProEdit.Layout;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F10 表格分页：重复表头是视觉重复且不写回正文，跨页行片段映射回同一源单元格。
/// </summary>
public sealed class TablePaginationTests
{
    [Fact]
    public void RepeatedHeaderRows_AppearOnEveryPage_WithoutWritingBackToModel()
    {
        var document = new Document();
        document.Blocks.Clear();
        var rows = new List<TableRow>();
        var header = new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("Header") }) });
        header.Properties.RepeatOnEachPage = true;
        header.Properties.Height = 20f;
        header.Properties.HeightRule = TableRowHeightRule.Exact;
        rows.Add(header);
        for (var index = 0; index < 11; index++)
        {
            var row = new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("row " + index) }) });
            row.Properties.Height = 20f;
            row.Properties.HeightRule = TableRowHeightRule.Exact;
            rows.Add(row);
        }

        var table = new TableBlock(rows);
        table.Properties.ColumnWidths.Add(120f);
        document.Blocks.Add(table);

        var layout = Layout(document);
        Assert.True(layout.Tables.Count > 1);
        Assert.True(layout.Tables[0].ContinuesOnNext);
        for (var index = 1; index < layout.Tables.Count; index++)
        {
            var chunk = layout.Tables[index];
            Assert.True(chunk.ContinuesFromPrevious);
            Assert.Contains(chunk.Cells, cell => cell.RowIndex == 0);
        }

        // 重复表头只存在于布局片段，正文行数保持不变。
        Assert.Equal(12, table.Rows.Count);
        var repeatedHeaderCells = layout.Tables
            .Skip(1)
            .SelectMany(chunk => chunk.Cells)
            .Where(cell => cell.RowIndex == 0)
            .ToArray();
        Assert.NotEmpty(repeatedHeaderCells);
        Assert.All(repeatedHeaderCells, cell => Assert.Same(header.Cells[0], cell.SourceCell));
    }

    [Fact]
    public void RowSplitAcrossPages_UsesSameSourceCellPerFragment()
    {
        var document = new Document();
        document.Blocks.Clear();
        var cell = new TableCell();
        for (var index = 0; index < 300; index++)
        {
            cell.Paragraphs.Add(new ParagraphBlock("line " + index));
        }

        var table = new TableBlock(new[] { new TableRow(new[] { cell }) });
        table.Properties.ColumnWidths.Add(120f);
        document.Blocks.Add(table);

        var layout = Layout(document);
        Assert.True(layout.Tables.Count > 1);

        var fragments = layout.Tables
            .SelectMany(chunk => chunk.Cells)
            .Where(item => item.RowIndex == 0 && ReferenceEquals(item.SourceCell, cell))
            .ToArray();
        Assert.True(fragments.Length >= 2);
        Assert.True(layout.Tables[0].ContinuesOnNext);

        // 每个段落只出现在一个片段中，分页不复制模型内容。
        var paragraphIndexes = fragments
            .SelectMany(fragment => fragment.Lines)
            .Select(line => line.ParagraphIndex)
            .Distinct()
            .OrderBy(index => index)
            .ToArray();
        Assert.Equal(Enumerable.Range(0, 300).ToArray(), paragraphIndexes);
        Assert.Equal(300, cell.Paragraphs.Count);
    }

    private static DocumentLayout Layout(Document document)
    {
        var settings = new LayoutSettings
        {
            PageWidth = 220f,
            PageHeight = 140f,
            MarginLeft = 10f,
            MarginRight = 10f,
            MarginTop = 10f,
            MarginBottom = 10f
        };
        return new DocumentLayouter().Layout(document, settings, new EditorTestTextMeasurer());
    }
}
