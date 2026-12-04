using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// F14 故事 DOCX 往返：分节页眉页脚与脚注引用/内容保存重开后保持关联。
/// </summary>
public sealed class StoryRoundTripTests
{
    [Fact]
    public void SectionHeadersAndFootnotes_SurviveRoundTrip()
    {
        var document = new Document();
        document.Blocks.Clear();
        var body = new ParagraphBlock();
        body.Inlines.Add(new RunInline("Body"));
        body.Inlines.Add(new FootnoteReferenceInline(1));
        document.Blocks.Add(body);
        document.Blocks.Add(new SectionBreakBlock
        {
            BreakType = SectionBreakType.NextPage,
            SectionIndex = 1
        });
        document.Blocks.Add(new ParagraphBlock("Tail"));

        var second = new DocumentSection(
            document.SectionProperties.Clone(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter());
        document.Sections.Add(second);

        var firstHeader = document.Sections[0].Header;
        firstHeader.Blocks.Clear();
        firstHeader.Blocks.Add(new ParagraphBlock("Header A"));
        firstHeader.IsDefined = true;
        var secondHeader = document.Sections[1].Header;
        secondHeader.Blocks.Clear();
        secondHeader.Blocks.Add(new ParagraphBlock("Header B"));
        secondHeader.IsDefined = true;
        var footer = document.Sections[0].Footer;
        footer.Blocks.Clear();
        var footerParagraph = new ParagraphBlock();
        footerParagraph.Inlines.Add(new PageNumberInline());
        footer.Blocks.Add(footerParagraph);
        footer.IsDefined = true;

        var footnote = new FootnoteDefinition(1);
        footnote.Blocks.Add(new ParagraphBlock("Footnote body"));
        document.Footnotes[1] = footnote;

        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        stream.Position = 0;
        var reopened = new DocxImporter().Load(stream);

        Assert.True(reopened.Sections.Count >= 2);
        Assert.Equal("Header A", StoryText(reopened.Sections[0].Header));
        Assert.Equal("Header B", StoryText(reopened.Sections[1].Header));
        var restoredFooter = Assert.IsType<ParagraphBlock>(Assert.Single(reopened.Sections[0].Footer.Blocks));
        Assert.Contains(restoredFooter.Inlines, inline => inline is PageNumberInline);

        Assert.True(reopened.Footnotes.ContainsKey(1));
        Assert.Equal("Footnote body", StoryText(reopened.Footnotes[1].Blocks));
        var restoredBody = reopened.Blocks.OfType<ParagraphBlock>().First();
        Assert.Contains(restoredBody.Inlines, inline => inline is FootnoteReferenceInline { Id: 1 });
    }

    private static string StoryText(HeaderFooter headerFooter)
    {
        return StoryText(headerFooter.Blocks);
    }

    private static string StoryText(IReadOnlyList<Block> blocks)
    {
        return string.Concat(blocks
            .OfType<ParagraphBlock>()
            .Select(DocumentEditHelpers.GetParagraphText));
    }
}
