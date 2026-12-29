using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Comparison;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class DocumentComparisonTests
{
    [Fact]
    public void Compare_InsertedParagraph_AcceptAllMatchesTarget_RejectAllMatchesSource()
    {
        var source = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Gamma"));
        var target = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Beta"), new ParagraphBlock("Gamma"));

        var accepted = Compare(source, target);
        Assert.Contains(accepted.Document.Blocks, static block => block is RevisionStartBlock start && start.Revision.Kind == RevisionKind.Insert);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, GetTexts(accepted.Document));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal(new[] { "Alpha", "Gamma" }, GetTexts(rejected.Document));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_DeletedParagraph_AcceptAllMatchesTarget_RejectAllMatchesSource()
    {
        var source = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Beta"), new ParagraphBlock("Gamma"));
        var target = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Gamma"));

        var accepted = Compare(source, target);
        Assert.Contains(accepted.Document.Blocks, static block => block is RevisionStartBlock start && start.Revision.Kind == RevisionKind.Delete);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal(new[] { "Alpha", "Gamma" }, GetTexts(accepted.Document));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, GetTexts(rejected.Document));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_TableSingleCellChange_DiffsCellInPlace()
    {
        var source = CreateDocument(CreateTable(("A", "B"), ("C", "D")));
        var target = CreateDocument(CreateTable(("A", "B"), ("C", "D changed")));

        var accepted = Compare(source, target);
        Assert.DoesNotContain(accepted.Diagnostics, static diagnostic => diagnostic.Kind == DocumentComparisonDiagnosticKind.TableReplaced);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        var acceptedTable = Assert.IsType<TableBlock>(accepted.Document.Blocks[0]);
        Assert.Equal(new[] { "A", "B", "C", "D changed" }, GetTableTexts(acceptedTable));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        var rejectedTable = Assert.IsType<TableBlock>(rejected.Document.Blocks[0]);
        Assert.Equal(new[] { "A", "B", "C", "D" }, GetTableTexts(rejectedTable));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_FormatOnlyChange_RecordsFormatRevision()
    {
        var source = CreateDocument(new ParagraphBlock("Hello"));
        var target = CreateDocument(CreateStyledParagraph("He", null, "llo", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));

        var accepted = Compare(source, target);
        Assert.Contains(accepted.Document.Revisions.Timeline, static revision => revision.Kind == RevisionKind.FormatChange);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(accepted.Document.GetParagraph(0)));
        Assert.True(IsBoldAt(accepted.Document.GetParagraph(0), 3));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(rejected.Document.GetParagraph(0)));
        Assert.False(IsBoldAt(rejected.Document.GetParagraph(0), 3));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_ParagraphFormatOnlyChange_RestoresOnReject()
    {
        var sourceParagraph = new ParagraphBlock("Aligned");
        var targetParagraph = new ParagraphBlock("Aligned");
        targetParagraph.Properties.Alignment = ParagraphAlignment.Center;
        var source = CreateDocument(sourceParagraph);
        var target = CreateDocument(targetParagraph);

        var accepted = Compare(source, target);
        Assert.Contains(accepted.Document.Revisions.Timeline, static revision => revision.Kind == RevisionKind.ParagraphChange);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal(ParagraphAlignment.Center, accepted.Document.GetParagraph(0).Properties.Alignment);
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Null(rejected.Document.GetParagraph(0).Properties.Alignment);
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_ImageReplacement_ReplacesInline()
    {
        var source = CreateDocument(CreateImageParagraph(new byte[] { 1, 2, 3 }));
        var target = CreateDocument(CreateImageParagraph(new byte[] { 4, 5, 6 }));

        var accepted = Compare(source, target);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal(new byte[] { 4, 5, 6 }, GetFirstImage(accepted.Document).Data);
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal(new byte[] { 1, 2, 3 }, GetFirstImage(rejected.Document).Data);
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_DifferentSections_AcceptAllMatchesTarget_RejectAllMatchesSource()
    {
        var source = new Document();
        source.Blocks.Clear();
        source.GetSection(0).Properties.PageWidth = 612f;
        source.GetSection(0).Properties.PageHeight = 792f;
        source.GetSection(0).Properties.MarginLeft = 72f;
        source.GetSection(0).Properties.Orientation = PageOrientation.Portrait;
        source.Blocks.Add(new ParagraphBlock("Intro"));

        var target = new Document();
        target.Blocks.Clear();
        target.GetSection(0).Properties.PageWidth = 612f;
        target.GetSection(0).Properties.PageHeight = 792f;
        target.GetSection(0).Properties.MarginLeft = 90f;
        target.GetSection(0).Properties.Orientation = PageOrientation.Portrait;
        target.Blocks.Add(new ParagraphBlock("Intro"));
        target.Blocks.Add(new SectionBreakBlock
        {
            BreakType = SectionBreakType.NextPage,
            SectionIndex = 1
        });
        var landscape = new DocumentSection();
        landscape.Properties.PageWidth = 792f;
        landscape.Properties.PageHeight = 612f;
        landscape.Properties.Orientation = PageOrientation.Landscape;
        target.Sections.Add(landscape);
        target.Blocks.Add(new ParagraphBlock("Landscape section"));

        var accepted = Compare(source, target);
        Assert.Contains(accepted.Document.Revisions.Timeline, static revision => revision.Kind == RevisionKind.SectionChange);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal(2, accepted.Document.Sections.Count);
        Assert.Equal(90f, accepted.Document.GetSection(0).Properties.MarginLeft);
        Assert.Equal(PageOrientation.Landscape, accepted.Document.GetSection(1).Properties.Orientation);
        Assert.Equal(new[] { "Intro", "Landscape section" }, GetTexts(accepted.Document));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Single(rejected.Document.Sections);
        Assert.Equal(72f, rejected.Document.GetSection(0).Properties.MarginLeft);
        Assert.Equal(PageOrientation.Portrait, rejected.Document.GetSection(0).Properties.Orientation);
        Assert.Equal(new[] { "Intro" }, GetTexts(rejected.Document));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_RemovedSection_AcceptAllMatchesTarget_RejectAllMatchesSource()
    {
        var source = new Document();
        source.Blocks.Clear();
        source.Blocks.Add(new ParagraphBlock("First"));
        source.Blocks.Add(new SectionBreakBlock { BreakType = SectionBreakType.NextPage, SectionIndex = 1 });
        source.Sections.Add(new DocumentSection());
        source.Blocks.Add(new ParagraphBlock("Second"));
        var target = CreateDocument(new ParagraphBlock("First"));

        var accepted = Compare(source, target);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Single(accepted.Document.Sections);
        Assert.Equal(new[] { "First" }, GetTexts(accepted.Document));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal(2, rejected.Document.Sections.Count);
        Assert.Equal(new[] { "First", "Second" }, GetTexts(rejected.Document));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_DuplicateParagraphs_AlignsInOrderAndKeepsSingleModifiedParagraph()
    {
        var source = CreateDocument(
            new ParagraphBlock("Repeat"),
            new ParagraphBlock("Note A"),
            new ParagraphBlock("Repeat"));
        var target = CreateDocument(
            new ParagraphBlock("Repeat"),
            new ParagraphBlock("Note B"),
            new ParagraphBlock("Repeat"));

        var accepted = Compare(source, target);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal(new[] { "Repeat", "Note B", "Repeat" }, GetTexts(accepted.Document));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal(new[] { "Repeat", "Note A", "Repeat" }, GetTexts(rejected.Document));
        AssertNoRevisionMarkers(rejected.Document);

        var inserted = Compare(
            CreateDocument(new ParagraphBlock("Dup"), new ParagraphBlock("Dup"), new ParagraphBlock("Tail")),
            CreateDocument(new ParagraphBlock("Dup"), new ParagraphBlock("Dup"), new ParagraphBlock("Dup"), new ParagraphBlock("Tail")));
        Assert.Equal(1, inserted.Statistics.InsertedBlocks);
        Assert.True(ExecuteAll(inserted.Document, accept: true));
        Assert.Equal(new[] { "Dup", "Dup", "Dup", "Tail" }, GetTexts(inserted.Document));
    }

    [Fact]
    public void Compare_DoesNotMutateInputs()
    {
        var source = CreateDocument(new ParagraphBlock("Hello"));
        var target = CreateDocument(CreateStyledParagraph("He", null, "llo", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));

        _ = Compare(source, target);

        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(source.GetParagraph(0)));
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(target.GetParagraph(0)));
        Assert.False(IsBoldAt(source.GetParagraph(0), 3));
        Assert.True(IsBoldAt(target.GetParagraph(0), 3));
        Assert.Empty(source.Revisions.Timeline);
        Assert.Empty(target.Revisions.Timeline);
    }

    [Fact]
    public void Compare_ComplexInline_ReplacedAsWholeWithDiagnostic()
    {
        var sourceShape = new ShapeInline(40f, 20f, new ShapeProperties(), textBox: null, name: "ShapeA");
        var targetShape = new ShapeInline(60f, 30f, new ShapeProperties(), textBox: null, name: "ShapeB");
        var sourceParagraph = new ParagraphBlock();
        sourceParagraph.Inlines.Add(sourceShape);
        var targetParagraph = new ParagraphBlock();
        targetParagraph.Inlines.Add(targetShape);
        var source = CreateDocument(sourceParagraph);
        var target = CreateDocument(targetParagraph);

        var accepted = Compare(source, target);
        Assert.Contains(accepted.Diagnostics, static diagnostic => diagnostic.Kind == DocumentComparisonDiagnosticKind.UnsupportedComplexInline);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        var acceptedShape = Assert.Single(accepted.Document.GetParagraph(0).Inlines.OfType<ShapeInline>());
        Assert.Equal("ShapeB", acceptedShape.Name);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        var rejectedShape = Assert.Single(rejected.Document.GetParagraph(0).Inlines.OfType<ShapeInline>());
        Assert.Equal("ShapeA", rejectedShape.Name);
    }

    [Fact]
    public void Compare_Result_ExportReimport_AcceptAllMatchesTarget()
    {
        var source = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Gamma"));
        var target = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Beta"), new ParagraphBlock("Gamma"));

        var result = Compare(source, target);
        using var stream = new MemoryStream();
        new DocxExporter().Save(result.Document, stream);
        using var input = new MemoryStream(stream.ToArray());
        var reopened = new DocxImporter().Load(input);

        Assert.True(ExecuteAll(reopened, accept: true));
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, GetTexts(reopened));
        AssertNoRevisionMarkers(reopened);
    }

    [Fact]
    public void Compare_TextInsertAndFormatChangeInSameParagraph_AcceptAndRejectAreExact()
    {
        var source = CreateDocument(new ParagraphBlock("Hello world"));
        var targetParagraph = new ParagraphBlock();
        targetParagraph.Inlines.Add(new RunInline("Hello "));
        targetParagraph.Inlines.Add(new RunInline("brave ", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
        targetParagraph.Inlines.Add(new RunInline("world", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
        var target = CreateDocument(targetParagraph);

        var accepted = Compare(source, target);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        Assert.Equal("Hello brave world", DocumentEditHelpers.GetParagraphText(accepted.Document.GetParagraph(0)));
        Assert.True(IsBoldAt(accepted.Document.GetParagraph(0), 13));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        Assert.Equal("Hello world", DocumentEditHelpers.GetParagraphText(rejected.Document.GetParagraph(0)));
        Assert.False(IsBoldAt(rejected.Document.GetParagraph(0), 7));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_TableStructureChange_FallsBackToWholeTableReplacement()
    {
        var source = CreateDocument(CreateTable(("A", "B"), ("C", "D")));
        var target = CreateDocument(CreateTable(("A", "B"), ("C", "D"), ("E", "F")));

        var accepted = Compare(source, target);
        Assert.True(ExecuteAll(accepted.Document, accept: true));
        var acceptedTable = Assert.IsType<TableBlock>(accepted.Document.Blocks[0]);
        Assert.Equal(new[] { "A", "B", "C", "D", "E", "F" }, GetTableTexts(acceptedTable));
        AssertNoRevisionMarkers(accepted.Document);

        var rejected = Compare(source, target);
        Assert.True(ExecuteAll(rejected.Document, accept: false));
        var rejectedTable = Assert.IsType<TableBlock>(rejected.Document.Blocks[0]);
        Assert.Equal(new[] { "A", "B", "C", "D" }, GetTableTexts(rejectedTable));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public void Compare_IdenticalDocuments_ProducesNoRevisions()
    {
        var source = CreateDocument(new ParagraphBlock("Same"), new ParagraphBlock("Text"));
        var target = CreateDocument(new ParagraphBlock("Same"), new ParagraphBlock("Text"));

        var result = Compare(source, target);

        Assert.Empty(result.Document.Revisions.Timeline);
        Assert.Empty(result.Diagnostics);
        AssertNoRevisionMarkers(result.Document);
        Assert.Equal(new[] { "Same", "Text" }, GetTexts(result.Document));
    }

    [Fact]
    public async Task CompareDocumentsCommand_RoutesToService_WithoutMutatingCurrentDocument()
    {
        var current = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Gamma"));
        var target = CreateDocument(new ParagraphBlock("Alpha"), new ParagraphBlock("Beta"), new ParagraphBlock("Gamma"));
        var editor = new EditorController(new EditorTestTextMeasurer(), current);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        var map = new EditorReviewCommandMap(router, editor, new EditorServices());
        map.Register();

        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Compare.CompareDocuments,
            new DocumentComparisonRequest(current, target, new DocumentComparisonOptions
            {
                Author = "Comparer",
                Timestamp = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero)
            })));

        Assert.NotNull(map.LastComparisonResult);
        Assert.Equal(new[] { "Alpha", "Gamma" }, GetTexts(current));
        Assert.Equal("Comparer", Assert.Single(map.LastComparisonResult!.Document.Revisions.Timeline).Author);
        Assert.True(ExecuteAll(map.LastComparisonResult.Document, accept: true));
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, GetTexts(map.LastComparisonResult.Document));
    }

    private static DocumentComparisonResult Compare(Document source, Document target)
    {
        return new DocumentComparisonService().Compare(
            source,
            target,
            new DocumentComparisonOptions
            {
                Author = "Comparer",
                Timestamp = new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero)
            });
    }

    private static Document CreateDocument(params Block[] blocks)
    {
        var document = new Document();
        document.Blocks.Clear();
        foreach (var block in blocks)
        {
            document.Blocks.Add(block);
        }

        return document;
    }

    private static ParagraphBlock CreateStyledParagraph(
        string firstText,
        TextStyleProperties? firstStyle,
        string secondText,
        TextStyleProperties? secondStyle)
    {
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline(firstText, firstStyle));
        paragraph.Inlines.Add(new RunInline(secondText, secondStyle));
        return paragraph;
    }

    private static ParagraphBlock CreateImageParagraph(byte[] data)
    {
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new ImageInline(data, 100f, 80f, "image/png"));
        return paragraph;
    }

    private static TableBlock CreateTable(params (string, string)[] rows)
    {
        var table = new TableBlock();
        foreach (var row in rows)
        {
            var tableRow = new TableRow();
            tableRow.Cells.Add(new TableCell(new[] { new ParagraphBlock(row.Item1) }));
            tableRow.Cells.Add(new TableCell(new[] { new ParagraphBlock(row.Item2) }));
            table.Rows.Add(tableRow);
        }

        return table;
    }

    private static bool ExecuteAll(Document document, bool accept)
    {
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        new EditorReviewCommandMap(router, editor, new EditorServices()).Register();
        var commandId = accept
            ? EditorReviewCommandIds.Changes.AcceptAll
            : EditorReviewCommandIds.Changes.RejectAll;
        return router.ExecuteAsync(commandId).GetAwaiter().GetResult();
    }

    private static string[] GetTexts(Document document)
    {
        var paragraphs = DocumentEditHelpers.BuildParagraphList(document);
        var texts = new string[paragraphs.Count];
        for (var i = 0; i < paragraphs.Count; i++)
        {
            texts[i] = DocumentEditHelpers.GetParagraphText(paragraphs[i]);
        }

        return texts;
    }

    private static string[] GetTableTexts(TableBlock table)
    {
        var texts = new List<string>();
        foreach (var row in table.Rows)
        {
            foreach (var cell in row.Cells)
            {
                foreach (var paragraph in cell.Paragraphs)
                {
                    texts.Add(DocumentEditHelpers.GetParagraphText(paragraph));
                }
            }
        }

        return texts.ToArray();
    }

    private static ImageInline GetFirstImage(Document document)
    {
        return document.GetParagraph(0).Inlines.OfType<ImageInline>().Single();
    }

    private static bool IsBoldAt(ParagraphBlock paragraph, int offset)
    {
        var position = 0;
        foreach (var run in paragraph.Inlines.OfType<RunInline>())
        {
            var end = position + run.Text.Length;
            if (offset >= position && offset < end)
            {
                return run.Style?.FontWeight == DocFontWeight.Bold;
            }

            position = end;
        }

        return false;
    }

    private static void AssertNoRevisionMarkers(Document document)
    {
        Assert.DoesNotContain(document.Blocks, static block => block is RevisionStartBlock or RevisionEndBlock);
        foreach (var paragraph in DocumentEditHelpers.BuildParagraphList(document))
        {
            Assert.DoesNotContain(paragraph.Inlines, static inline =>
                inline is RevisionStartInline or RevisionEndInline
                    or RevisionRangeStartInline or RevisionRangeEndInline);
        }
    }
}
