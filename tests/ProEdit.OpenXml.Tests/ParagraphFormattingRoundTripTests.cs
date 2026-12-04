using System.IO;
using ProEdit.Documents;
using ProEdit.OpenXml;
using Xunit;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// 中文段落排版往返：固定行距、首行缩进、悬挂缩进、段前后距与对齐。
/// </summary>
public sealed class ParagraphFormattingRoundTripTests
{
    [Fact]
    public void RoundTrip_PreservesChineseParagraphFormatting()
    {
        var document = new Document();
        document.Blocks.Clear();

        var first = new ParagraphBlock("中文段落行距与首行缩进");
        first.Properties.Alignment = ParagraphAlignment.Center;
        first.Properties.SpacingBefore = 12f;
        first.Properties.SpacingAfter = 6f;
        first.Properties.LineSpacing = 360;
        first.Properties.LineSpacingRule = DocLineSpacingRule.Exactly;
        first.Properties.IndentLeft = 24f;
        first.Properties.FirstLineIndent = 21f;

        var second = new ParagraphBlock("悬挂缩进与最小行距");
        second.Properties.Alignment = ParagraphAlignment.Justify;
        second.Properties.SpacingBefore = 3f;
        second.Properties.SpacingAfter = 9f;
        second.Properties.LineSpacing = 240;
        second.Properties.LineSpacingRule = DocLineSpacingRule.AtLeast;
        second.Properties.IndentLeft = 18f;
        second.Properties.FirstLineIndent = -12f;

        document.Blocks.Add(first);
        document.Blocks.Add(second);

        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            new DocxExporter().Save(document, stream);
            bytes = stream.ToArray();
        }

        var imported = new DocxImporter().Load(new MemoryStream(bytes));
        var importedFirst = imported.GetParagraph(0).Properties;
        var importedSecond = imported.GetParagraph(1).Properties;

        Assert.Equal(ParagraphAlignment.Center, importedFirst.Alignment);
        Assert.Equal(360, importedFirst.LineSpacing);
        Assert.Equal(DocLineSpacingRule.Exactly, importedFirst.LineSpacingRule);
        AssertClose(12f, importedFirst.SpacingBefore);
        AssertClose(6f, importedFirst.SpacingAfter);
        AssertClose(24f, importedFirst.IndentLeft);
        AssertClose(21f, importedFirst.FirstLineIndent);

        Assert.Equal(ParagraphAlignment.Justify, importedSecond.Alignment);
        Assert.Equal(240, importedSecond.LineSpacing);
        Assert.Equal(DocLineSpacingRule.AtLeast, importedSecond.LineSpacingRule);
        AssertClose(3f, importedSecond.SpacingBefore);
        AssertClose(9f, importedSecond.SpacingAfter);
        AssertClose(18f, importedSecond.IndentLeft);
        AssertClose(-12f, importedSecond.FirstLineIndent);
    }

    private static void AssertClose(float expected, float? actual)
    {
        Assert.NotNull(actual);
        // 导出按 twips 取整，1 twip ≈ 0.067 DIP。
        Assert.InRange(actual!.Value, expected - 0.1f, expected + 0.1f);
    }
}
