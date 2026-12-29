using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using OpenMcdf;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.OpenXml;
using ProEdit.Rendering;
using ProEdit.Rendering.Skia;
using SkiaSharp;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;
using WordDocument = DocumentFormat.OpenXml.Wordprocessing.Document;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// F29 验收：图表静态预览与缓存数据保留、未知图表类型只读保留；
/// OLE/嵌入对象在无关正文修改后二进制哈希不变、独立应用可识别，
/// 删除/复制时关系正确，无预览对象显示类型和尺寸且不执行载荷。
/// </summary>
public sealed class EmbeddedObjectPreservationTests
{
    private const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string OleObjectContentType = "application/vnd.openxmlformats-officedocument.oleObject";
    private const string OleObjectRelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/oleObject";
    private const string PackageRelationshipType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/package";
    private const string RelationshipNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string VmlNamespace = "urn:schemas-microsoft-com:vml";
    private const string OfficeNamespace = "urn:schemas-microsoft-com:office:office";
    private const string ChartNamespace = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string DrawingNamespace = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private static readonly byte[] PreviewPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2nXQAAAAASUVORK5CYII=");

    [Fact]
    public void Chart_WithCachedDataAndEmbeddedWorkbook_PreservesRawPartAndRelatedResourcesAfterUnrelatedEdit()
    {
        var workbookBytes = CreateWorkbookBytes();
        var (input, chartBytes, workbookRelId) = CreateChartDocx("Original", workbookBytes, unsupported: false);

        var document = new DocxImporter().Load(new MemoryStream(input));
        var chart = Assert.Single(EnumerateInlines(document).OfType<ChartInline>());
        Assert.NotNull(chart.Model);
        Assert.Equal(ChartType.Bar, chart.Model!.Type);
        Assert.True(chart.CanEditContent);
        var series = Assert.Single(chart.Model.Series);
        Assert.Equal("Sales", series.Name);
        Assert.Equal(new[] { "Q1", "Q2" }, series.Points.Select(point => point.Category).ToArray());
        Assert.Equal(new[] { 10d, 20d }, series.Points.Select(point => point.Value).ToArray());
        Assert.Equal(chartBytes, chart.PartData);
        var related = Assert.Single(chart.RelatedParts);
        Assert.Equal(workbookRelId, related.RelationshipId);
        Assert.Equal(PackageRelationshipType, related.RelationshipType);
        Assert.Equal(WorkbookContentType, related.ContentType);
        Assert.Equal(workbookBytes, related.Data);

        EditUnrelatedText(document, "Updated");
        var exported = Export(DocumentClone.Clone(document));

        using (var output = WordprocessingDocument.Open(new MemoryStream(exported), false))
        {
            var mainPart = output.MainDocumentPart!;
            Assert.Contains("Updated", mainPart.Document!.InnerText);
            var chartPart = Assert.Single(mainPart.GetPartsOfType<ChartPart>());
            var exportedChartBytes = ReadStream(chartPart.GetStream());
            Assert.Equal(chartBytes, exportedChartBytes);
            var exportedWorkbook = Assert.IsAssignableFrom<OpenXmlPart>(chartPart.GetPartById(workbookRelId));
            Assert.Equal(WorkbookContentType, exportedWorkbook.ContentType);
            var exportedWorkbookBytes = ReadStream(exportedWorkbook.GetStream());
            Assert.Equal(workbookBytes, exportedWorkbookBytes);
            // 嵌入工作簿保持为可被独立表格应用识别的 XLSX 包。
            using var workbookStream = new MemoryStream(exportedWorkbookBytes);
            using var spreadsheet = SpreadsheetDocument.Open(workbookStream, false);
            Assert.NotNull(spreadsheet.WorkbookPart?.Workbook);
        }

        var reopened = new DocxImporter().Load(new MemoryStream(exported));
        var reopenedChart = Assert.Single(EnumerateInlines(reopened).OfType<ChartInline>());
        Assert.Equal("Updated", reopened.Blocks.OfType<ParagraphBlock>().First().Text);
        Assert.Equal(chartBytes, reopenedChart.PartData);
        Assert.Equal(ChartType.Bar, reopenedChart.Model?.Type);
        Assert.Equal(new[] { 10d, 20d }, reopenedChart.Model!.Series.Single().Points.Select(point => point.Value).ToArray());
    }

    [Fact]
    public void Chart_UnsupportedType_IsPreservedReadOnlyAndShownAsPlaceholder()
    {
        var workbookBytes = CreateWorkbookBytes();
        var (input, chartBytes, _) = CreateChartDocx("Unsupported", workbookBytes, unsupported: true);

        var document = new DocxImporter().Load(new MemoryStream(input));
        var chart = Assert.Single(EnumerateInlines(document).OfType<ChartInline>());
        Assert.NotNull(chart.Model);
        Assert.Equal(ChartType.Unknown, chart.Model!.Type);
        Assert.Equal("surface3DChart", chart.Model.UnsupportedElementName);
        Assert.False(chart.CanEditContent);
        Assert.Equal(chartBytes, chart.PartData);
        Assert.Contains("surface3DChart", SkiaDocumentRenderer.GetChartPlaceholderLabel(chart));

        EditUnrelatedText(document, "Still preserved");
        var exported = Export(DocumentClone.Clone(document));
        using (var output = WordprocessingDocument.Open(new MemoryStream(exported), false))
        {
            var chartPart = Assert.Single(output.MainDocumentPart!.GetPartsOfType<ChartPart>());
            Assert.Equal(chartBytes, ReadStream(chartPart.GetStream()));
            Assert.Contains("surface3DChart", Encoding.UTF8.GetString(ReadStream(chartPart.GetStream())));
        }

        var reopened = new DocxImporter().Load(new MemoryStream(exported));
        var reopenedChart = Assert.Single(EnumerateInlines(reopened).OfType<ChartInline>());
        Assert.Equal(ChartType.Unknown, reopenedChart.Model?.Type);
        Assert.Equal("surface3DChart", reopenedChart.Model?.UnsupportedElementName);
        Assert.False(reopenedChart.CanEditContent);
        Assert.Equal(chartBytes, reopenedChart.PartData);
    }

    [Fact]
    public void OleObjects_WithAndWithoutPreview_PreserveBinaryAndPreviewAfterUnrelatedEdit()
    {
        var payloadA = CreateOlePayload("OLE-A");
        var payloadB = CreateOlePayload("OLE-B");
        var (input, previewRel, oleRelA, oleRelB, linkedRel) = CreateOleDocx(payloadA, payloadB);

        var document = new DocxImporter().Load(new MemoryStream(input));
        var objects = EnumerateInlines(document).OfType<ImageInline>()
            .Where(image => image.EmbeddedObject is not null)
            .ToList();
        Assert.Equal(3, objects.Count);

        var withPreview = objects.Single(image => image.Data.Length > 0);
        Assert.Equal(PreviewPng, withPreview.Data);
        Assert.Equal(160f, withPreview.Width, 3);
        Assert.Equal(106.667f, withPreview.Height, 3);
        Assert.Equal(oleRelA, withPreview.EmbeddedObject!.RelationshipId);
        Assert.Equal("Excel.Sheet.12", withPreview.EmbeddedObject.ProgId);
        Assert.Equal(OleObjectContentType, withPreview.EmbeddedObject.ContentType);
        Assert.Equal(payloadA, withPreview.EmbeddedObject.Data);
        Assert.False(withPreview.EmbeddedObject.IsLinked ?? false);

        var withoutPreview = objects.Single(image => image.EmbeddedObject!.ProgId == "Package");
        Assert.Empty(withoutPreview.Data);
        Assert.Equal(120f, withoutPreview.Width, 3);
        Assert.Equal(80f, withoutPreview.Height, 3);
        Assert.Equal(oleRelB, withoutPreview.EmbeddedObject!.RelationshipId);
        Assert.Equal(OleObjectContentType, withoutPreview.EmbeddedObject.ContentType);
        Assert.Equal(payloadB, withoutPreview.EmbeddedObject.Data);
        var placeholderLines = SkiaDocumentRenderer.GetPlaceholderLines(withoutPreview);
        Assert.Equal("Package", placeholderLines[0]);
        Assert.Contains("120", placeholderLines[1]);
        Assert.Contains("80", placeholderLines[1]);

        var linked = objects.Single(image => image.EmbeddedObject!.IsLinked == true);
        Assert.Empty(linked.Data);
        Assert.Null(linked.EmbeddedObject!.Data);
        Assert.Equal("Excel.Sheet.12", linked.EmbeddedObject.ProgId);
        Assert.Contains("example.invalid/report.xlsx", linked.EmbeddedObject.TargetUri ?? string.Empty);
        Assert.Contains("133.3", SkiaDocumentRenderer.GetPlaceholderLines(linked)[1]);
        Assert.Contains("66.7", SkiaDocumentRenderer.GetPlaceholderLines(linked)[1]);

        EditUnrelatedText(document, "Updated text");
        var exported = Export(DocumentClone.Clone(document));

        using (var output = WordprocessingDocument.Open(new MemoryStream(exported), false))
        {
            var mainPart = output.MainDocumentPart!;
            var documentXml = mainPart.Document!.OuterXml;
            Assert.Contains("Updated text", mainPart.Document.InnerText);
            Assert.Equal(3, CountOccurrences(documentXml, "OLEObject"));
            Assert.Equal(1, mainPart.Document.Descendants().Count(element => element.LocalName == "imagedata"));
            Assert.NotNull(mainPart.Document.Descendants().FirstOrDefault(element => element.LocalName == "OLEObject" && HasAttribute(element, "ProgID", "Excel.Sheet.12")));

            var embeddedParts = mainPart.Parts
                .Select(pair => pair.OpenXmlPart)
                .Where(part => part.ContentType == OleObjectContentType)
                .ToList();
            Assert.Equal(2, embeddedParts.Count);
            var embeddedPayloads = embeddedParts.Select(part => ReadStream(part.GetStream())).ToList();
            Assert.Contains(embeddedPayloads, bytes => bytes.SequenceEqual(payloadA));
            Assert.Contains(embeddedPayloads, bytes => bytes.SequenceEqual(payloadB));

            // 预览图保持原始 PNG 字节；无预览对象没有伪造预览。
            var imageParts = mainPart.ImageParts.Select(part => ReadStream(part.GetStream())).ToList();
            Assert.Contains(imageParts, bytes => bytes.SequenceEqual(PreviewPng));

            // 外部链接仍为外部关系，不把载荷复制进包内。
            var external = Assert.Single(mainPart.ExternalRelationships, relationship => relationship.Id == linkedRel);
            Assert.Equal(OleObjectRelationshipType, external.RelationshipType);
            Assert.Contains("example.invalid/report.xlsx", external.Uri.ToString());
            Assert.DoesNotContain(mainPart.Parts, pair => pair.RelationshipId == linkedRel);

            // 独立应用可识别的 OLE 复合文件载荷未被改写。
            var preservedPayloadA = embeddedPayloads.Single(bytes => bytes.SequenceEqual(payloadA));
            using var oleRoot = RootStorage.Open(new MemoryStream(preservedPayloadA), StorageModeFlags.LeaveOpen);
            using var workbookStream = oleRoot.OpenStream("Workbook");
            using var markerBuffer = new MemoryStream();
            workbookStream.CopyTo(markerBuffer);
            Assert.Equal("OLE-A", Encoding.UTF8.GetString(markerBuffer.ToArray()));
        }

        var reopened = new DocxImporter().Load(new MemoryStream(exported));
        var reopenedObjects = EnumerateInlines(reopened).OfType<ImageInline>()
            .Where(image => image.EmbeddedObject is not null)
            .ToList();
        Assert.Equal(3, reopenedObjects.Count);
        var reopenedWithoutPreview = reopenedObjects.Single(image => image.EmbeddedObject!.ProgId == "Package");
        Assert.Empty(reopenedWithoutPreview.Data);
        Assert.Equal(payloadB, reopenedWithoutPreview.EmbeddedObject!.Data);
        Assert.Equal("120 × 80", SkiaDocumentRenderer.GetPlaceholderLines(reopenedWithoutPreview)[1]);
    }

    [Fact]
    public void OleObject_SharedResource_DeleteOneKeepsOtherAndCopyKeepsRelationships()
    {
        var payload = CreateOlePayload("SHARED");
        var (input, _) = CreateSharedOleDocx(payload);

        var document = new DocxImporter().Load(new MemoryStream(input));
        var objects = EnumerateInlines(document).OfType<ImageInline>()
            .Where(image => image.EmbeddedObject is not null)
            .ToList();
        Assert.Equal(2, objects.Count);
        Assert.Equal(objects[0].EmbeddedObject!.RelationshipId, objects[1].EmbeddedObject!.RelationshipId);
        Assert.Equal(payload, objects[0].EmbeddedObject!.Data);
        Assert.Equal(payload, objects[1].EmbeddedObject!.Data);

        // 删除一个对象后，剩余对象仍指向包含原始二进制数据的可达部件。
        var removedParagraph = document.Blocks.OfType<ParagraphBlock>()
            .First(paragraph => paragraph.Inlines.OfType<ImageInline>().Any(image => image.EmbeddedObject is not null));
        document.Blocks.Remove(removedParagraph);

        var exportedAfterDelete = Export(DocumentClone.Clone(document));
        using (var output = WordprocessingDocument.Open(new MemoryStream(exportedAfterDelete), false))
        {
            var mainPart = output.MainDocumentPart!;
            var oleObjects = mainPart.Document!.Descendants()
                .Where(element => element.LocalName == "OLEObject")
                .ToList();
            var remaining = Assert.Single(oleObjects);
            var relId = remaining.GetAttributes().First(attribute => attribute.LocalName == "id" && attribute.NamespaceUri == RelationshipNamespace).Value;
            var part = Assert.IsAssignableFrom<OpenXmlPart>(mainPart.GetPartById(relId));
            Assert.Equal(payload, ReadStream(part.GetStream()));
            Assert.Equal(1, mainPart.Parts.Count(pair => pair.OpenXmlPart.ContentType == OleObjectContentType));
        }

        // 复制剩余对象后，两个对象均具有可解析关系与原始载荷；共享资源仍保持单个部件。
        var reopened = new DocxImporter().Load(new MemoryStream(exportedAfterDelete));
        var remainingInline = EnumerateInlines(reopened).OfType<ImageInline>()
            .Single(image => image.EmbeddedObject is not null);
        var copy = DocumentClone.CloneInline(remainingInline);
        var copyParagraph = new ParagraphBlock();
        copyParagraph.Inlines.Add(copy);
        reopened.Blocks.Add(copyParagraph);

        var exportedAfterCopy = Export(DocumentClone.Clone(reopened));
        using (var output = WordprocessingDocument.Open(new MemoryStream(exportedAfterCopy), false))
        {
            var mainPart = output.MainDocumentPart!;
            var oleObjects = mainPart.Document!.Descendants()
                .Where(element => element.LocalName == "OLEObject")
                .ToList();
            Assert.Equal(2, oleObjects.Count);
            foreach (var oleObject in oleObjects)
            {
                var relId = oleObject.GetAttributes().First(attribute => attribute.LocalName == "id" && attribute.NamespaceUri == RelationshipNamespace).Value;
                var part = mainPart.GetPartById(relId);
                Assert.NotNull(part);
                Assert.Equal(payload, ReadStream(part.GetStream()));
            }

            var embeddedParts = mainPart.Parts.Where(pair => pair.OpenXmlPart.ContentType == OleObjectContentType).ToList();
            Assert.Single(embeddedParts);
            Assert.All(mainPart.Parts.Where(pair => pair.OpenXmlPart.ContentType == OleObjectContentType),
                pair => Assert.NotNull(pair.OpenXmlPart));
        }
    }

    [Fact]
    public void OleObject_WithoutPreview_RendersPlaceholderTypeAndSizeWithoutExecutingPayload()
    {
        var payload = Encoding.UTF8.GetBytes("MZ\u0090\u0000OPAQUE-PAYLOAD");
        var image = new ImageInline(Array.Empty<byte>(), 160f, 100f, OleObjectContentType)
        {
            EmbeddedObject = new EmbeddedObjectInfo
            {
                ProgId = "Package",
                ContentType = OleObjectContentType,
                Data = payload
            }
        };
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(image);
        var document = new ProEdit.Documents.Document();
        document.Blocks.Clear();
        document.Blocks.Add(paragraph);

        var layout = new DocumentLayouter().Layout(document, new LayoutSettings(), new SkiaTextMeasurer());
        using var bitmap = new SKBitmap(900, 600);
        using var canvas = new SKCanvas(bitmap);
        new SkiaDocumentRenderer().Render(canvas, document, layout, new RenderOptions
        {
            ShowLayout = false,
            ShowGridlines = false
        });

        var foundPlaceholderInk = false;
        for (var y = 0; y < bitmap.Height && !foundPlaceholderInk; y += 2)
        {
            for (var x = 0; x < bitmap.Width; x += 2)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (pixel.Red < 235 && pixel.Green < 235 && pixel.Blue < 235)
                {
                    foundPlaceholderInk = true;
                    break;
                }
            }
        }

        Assert.True(foundPlaceholderInk, "无预览的 OLE 占位应绘制类型与尺寸文本。");
        // 不执行载荷：字节保持原样且模型中没有执行入口。
        Assert.Equal(payload, image.EmbeddedObject!.Data);
    }

    private static (byte[] Bytes, string PreviewRelId, string OleRelA, string OleRelB, string LinkedRelId)
        CreateOleDocx(byte[] payloadA, byte[] payloadB)
    {
        using var stream = new MemoryStream();
        string previewRelId;
        string oleRelA;
        string oleRelB;
        string linkedRelId;
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
        {
            var mainPart = package.AddMainDocumentPart();
            var previewPart = mainPart.AddImagePart("image/png");
            using (var previewStream = previewPart.GetStream(FileMode.Create, FileAccess.Write))
            {
                previewStream.Write(PreviewPng, 0, PreviewPng.Length);
            }

            previewRelId = mainPart.GetIdOfPart(previewPart);

            var olePartA = mainPart.AddNewPart<EmbeddedObjectPart>(OleObjectContentType);
            using (var oleStream = olePartA.GetStream(FileMode.Create, FileAccess.Write))
            {
                oleStream.Write(payloadA, 0, payloadA.Length);
            }

            oleRelA = mainPart.GetIdOfPart(olePartA);

            var olePartB = mainPart.AddNewPart<EmbeddedObjectPart>(OleObjectContentType);
            using (var oleStream = olePartB.GetStream(FileMode.Create, FileAccess.Write))
            {
                oleStream.Write(payloadB, 0, payloadB.Length);
            }

            oleRelB = mainPart.GetIdOfPart(olePartB);

            var external = mainPart.AddExternalRelationship(
                OleObjectRelationshipType,
                new Uri("https://example.invalid/report.xlsx"),
                "rIdLinkedOle");
            linkedRelId = external.Id;

            mainPart.Document = new WordDocument(
                new W.Body(
                    new W.Paragraph(new W.Run(new W.Text("Original"))),
                    new W.Paragraph(CreateOleRun("shapeA", oleRelA, previewRelId, "Excel.Sheet.12", 120, 80)),
                    new W.Paragraph(CreateOleRun("shapeB", oleRelB, null, "Package", 90, 60)),
                    new W.Paragraph(CreateOleRun("shapeLinked", linkedRelId, null, "Excel.Sheet.12", 100, 50, linked: true))));
            mainPart.Document.Save();
        }

        return (stream.ToArray(), previewRelId, oleRelA, oleRelB, linkedRelId);
    }

    private static (byte[] Bytes, string OleRelId) CreateSharedOleDocx(byte[] payload)
    {
        using var stream = new MemoryStream();
        string oleRelId;
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
        {
            var mainPart = package.AddMainDocumentPart();
            var olePart = mainPart.AddNewPart<EmbeddedObjectPart>(OleObjectContentType);
            using (var oleStream = olePart.GetStream(FileMode.Create, FileAccess.Write))
            {
                oleStream.Write(payload, 0, payload.Length);
            }

            oleRelId = mainPart.GetIdOfPart(olePart);
            mainPart.Document = new WordDocument(
                new W.Body(
                    new W.Paragraph(new W.Run(new W.Text("Shared"))),
                    new W.Paragraph(CreateOleRun("shapeFirst", oleRelId, null, "Package", 80, 60)),
                    new W.Paragraph(CreateOleRun("shapeSecond", oleRelId, null, "Package", 80, 60))));
            mainPart.Document.Save();
        }

        return (stream.ToArray(), oleRelId);
    }

    private static W.Run CreateOleRun(
        string shapeId,
        string relationshipId,
        string? previewRelId,
        string progId,
        int widthPoints,
        int heightPoints,
        bool linked = false)
    {
        var shape = new OpenXmlUnknownElement("v", "shape", VmlNamespace);
        shape.SetAttribute(new OpenXmlAttribute("id", string.Empty, shapeId));
        shape.SetAttribute(new OpenXmlAttribute("style", string.Empty, $"width:{widthPoints}pt;height:{heightPoints}pt"));
        shape.SetAttribute(new OpenXmlAttribute("type", string.Empty, "#_x0000_t75"));

        if (previewRelId is not null)
        {
            var imageData = new OpenXmlUnknownElement("v", "imagedata", VmlNamespace);
            imageData.SetAttribute(new OpenXmlAttribute("r", "id", RelationshipNamespace, previewRelId));
            imageData.SetAttribute(new OpenXmlAttribute("o", "title", OfficeNamespace, string.Empty));
            shape.AppendChild(imageData);
        }

        var oleObject = new OpenXmlUnknownElement("o", "OLEObject", OfficeNamespace);
        oleObject.SetAttribute(new OpenXmlAttribute("Type", string.Empty, linked ? "Link" : "Embed"));
        oleObject.SetAttribute(new OpenXmlAttribute("ProgID", string.Empty, progId));
        oleObject.SetAttribute(new OpenXmlAttribute("ShapeID", string.Empty, shapeId));
        oleObject.SetAttribute(new OpenXmlAttribute("r", "id", RelationshipNamespace, relationshipId));
        shape.AppendChild(oleObject);

        var objectElement = new OpenXmlUnknownElement("w", "object", WordNamespace);
        objectElement.AppendChild(shape);
        return new W.Run(objectElement);
    }

    private static (byte[] Bytes, byte[] ChartXml, string WorkbookRelId) CreateChartDocx(
        string bodyText,
        byte[] workbookBytes,
        bool unsupported)
    {
        using var stream = new MemoryStream();
        byte[] chartBytes;
        string workbookRelId;
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
        {
            var mainPart = package.AddMainDocumentPart();
            var chartPart = mainPart.AddNewPart<ChartPart>();

            var workbookPart = chartPart.AddExtendedPart(PackageRelationshipType, WorkbookContentType, "xlsx");
            using (var workbookStream = workbookPart.GetStream(FileMode.Create, FileAccess.Write))
            {
                workbookStream.Write(workbookBytes, 0, workbookBytes.Length);
            }

            workbookRelId = chartPart.GetIdOfPart(workbookPart);
            var chartXml = unsupported ? BuildUnsupportedChartXml() : BuildBarChartXml(workbookRelId);
            chartBytes = Encoding.UTF8.GetBytes(chartXml);
            using (var chartStream = chartPart.GetStream(FileMode.Create, FileAccess.Write))
            {
                chartStream.Write(chartBytes, 0, chartBytes.Length);
            }

            var chartRelId = mainPart.GetIdOfPart(chartPart);
            mainPart.Document = new WordDocument(
                new W.Body(
                    new W.Paragraph(new W.Run(new W.Text(bodyText))),
                    new W.Paragraph(new W.Run(CreateChartDrawing(chartRelId)))));
            mainPart.Document.Save();
        }

        return (stream.ToArray(), chartBytes, workbookRelId);
    }

    private static W.Drawing CreateChartDrawing(string relationshipId)
    {
        var widthEmu = 200L * 9525L;
        var heightEmu = 120L * 9525L;
        return new W.Drawing(
            new DW.Inline(
                new DW.Extent { Cx = widthEmu, Cy = heightEmu },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = 1U, Name = "Chart 1" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(new C.ChartReference { Id = relationshipId })
                    {
                        Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart"
                    }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U
            });
    }

    private static string BuildBarChartXml(string workbookRelId)
    {
        return $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <c:chartSpace xmlns:c="{{ChartNamespace}}" xmlns:a="{{DrawingNamespace}}" xmlns:r="{{RelationshipNamespace}}">
              <c:chart>
                <c:plotArea>
                  <c:barChart>
                    <c:barDir val="col"/>
                    <c:grouping val="clustered"/>
                    <c:ser>
                      <c:idx val="0"/>
                      <c:order val="0"/>
                      <c:tx><c:strRef><c:f>Sheet1!$B$1</c:f><c:strCache><c:ptCount val="1"/><c:pt idx="0"><c:v>Sales</c:v></c:pt></c:strCache></c:strRef></c:tx>
                      <c:cat><c:strRef><c:f>Sheet1!$A$2:$A$3</c:f><c:strCache><c:ptCount val="2"/><c:pt idx="0"><c:v>Q1</c:v></c:pt><c:pt idx="1"><c:v>Q2</c:v></c:pt></c:strCache></c:strRef></c:cat>
                      <c:val><c:numRef><c:f>Sheet1!$B$2:$B$3</c:f><c:numCache><c:formatCode>General</c:formatCode><c:ptCount val="2"/><c:pt idx="0"><c:v>10</c:v></c:pt><c:pt idx="1"><c:v>20</c:v></c:pt></c:numCache></c:numRef></c:val>
                    </c:ser>
                  </c:barChart>
                </c:plotArea>
              </c:chart>
              <c:externalData r:id="{{workbookRelId}}"/>
            </c:chartSpace>
            """;
    }

    private static string BuildUnsupportedChartXml()
    {
        return $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <c:chartSpace xmlns:c="{{ChartNamespace}}" xmlns:a="{{DrawingNamespace}}" xmlns:r="{{RelationshipNamespace}}">
              <c:chart>
                <c:plotArea>
                  <c:surface3DChart>
                    <c:ser>
                      <c:idx val="0"/>
                      <c:order val="0"/>
                      <c:val><c:numLit><c:ptCount val="2"/><c:pt idx="0"><c:v>1</c:v></c:pt><c:pt idx="1"><c:v>2</c:v></c:pt></c:numLit></c:val>
                    </c:ser>
                  </c:surface3DChart>
                </c:plotArea>
              </c:chart>
            </c:chartSpace>
            """;
    }

    private static byte[] CreateWorkbookBytes()
    {
        using var stream = new MemoryStream();
        using (var workbook = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook, true))
        {
            var workbookPart = workbook.AddWorkbookPart();
            workbookPart.Workbook = new S.Workbook();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new S.Worksheet(new S.SheetData(new S.Row(
                new S.Cell
                {
                    CellReference = "A1",
                    DataType = S.CellValues.InlineString,
                    InlineString = new S.InlineString(new S.Text("Q1"))
                },
                new S.Cell
                {
                    CellReference = "B1",
                    DataType = S.CellValues.InlineString,
                    InlineString = new S.InlineString(new S.Text("10"))
                })));
            workbookPart.Workbook.AppendChild(new S.Sheets(
                new S.Sheet
                {
                    Id = workbookPart.GetIdOfPart(worksheetPart),
                    SheetId = 1U,
                    Name = "Sheet1"
                }));
            workbookPart.Workbook.Save();
        }

        return stream.ToArray();
    }

    private static byte[] CreateOlePayload(string marker)
    {
        using var root = RootStorage.CreateInMemory(OpenMcdf.Version.V3, StorageModeFlags.Transacted);
        using (var workbookStream = root.CreateStream("Workbook"))
        {
            var bytes = Encoding.UTF8.GetBytes(marker);
            workbookStream.Write(bytes, 0, bytes.Length);
        }

        root.Commit();
        var baseStream = root.BaseStream;
        baseStream.Position = 0;
        using var output = new MemoryStream();
        baseStream.CopyTo(output);
        return output.ToArray();
    }

    private static void EditUnrelatedText(ProEdit.Documents.Document document, string text)
    {
        var paragraph = document.Blocks.OfType<ParagraphBlock>().First();
        paragraph.Inlines.Clear();
        paragraph.Text = text;
    }

    private static byte[] Export(ProEdit.Documents.Document document)
    {
        using var output = new MemoryStream();
        new DocxExporter().Save(document, output);
        return output.ToArray();
    }

    private static IEnumerable<Inline> EnumerateInlines(ProEdit.Documents.Document document)
    {
        foreach (var block in document.Blocks)
        {
            if (block is ParagraphBlock paragraph)
            {
                foreach (var inline in paragraph.Inlines)
                {
                    yield return inline;
                }

                foreach (var floating in paragraph.FloatingObjects)
                {
                    yield return floating.Content;
                }
            }
        }
    }

    private static byte[] ReadStream(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static bool HasAttribute(OpenXmlElement element, string localName, string value)
    {
        return element.GetAttributes().Any(attribute => attribute.LocalName == localName && attribute.Value == value);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
