using System.IO;
using System.Linq;
using DocumentFormat.OpenXml.Packaging;
using ProEdit.Documents;
using ProEdit.OpenXml;
using Xunit;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// 段落级列表编号往返：多级编号、项目符号与共享编号实例。
/// </summary>
public sealed class ListNumberingRoundTripTests
{
    [Fact]
    public void RoundTrip_PreservesParagraphListNumbering()
    {
        var document = new Document();
        document.Blocks.Clear();
        var numbered1 = new ParagraphBlock(
            "一级编号",
            new ListInfo(ListKind.Numbered, 0, 1) { NumberFormat = ListNumberFormat.Decimal });
        var numbered2 = new ParagraphBlock(
            "二级编号",
            new ListInfo(ListKind.Numbered, 1, 1) { NumberFormat = ListNumberFormat.Decimal });
        var bullet = new ParagraphBlock("项目符号", new ListInfo(ListKind.Bullet, 0, 2));
        document.Blocks.Add(numbered1);
        document.Blocks.Add(numbered2);
        document.Blocks.Add(bullet);

        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            new DocxExporter().Save(document, stream);
            bytes = stream.ToArray();
        }

        using (var package = WordprocessingDocument.Open(new MemoryStream(bytes), false))
        {
            var numbering = package.MainDocumentPart?.NumberingDefinitionsPart?.Numbering;
            Assert.NotNull(numbering);
            Assert.NotEmpty(numbering!.Elements());
        }

        var imported = new DocxImporter().Load(new MemoryStream(bytes));
        var first = imported.GetParagraph(0).ListInfo;
        var second = imported.GetParagraph(1).ListInfo;
        var third = imported.GetParagraph(2).ListInfo;

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.Equal(ListKind.Numbered, first!.Kind);
        Assert.Equal(0, first.Level);
        Assert.Equal(ListKind.Numbered, second!.Kind);
        Assert.Equal(1, second.Level);
        Assert.Equal(first.ListId, second.ListId);
        Assert.Equal(ListKind.Bullet, third!.Kind);
    }
}
