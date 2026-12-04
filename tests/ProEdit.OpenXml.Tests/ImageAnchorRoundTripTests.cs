using System.IO.Compression;
using ProEdit.Documents;
using Xunit;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// F11 图片资源往返：相同内容共享媒体部件，浮动锚点与媒体数据保存重开后保留。
/// </summary>
public sealed class ImageAnchorRoundTripTests
{
    [Fact]
    public void IdenticalImagesShareOneMediaPart_AndFloatingAnchorRoundTrips()
    {
        var data = BuildPng(20, 10);
        var document = new Document();
        document.Blocks.Clear();

        var inlineParagraph = new ParagraphBlock();
        inlineParagraph.Inlines.Add(new ImageInline(data, 100f, 50f, "image/png"));
        inlineParagraph.Inlines.Add(new ImageInline(data, 120f, 60f, "image/png"));
        document.Blocks.Add(inlineParagraph);

        var anchorParagraph = new ParagraphBlock();
        var floatingImage = new ImageInline(data, 90f, 70f, "image/png");
        var floating = new FloatingObject(floatingImage);
        floating.Anchor.HorizontalReference = FloatingHorizontalReference.Page;
        floating.Anchor.VerticalReference = FloatingVerticalReference.Margin;
        floating.Anchor.OffsetX = 12f;
        floating.Anchor.OffsetY = 18f;
        floating.Anchor.WrapStyle = FloatingWrapStyle.Square;
        floating.Anchor.WrapSide = FloatingWrapSide.Left;
        floating.Anchor.BehindText = true;
        floating.Anchor.ZOrder = 3;
        anchorParagraph.FloatingObjects.Add(floating);
        document.Blocks.Add(anchorParagraph);

        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);

        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            var media = archive.Entries.Where(entry => entry.FullName.StartsWith("media/", StringComparison.Ordinal)).ToArray();
            Assert.Single(media);
        }

        stream.Position = 0;
        var reopened = new DocxImporter().Load(stream);

        var inlineImages = reopened.Blocks
            .OfType<ParagraphBlock>()
            .SelectMany(paragraph => paragraph.Inlines)
            .OfType<ImageInline>()
            .ToArray();
        Assert.Equal(2, inlineImages.Length);
        Assert.All(inlineImages, image => Assert.Equal(data, image.Data));
        Assert.Equal(100f, inlineImages[0].Width, 1);
        Assert.Equal(50f, inlineImages[0].Height, 1);
        Assert.Equal(120f, inlineImages[1].Width, 1);
        Assert.Equal(60f, inlineImages[1].Height, 1);

        var restoredFloating = reopened.Blocks
            .OfType<ParagraphBlock>()
            .SelectMany(paragraph => paragraph.FloatingObjects)
            .Single();
        var restoredImage = Assert.IsType<ImageInline>(restoredFloating.Content);
        Assert.Equal(data, restoredImage.Data);
        Assert.Equal(90f, restoredImage.Width, 1);
        Assert.Equal(70f, restoredImage.Height, 1);
        Assert.Equal(FloatingHorizontalReference.Page, restoredFloating.Anchor.HorizontalReference);
        Assert.Equal(FloatingVerticalReference.Margin, restoredFloating.Anchor.VerticalReference);
        Assert.Equal(12f, restoredFloating.Anchor.OffsetX, 1);
        Assert.Equal(18f, restoredFloating.Anchor.OffsetY, 1);
        Assert.Equal(FloatingWrapStyle.Square, restoredFloating.Anchor.WrapStyle);
        Assert.Equal(FloatingWrapSide.Left, restoredFloating.Anchor.WrapSide);
        Assert.True(restoredFloating.Anchor.BehindText);
    }

    [Fact]
    public void CorruptImageBytes_ArePreservedAcrossRoundTrip()
    {
        var corrupt = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01 };
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new ImageInline(corrupt, 40f, 30f, "image/png"));
        document.Blocks.Add(paragraph);

        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        stream.Position = 0;
        var reopened = new DocxImporter().Load(stream);

        var image = Assert.Single(reopened.Blocks
            .OfType<ParagraphBlock>()
            .SelectMany(item => item.Inlines)
            .OfType<ImageInline>());
        Assert.Equal(corrupt, image.Data);
    }

    private static byte[] BuildPng(int width, int height)
    {
        var data = new byte[24];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(data, 0);
        data[11] = 13;
        data[12] = (byte)'I';
        data[13] = (byte)'H';
        data[14] = (byte)'D';
        data[15] = (byte)'R';
        WriteUInt32BigEndian(data, 16, (uint)width);
        WriteUInt32BigEndian(data, 20, (uint)height);
        return data;
    }

    private static void WriteUInt32BigEndian(byte[] data, int offset, uint value)
    {
        data[offset] = (byte)(value >> 24);
        data[offset + 1] = (byte)(value >> 16);
        data[offset + 2] = (byte)(value >> 8);
        data[offset + 3] = (byte)value;
    }
}
