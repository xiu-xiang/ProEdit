using DocumentFormat.OpenXml.Packaging;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// F17 首切片：导入资源预算、外部关系诊断与无外部加载的往返。
/// </summary>
public sealed class DocxPreservationTests
{
    [Fact]
    public void ExternalRelationship_IsDiagnosedWithoutFetching()
    {
        var document = CreateDocument("外部关系");
        var bytes = Export(document);
        using (var stream = new MemoryStream())
        {
            stream.Write(bytes);
            stream.Position = 0;
            using (var wordDocument = WordprocessingDocument.Open(stream, true))
            {
                wordDocument.MainDocumentPart!.AddExternalRelationship(
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image",
                    new Uri("https://example.invalid/secret"),
                    "rIdExternal1");
            }

            bytes = stream.ToArray();
        }

        using var importStream = new MemoryStream(bytes);
        var result = new DocxImporter().LoadWithDiagnostics(importStream);

        Assert.True(result.Succeeded);
        var diagnostic = Assert.Single(
            result.Diagnostics,
            item => item.Kind == DocxImportDiagnosticKind.ExternalRelationship);
        Assert.Equal("rIdExternal1", diagnostic.RelationshipId);
        Assert.Contains("example.invalid", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("外部关系", GetText(result.Document!));
    }

    [Fact]
    public void ResourceBudgetExceeded_ReturnsLimitResult()
    {
        var bytes = Export(CreateDocument("预算"));
        using var stream = new MemoryStream(bytes);

        var result = new DocxImporter().LoadWithDiagnostics(
            stream,
            new DocxImportOptions { MaxEntries = 1 });

        Assert.True(result.ResourceLimitExceeded);
        Assert.Null(result.Document);
        Assert.Contains(result.Diagnostics, item => item.Kind == DocxImportDiagnosticKind.ResourceLimit);
    }

    [Fact]
    public void NonSeekableStream_IsBufferedBeforeImport()
    {
        var bytes = Export(CreateDocument("非可寻址流"));
        using var inner = new MemoryStream(bytes);
        using var stream = new NonSeekableStream(inner);

        var result = new DocxImporter().LoadWithDiagnostics(stream);

        Assert.True(result.Succeeded);
        Assert.False(result.ResourceLimitExceeded);
        Assert.Equal("非可寻址流", GetText(result.Document!));
    }

    [Fact]
    public void CleanDocument_HasNoPreservationDiagnostics()
    {
        var bytes = Export(CreateDocument("干净文档"));
        using var stream = new MemoryStream(bytes);

        var result = new DocxImporter().LoadWithDiagnostics(stream);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Diagnostics);
    }

    private static Document CreateDocument(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        return document;
    }

    private static byte[] Export(Document document)
    {
        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        return stream.ToArray();
    }

    private static string GetText(Document document)
    {
        return string.Concat(document.Blocks
            .OfType<ParagraphBlock>()
            .Select(DocumentEditHelpers.GetParagraphText));
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
