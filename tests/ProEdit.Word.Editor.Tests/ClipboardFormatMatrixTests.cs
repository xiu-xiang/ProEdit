using System.IO;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 跨格式剪贴板矩阵：纯文本、RTF、HTML、DOCX 往返后的文本与字符格式一致。
/// 真实 Word/LibreOffice 互操作仍需三平台人工验收。
/// </summary>
public sealed class ClipboardFormatMatrixTests
{
    [Fact]
    public void Rtf_RoundTrip_PreservesTextAndBold()
    {
        var rtf = ClipboardRtfSerializer.ToRtf(CreateFormattedDocument());
        Assert.False(string.IsNullOrWhiteSpace(rtf));
        Assert.True(ClipboardRtfSerializer.TryParse(rtf, out var parsed));

        AssertRestoredFormatting(parsed);
    }

    [Fact]
    public void Html_RoundTrip_PreservesTextAndBold()
    {
        var html = ClipboardHtmlSerializer.ToHtml(CreateFormattedDocument());
        Assert.False(string.IsNullOrWhiteSpace(html));
        Assert.True(ClipboardHtmlSerializer.TryParse(html, out var parsed));

        AssertRestoredFormatting(parsed);
    }

    [Fact]
    public void Docx_RoundTrip_PreservesTextAndBold()
    {
        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            new DocxExporter().Save(CreateFormattedDocument(), stream);
            bytes = stream.ToArray();
        }

        var parsed = new DocxImporter().Load(new MemoryStream(bytes));
        AssertRestoredFormatting(parsed);
    }

    [Fact]
    public void PlainText_Fallback_ProducesTextContent()
    {
        var document = ClipboardPlainTextSerializer.ToDocument("纯文本回退");
        var content = ClipboardDocumentConverter.FromDocument(document);
        Assert.NotEqual(ClipboardContentKind.None, content.Kind);

        var restored = ClipboardDocumentConverter.ToDocument(content);
        Assert.Contains("纯文本回退", DocumentEditHelpers.GetParagraphText(restored.GetParagraph(0)));
    }

    [Fact]
    public void CorruptRtfAndHtml_DoNotThrow()
    {
        // 解析失败应返回 false 或空结果，但绝不能抛出。
        _ = ClipboardRtfSerializer.TryParse("{\\rtf", out _);
        _ = ClipboardHtmlSerializer.TryParse("<html><body>", out _);
    }

    private static void AssertRestoredFormatting(Document document)
    {
        var paragraph = document.GetParagraph(0);
        Assert.Contains("粗体", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Equal(DocFontWeight.Bold, StyleAt(paragraph, 0)?.FontWeight);
    }

    private static Document CreateFormattedDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("粗体文本", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
        paragraph.Inlines.Add(new RunInline("普通文本"));
        document.Blocks.Add(paragraph);
        return document;
    }

    private static TextStyleProperties? StyleAt(ParagraphBlock paragraph, int offset)
    {
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            if (inline is RunInline run && offset >= position && offset < position + length)
            {
                return run.Style;
            }

            position += length;
        }

        return null;
    }
}
