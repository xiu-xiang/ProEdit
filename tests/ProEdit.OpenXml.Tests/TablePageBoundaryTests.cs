using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Rendering;
using ProEdit.Rendering.Skia;
using SkiaSharp;
using Xunit;

namespace ProEdit.OpenXml.Tests;

public sealed class TablePageBoundaryTests
{
    [Theory]
    [InlineData(0f)]
    [InlineData(2f)]
    public void ContinuedTableDrawsTopAndBottomBorderOnEveryPage(float cellSpacing)
    {
        // 使用小页面强制跨页，直接检查续页首尾边框像素。
        var document = new Document();
        document.Blocks.Clear();
        var rows = Enumerable.Range(0, 12).Select(index => new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("row " + index) }) })).ToArray();
        var table = new TableBlock(rows);
        table.Properties.ColumnWidths.Add(120f);
        table.Properties.CellSpacing = cellSpacing;
        if (cellSpacing > 0f)
        {
            foreach (var row in rows)
            foreach (var cell in row.Cells)
            {
                cell.Properties.Borders.Top = new BorderLine { Thickness = 2f };
                cell.Properties.Borders.Bottom = new BorderLine { Thickness = 2f };
            }
        }
        table.Properties.Borders.Top = new BorderLine { Thickness = 2f };
        table.Properties.Borders.Bottom = new BorderLine { Thickness = 2f };
        document.Blocks.Add(table);
        var settings = new LayoutSettings { PageWidth = 200f, PageHeight = 120f, MarginLeft = 10f, MarginRight = 10f, MarginTop = 10f, MarginBottom = 10f };
        var layout = new DocumentLayouter().Layout(document, settings, new SkiaTextMeasurer());
        Assert.True(layout.Tables.Count > 1);
        using var bitmap = new SKBitmap((int)Math.Ceiling(layout.Pages.Max(page => page.Bounds.Right)) + 10, (int)Math.Ceiling(layout.Pages.Max(page => page.Bounds.Bottom)) + 10);
        using var canvas = new SKCanvas(bitmap);
        new SkiaDocumentRenderer().Render(canvas, document, layout, new RenderOptions { ShowLayout = false });
        foreach (var chunk in layout.Tables)
        {
            var x = (int)(chunk.Bounds.X + chunk.Bounds.Width * 0.8f);
            AssertInk(bitmap, x, (int)chunk.Cells.Min(cell => cell.Bounds.Top), "分页表格顶部");
            AssertInk(bitmap, x, (int)chunk.Cells.Max(cell => cell.Bounds.Bottom), "分页表格底部");
        }
    }

    private static void AssertInk(SKBitmap bitmap, int x, int y, string label)
    {
        var found = false;
        for (var dy = -1; dy <= 1; dy++)
        {
            var color = bitmap.GetPixel(x, y + dy);
            found |= color.Red < 180 && color.Green < 180 && color.Blue < 180;
        }
        Assert.True(found, $"{label}应有可见边框。坐标={x},{y}，画布={bitmap.Width},{bitmap.Height}");
    }
}
