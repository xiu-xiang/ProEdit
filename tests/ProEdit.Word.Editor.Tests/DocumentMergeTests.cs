using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Comparison;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class DocumentMergeTests
{
    [Fact]
    public void Merge_RequiresBaselineConfirmationOrMatchingFingerprint()
    {
        var baseline = CreateDocument(new ParagraphBlock("Base"));
        var local = CreateDocument(new ParagraphBlock("Base local"));
        var remote = CreateDocument(new ParagraphBlock("Base remote"));

        var unconfirmed = new DocumentMergeService().Merge(new DocumentMergeRequest(baseline, local, remote));
        Assert.False(unconfirmed.Succeeded);
        Assert.Null(unconfirmed.MergedDocument);
        Assert.Contains(unconfirmed.Diagnostics, static diagnostic => diagnostic.Kind == DocumentMergeDiagnosticKind.BaselineNotConfirmed);
        Assert.NotEmpty(unconfirmed.BaselineFingerprint);

        var mismatch = new DocumentMergeService().Merge(new DocumentMergeRequest(
            baseline,
            local,
            remote,
            expectedBaselineFingerprint: "0000"));
        Assert.False(mismatch.Succeeded);
        Assert.Contains(mismatch.Diagnostics, static diagnostic => diagnostic.Kind == DocumentMergeDiagnosticKind.BaselineFingerprintMismatch);

        var fingerprint = DocumentMergeService.ComputeBaselineFingerprint(baseline);
        var confirmed = new DocumentMergeService().Merge(new DocumentMergeRequest(
            baseline,
            local,
            remote,
            expectedBaselineFingerprint: fingerprint,
            conflictResolver: static _ => DocumentMergeResolutionKind.Local));
        Assert.True(confirmed.Succeeded);
        Assert.Equal(new[] { "Base local" }, GetTexts(confirmed.MergedDocument!));

        var manuallyConfirmed = new DocumentMergeService().Merge(new DocumentMergeRequest(
            baseline,
            local,
            remote,
            baselineConfirmed: true,
            conflictResolver: static _ => DocumentMergeResolutionKind.Remote));
        Assert.True(manuallyConfirmed.Succeeded);
        Assert.Equal(new[] { "Base remote" }, GetTexts(manuallyConfirmed.MergedDocument!));
    }

    [Fact]
    public void Merge_DisjointParagraphChanges_AppliesBothSidesWithoutConflict()
    {
        var baseline = CreateDocument(
            new ParagraphBlock("Title"),
            new ParagraphBlock("Body A"),
            new ParagraphBlock("Body B"),
            new ParagraphBlock("Footer"));
        var local = CreateDocument(
            new ParagraphBlock("Title"),
            new ParagraphBlock("Body A local"),
            new ParagraphBlock("Body B"),
            new ParagraphBlock("Footer"));
        var remote = CreateDocument(
            new ParagraphBlock("Title"),
            new ParagraphBlock("Body A"),
            new ParagraphBlock("Body B remote"),
            new ParagraphBlock("Footer"));

        var result = Merge(baseline, local, remote);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Conflicts);
        Assert.Equal(new[] { "Title", "Body A local", "Body B remote", "Footer" }, GetTexts(result.MergedDocument!));
        Assert.Equal(new[] { "Title", "Body A", "Body B", "Footer" }, GetTexts(baseline));
    }

    [Fact]
    public void Merge_DisjointEditsInSameParagraph_AreCombined()
    {
        var baseline = CreateDocument(new ParagraphBlock("Hello world from baseline"));
        var local = CreateDocument(new ParagraphBlock("Hi world from baseline"));
        var remote = CreateDocument(new ParagraphBlock("Hello world from remote"));

        var result = Merge(baseline, local, remote);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Conflicts);
        Assert.Equal(new[] { "Hi world from remote" }, GetTexts(result.MergedDocument!));
    }

    [Fact]
    public void Merge_OverlappingParagraphTextConflict_RequiresResolution()
    {
        var baseline = CreateDocument(new ParagraphBlock("alpha beta gamma"));
        var local = CreateDocument(new ParagraphBlock("alpha BETA gamma"));
        var remote = CreateDocument(new ParagraphBlock("alpha GAMMA gamma"));

        var unresolved = Merge(baseline, local, remote);
        Assert.False(unresolved.Succeeded);
        Assert.Null(unresolved.MergedDocument);
        Assert.True(unresolved.HasUnresolvedConflicts);
        var conflict = Assert.Single(unresolved.Conflicts);
        Assert.Equal(DocumentMergeConflictKind.ParagraphText, conflict.Kind);
        Assert.Equal(DocumentMergeResolutionKind.Unresolved, conflict.Resolution);
        Assert.Equal("BETA", conflict.LocalText);
        Assert.Equal("GAMMA", conflict.RemoteText);

        var localChoice = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Local);
        Assert.True(localChoice.Succeeded);
        Assert.Equal(new[] { "alpha BETA gamma" }, GetTexts(localChoice.MergedDocument!));
        Assert.Equal(DocumentMergeResolutionKind.Local, Assert.Single(localChoice.Conflicts).Resolution);

        var remoteChoice = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Remote);
        Assert.True(remoteChoice.Succeeded);
        Assert.Equal(new[] { "alpha GAMMA gamma" }, GetTexts(remoteChoice.MergedDocument!));

        var keepBoth = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.KeepBoth);
        Assert.True(keepBoth.Succeeded);
        Assert.Equal(new[] { "alpha BETA GAMMA gamma" }, GetTexts(keepBoth.MergedDocument!));
    }

    [Fact]
    public void Merge_DeleteVersusModify_IsConflictAndRespectsChoice()
    {
        var baseline = CreateDocument(
            new ParagraphBlock("A"),
            new ParagraphBlock("B"),
            new ParagraphBlock("C"));
        var local = CreateDocument(
            new ParagraphBlock("A"),
            new ParagraphBlock("C"));
        var remote = CreateDocument(
            new ParagraphBlock("A"),
            new ParagraphBlock("B changed"),
            new ParagraphBlock("C"));

        var unresolved = Merge(baseline, local, remote);
        Assert.False(unresolved.Succeeded);
        var conflict = Assert.Single(unresolved.Conflicts);
        Assert.Equal(DocumentMergeConflictKind.DeleteModify, conflict.Kind);
        Assert.Equal("(deleted)", conflict.LocalText);
        Assert.Equal("B changed", conflict.RemoteText);

        var keepDeleted = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Local);
        Assert.True(keepDeleted.Succeeded);
        Assert.Equal(new[] { "A", "C" }, GetTexts(keepDeleted.MergedDocument!));

        var keepModified = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Remote);
        Assert.True(keepModified.Succeeded);
        Assert.Equal(new[] { "A", "B changed", "C" }, GetTexts(keepModified.MergedDocument!));
    }

    [Fact]
    public void Merge_DeleteTextVersusRemoteModification_IsConflict()
    {
        var baseline = CreateDocument(new ParagraphBlock("foo bar"));
        var local = CreateDocument(new ParagraphBlock("bar"));
        var remote = CreateDocument(new ParagraphBlock("foo! bar"));

        var unresolved = Merge(baseline, local, remote);
        Assert.False(unresolved.Succeeded);
        Assert.Contains(unresolved.Conflicts, static conflict => conflict.Kind == DocumentMergeConflictKind.DeleteModify);

        var localChoice = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Local);
        Assert.True(localChoice.Succeeded);
        Assert.Equal(new[] { "bar" }, GetTexts(localChoice.MergedDocument!));

        var remoteChoice = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Remote);
        Assert.True(remoteChoice.Succeeded);
        Assert.Equal(new[] { "foo! bar" }, GetTexts(remoteChoice.MergedDocument!));
    }

    [Fact]
    public void Merge_BothInsertDifferentBlocksAtSamePosition_IsConflict()
    {
        var baseline = CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("C"));
        var local = CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("L"), new ParagraphBlock("C"));
        var remote = CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("R"), new ParagraphBlock("C"));

        var unresolved = Merge(baseline, local, remote);
        Assert.False(unresolved.Succeeded);
        var conflict = Assert.Single(unresolved.Conflicts);
        Assert.Equal(DocumentMergeConflictKind.InsertedBlocks, conflict.Kind);

        Assert.Equal(new[] { "A", "L", "C" }, GetTexts(Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Local).MergedDocument!));
        Assert.Equal(new[] { "A", "R", "C" }, GetTexts(Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Remote).MergedDocument!));
        Assert.Equal(new[] { "A", "L", "R", "C" }, GetTexts(Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.KeepBoth).MergedDocument!));

        var identicalRemote = CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("L"), new ParagraphBlock("C"));
        var identical = Merge(baseline, local, identicalRemote);
        Assert.True(identical.Succeeded);
        Assert.Empty(identical.Conflicts);
        Assert.Equal(new[] { "A", "L", "C" }, GetTexts(identical.MergedDocument!));
    }

    [Fact]
    public void Merge_TableDisjointCells_AreCombinedAndSameCellConflictIsResolved()
    {
        var baseline = CreateDocument(CreateTable(("A", "B"), ("C", "D")));
        var local = CreateDocument(CreateTable(("A1", "B"), ("C", "D")));
        var remote = CreateDocument(CreateTable(("A", "B"), ("C", "D1")));

        var combined = Merge(baseline, local, remote);
        Assert.True(combined.Succeeded);
        Assert.Empty(combined.Conflicts);
        var table = Assert.IsType<TableBlock>(combined.MergedDocument!.Blocks[0]);
        Assert.Equal(new[] { "A1", "B", "C", "D1" }, GetTableTexts(table));

        var conflictingLocal = CreateDocument(CreateTable(("A", "B"), ("C", "D local")));
        var conflictingRemote = CreateDocument(CreateTable(("A", "B"), ("C", "D remote")));
        var unresolved = Merge(baseline, conflictingLocal, conflictingRemote);
        Assert.False(unresolved.Succeeded);
        Assert.Contains(unresolved.Conflicts, static conflict => conflict.Kind == DocumentMergeConflictKind.ParagraphText);

        var remoteChoice = Merge(baseline, conflictingLocal, conflictingRemote, static _ => DocumentMergeResolutionKind.Remote);
        Assert.True(remoteChoice.Succeeded);
        var resolvedTable = Assert.IsType<TableBlock>(remoteChoice.MergedDocument!.Blocks[0]);
        Assert.Equal(new[] { "A", "B", "C", "D remote" }, GetTableTexts(resolvedTable));
    }

    [Fact]
    public void Merge_FormattingConflict_RespectsChoice()
    {
        var baseline = CreateDocument(new ParagraphBlock("Hello"));
        var local = CreateDocument(CreateStyledParagraph("Hello", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
        var remote = CreateDocument(CreateStyledParagraph("Hello", new TextStyleProperties { FontStyle = DocFontStyle.Italic }));

        var unresolved = Merge(baseline, local, remote);
        Assert.False(unresolved.Succeeded);
        var conflict = Assert.Single(unresolved.Conflicts);
        Assert.Equal(DocumentMergeConflictKind.ParagraphFormatting, conflict.Kind);

        var localChoice = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Local);
        Assert.True(localChoice.Succeeded);
        Assert.True(IsBoldAt(localChoice.MergedDocument!.GetParagraph(0), 0));
        Assert.NotEqual(DocFontStyle.Italic, localChoice.MergedDocument!.GetParagraph(0).Inlines.OfType<RunInline>().First().Style?.FontStyle);

        var remoteChoice = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.Remote);
        Assert.True(remoteChoice.Succeeded);
        Assert.Equal(DocFontStyle.Italic, remoteChoice.MergedDocument!.GetParagraph(0).Inlines.OfType<RunInline>().First().Style?.FontStyle);

        var keepBoth = Merge(baseline, local, remote, static _ => DocumentMergeResolutionKind.KeepBoth);
        Assert.True(keepBoth.Succeeded);
        Assert.Equal(new[] { "Hello", "Hello" }, GetTexts(keepBoth.MergedDocument!));
    }

    [Fact]
    public void Merge_Result_ExportReimport_PreservesMergedContent()
    {
        var baseline = CreateDocument(
            new ParagraphBlock("Title"),
            new ParagraphBlock("Body A"),
            new ParagraphBlock("Body B"));
        var local = CreateDocument(
            new ParagraphBlock("Title"),
            new ParagraphBlock("Body A local"),
            new ParagraphBlock("Body B"));
        var remote = CreateDocument(
            new ParagraphBlock("Title"),
            new ParagraphBlock("Body A"),
            new ParagraphBlock("Body B remote"));

        var result = Merge(baseline, local, remote);
        Assert.True(result.Succeeded);

        using var stream = new MemoryStream();
        new DocxExporter().Save(result.MergedDocument!, stream);
        using var input = new MemoryStream(stream.ToArray());
        var reopened = new DocxImporter().Load(input);

        Assert.Equal(new[] { "Title", "Body A local", "Body B remote" }, GetTexts(reopened));
    }

    [Fact]
    public void Merge_DifferentSectionCounts_ReportsUnsupportedDiagnostic()
    {
        var baseline = CreateDocument(new ParagraphBlock("Only"));
        var local = new Document();
        local.Blocks.Clear();
        local.Blocks.Add(new ParagraphBlock("Only"));
        local.Blocks.Add(new SectionBreakBlock { BreakType = SectionBreakType.NextPage, SectionIndex = 1 });
        local.Sections.Add(new DocumentSection());
        local.Blocks.Add(new ParagraphBlock("Second"));
        var remote = CreateDocument(new ParagraphBlock("Only"));

        var result = Merge(baseline, local, remote);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Kind == DocumentMergeDiagnosticKind.UnsupportedSectionStructure);
    }

    [Fact]
    public async Task CombineCommand_RoutesToMergeService_WithoutMutatingCurrentDocument()
    {
        var baseline = CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("B"));
        var local = CreateDocument(new ParagraphBlock("A local"), new ParagraphBlock("B"));
        var remote = CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("B remote"));
        var current = CreateDocument(new ParagraphBlock("Current"));
        var editor = new EditorController(new EditorTestTextMeasurer(), current);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        var map = new EditorReviewCommandMap(router, editor, new EditorServices());
        map.Register();

        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Compare.Combine,
            new DocumentMergeRequest(
                baseline,
                local,
                remote,
                expectedBaselineFingerprint: DocumentMergeService.ComputeBaselineFingerprint(baseline))));

        Assert.NotNull(map.LastMergeResult);
        Assert.True(map.LastMergeResult!.Succeeded);
        Assert.Equal(new[] { "A local", "B remote" }, GetTexts(map.LastMergeResult.MergedDocument!));
        Assert.Equal(new[] { "Current" }, GetTexts(current));
    }

    private static DocumentMergeResult Merge(
        Document baseline,
        Document local,
        Document remote,
        Func<DocumentMergeConflict, DocumentMergeResolutionKind>? resolver = null)
    {
        return new DocumentMergeService().Merge(new DocumentMergeRequest(
            baseline,
            local,
            remote,
            expectedBaselineFingerprint: DocumentMergeService.ComputeBaselineFingerprint(baseline),
            conflictResolver: resolver));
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

    private static ParagraphBlock CreateStyledParagraph(string text, TextStyleProperties style)
    {
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline(text, style));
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
}
