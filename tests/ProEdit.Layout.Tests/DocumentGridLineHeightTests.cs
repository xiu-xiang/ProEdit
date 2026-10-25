using ProEdit.Documents;
using ProEdit.Layout;
using Xunit;

namespace ProEdit.Layout.Tests;

public sealed class DocumentGridLineHeightTests
{
    [Fact]
    public void LargeTextBeforeTableOccupiesEnoughGridLines()
    {
        // 标题字号大于文档网格行距时，不得把文字压进一格，挤入紧随其后的表格。
        var document = new Document();
        document.Blocks.Clear();
        document.SectionProperties.DocGrid = new DocGridSettings { Type = DocGridType.Lines, LinePitch = 20f };
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("title", new TextStyleProperties { FontSize = 32f }));
        document.Blocks.Add(paragraph);
        document.Blocks.Add(new TableBlock(new[] { new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("cell") }) }) }));
        var layout = new DocumentLayouter().Layout(document, new LayoutSettings(), new FontSizeMeasurer());
        var line = layout.Lines.First(item => !item.IsInTable);
        Assert.True(line.LineHeight >= 32f);
        // 额外行距应上下均分，文字在选区行框内垂直居中。
        Assert.Equal(32f * 0.8f + (line.LineHeight - 32f) / 2f, line.Ascent, 3);
        Assert.True(Assert.Single(layout.Tables).Bounds.Top >= line.Y + 32f);
    }

    private sealed class FontSizeMeasurer : ITextMeasurer
    {
        public TextMetrics MeasureText(string text, TextStyle style) => new(text.Length * style.FontSize / 2f, style.FontSize, style.FontSize * 0.8f, style.FontSize * 0.2f);
    }
}
