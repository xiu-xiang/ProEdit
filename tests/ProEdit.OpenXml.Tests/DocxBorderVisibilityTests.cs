using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Rendering;
using ProEdit.Rendering.Skia;
using SkiaSharp;
using Xunit;

namespace ProEdit.OpenXml.Tests;

public sealed class DocxBorderVisibilityTests
{
    [Theory]
    [InlineData("single", 0, true)]
    [InlineData("single", -1, true)]
    [InlineData("single", 8, true)]
    [InlineData("none", 0, false)]
    [InlineData("nil", 0, false)]
    public void ImportAndRoundTripPreserveExplicitBorderVisibility(string style, int size, bool visible)
    {
        // 覆盖报告中的实线零宽写法，并确保 none/nil 仍然不可见。
        using var stream = CreateTable(style, size);
        var document = new DocxImporter().Load(stream);
        var table = Assert.Single(document.Blocks.OfType<TableBlock>());
        Assert.Equal(visible, table.Properties.Borders.Top!.IsVisible);
        using var output = new MemoryStream();
        new DocxExporter().Save(document, output);
        output.Position = 0;
        var reopened = new DocxImporter().Load(output);
        Assert.Equal(visible, Assert.Single(reopened.Blocks.OfType<TableBlock>()).Properties.Borders.Top!.IsVisible);
    }

    [Fact]
    public void ZeroWidthSingleBorderRendersWithoutLayoutGuides()
    {
        using var input = CreateTable("single", 0);
        var document = new DocxImporter().Load(input);
        var layout = new DocumentLayouter().Layout(document, new LayoutSettings(), new SkiaTextMeasurer());
        var table = Assert.Single(layout.Tables);
        using var bitmap = new SKBitmap(900, 1200);
        using var canvas = new SKCanvas(bitmap);
        new SkiaDocumentRenderer().Render(canvas, document, layout, new RenderOptions { ShowLayout = false, ShowGridlines = false });
        // 检查没有文字的上边框中点附近，证明绘制的是实际边框而非布局辅助线。
        var x = (int)(table.Bounds.X + table.Bounds.Width / 2f);
        var y = (int)table.Bounds.Y;
        var foundInk = false;
        for (var dy = -1; dy <= 1; dy++)
        {
            var pixel = bitmap.GetPixel(x, y + dy);
            foundInk |= pixel.Red < 220 && pixel.Green < 220 && pixel.Blue < 220;
        }
        Assert.True(foundInk, "关闭辅助线后仍应绘制导入文档中的实线表格边框。");
    }

    private static MemoryStream CreateTable(string style, int size)
    {
        var stream = new MemoryStream();
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
        {
            var part = package.AddMainDocumentPart();
            var border = new W.TopBorder { Val = style switch { "none" => W.BorderValues.None, "nil" => W.BorderValues.Nil, _ => W.BorderValues.Single } };
            if (size >= 0) border.Size = (uint)size;
            part.Document = new W.Document(new W.Body(new W.Table(
                new W.TableProperties(new W.TableBorders(border)),
                new W.TableGrid(new W.GridColumn { Width = "3000" }),
                new W.TableRow(new W.TableCell(new W.Paragraph(new W.Run(new W.Text("边框测试"))))))));
            part.Document.Save();
        }
        stream.Position = 0;
        return stream;
    }
}
