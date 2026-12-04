using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F12 分页收敛：分节符顺序、连续分节、横竖混排、多栏、长不可断文本与重复布局一致性。
/// </summary>
public sealed class PaginationConvergenceTests
{
    [Fact]
    public async Task InsertSectionBreakInMiddle_RenumbersSectionsWithoutReorderingContent()
    {
        var harness = CreateHarness("p0", "p1", "p2", "p3");
        SetCaretAtEnd(harness, 1);

        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Breaks,
            new EditorBreakRequest(EditorBreakKind.SectionNextPage)));

        Assert.Equal(2, harness.Document.Sections.Count);
        var sectionBreak = Assert.Single(harness.Document.Blocks.OfType<SectionBreakBlock>());
        Assert.Equal(1, sectionBreak.SectionIndex);
        var breakIndex = harness.Document.Blocks.IndexOf(sectionBreak);
        Assert.Equal("p0p1", string.Concat(harness.Document.Blocks.Take(breakIndex).OfType<ParagraphBlock>().Select(GetText)));
        Assert.Equal("p2p3", string.Concat(harness.Document.Blocks.Skip(breakIndex + 1).OfType<ParagraphBlock>().Select(GetText)));

        var layout = harness.Session.Layout;
        Assert.Equal(0, SectionOf(layout, harness.Document, "p0"));
        Assert.Equal(0, SectionOf(layout, harness.Document, "p1"));
        Assert.Equal(1, SectionOf(layout, harness.Document, "p2"));
        Assert.Equal(1, SectionOf(layout, harness.Document, "p3"));
        Assert.True(layout.Pages.Count >= 2);

        // 在已有第一节内再插入分节符：后续分节符索引必须整体后移。
        SetCaretAtEnd(harness, ParagraphIndexByText(harness.Document, "p0"));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Breaks,
            new EditorBreakRequest(EditorBreakKind.SectionNextPage)));

        Assert.Equal(3, harness.Document.Sections.Count);
        Assert.Equal(
            new int?[] { 1, 2 },
            harness.Document.Blocks.OfType<SectionBreakBlock>().Select(item => item.SectionIndex).ToArray());
        layout = harness.Session.Layout;
        Assert.Equal(0, SectionOf(layout, harness.Document, "p0"));
        Assert.Equal(1, SectionOf(layout, harness.Document, "p1"));
        Assert.Equal(2, SectionOf(layout, harness.Document, "p2"));
        Assert.Equal(2, SectionOf(layout, harness.Document, "p3"));
    }

    [Fact]
    public async Task ContinuousSectionBreak_StaysOnSamePage()
    {
        var harness = CreateHarness("p0", "p1");
        SetCaretAtEnd(harness, 0);

        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Breaks,
            new EditorBreakRequest(EditorBreakKind.SectionContinuous)));

        var layout = harness.Session.Layout;
        Assert.Equal(0, SectionOf(layout, harness.Document, "p0"));
        Assert.Equal(1, SectionOf(layout, harness.Document, "p1"));
        Assert.Single(layout.Pages);
    }

    [Fact]
    public async Task NextPageSectionBreak_StartsNewPage()
    {
        var harness = CreateHarness("p0", "p1");
        SetCaretAtEnd(harness, 0);

        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Breaks,
            new EditorBreakRequest(EditorBreakKind.SectionNextPage)));

        var layout = harness.Session.Layout;
        Assert.True(layout.Pages.Count >= 2);
        Assert.Equal(0, SectionOf(layout, harness.Document, "p0"));
        Assert.Equal(1, SectionOf(layout, harness.Document, "p1"));
        Assert.Equal(1, layout.PageSections[PageOfParagraph(layout, ParagraphIndexByText(harness.Document, "p1"))].SectionIndex);
    }

    [Fact]
    public async Task MixedOrientation_SecondSectionUsesLandscapePageSize()
    {
        var harness = CreateHarness("p0", "p1", "p2", "p3");
        SetCaretAtEnd(harness, 1);
        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Breaks,
            new EditorBreakRequest(EditorBreakKind.SectionNextPage)));

        SetCaret(harness, ParagraphIndexByText(harness.Document, "p2"));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Orientation,
            new EditorPageOrientationRequest(PageOrientation.Landscape)));

        var layout = harness.Session.Layout;
        Assert.True(layout.SectionSettings[0].PageHeight > layout.SectionSettings[0].PageWidth);
        Assert.True(layout.SectionSettings[1].PageWidth > layout.SectionSettings[1].PageHeight);
        var secondPage = PageOfParagraph(layout, ParagraphIndexByText(harness.Document, "p2"));
        Assert.Equal(1, layout.PageSections[secondPage].SectionIndex);
        Assert.True(layout.PageSections[secondPage].PageWidth > layout.PageSections[secondPage].PageHeight);
    }

    [Fact]
    public async Task MultiColumnSection_FlowsContentIntoTwoColumns()
    {
        var texts = Enumerable.Range(0, 400).Select(index => "line " + index).ToArray();
        var harness = CreateHarness(texts);
        SetCaret(harness, 0);

        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Columns,
            new EditorColumnLayoutRequest(2, 12f, Separator: false, EqualWidth: true)));

        var layout = harness.Session.Layout;
        Assert.Equal(2, layout.PageSections[0].ColumnCount);
        var firstPageLines = layout.Lines
            .Where((_, index) => layout.LineIndex.GetPageForLine(index) == 0)
            .ToArray();
        Assert.NotEmpty(firstPageLines);
        var distinctColumns = firstPageLines
            .Select(line => MathF.Round(line.X, 2))
            .Distinct()
            .Count();
        Assert.True(distinctColumns >= 2, "双栏页面应出现两个不同的列起始位置。");
    }

    [Fact]
    public void LongUnbreakableText_TerminatesAndKeepsAllCharacters()
    {
        var text = new string('W', 2000);
        var harness = CreateHarness(text);

        var layout = harness.Session.Layout;
        Assert.NotEmpty(layout.Pages);
        var paragraphLines = layout.Lines.Where(line => line.ParagraphIndex == 0).ToArray();
        Assert.NotEmpty(paragraphLines);
        Assert.Equal(text.Length, paragraphLines.Sum(line => line.Text.Length));
    }

    [Fact]
    public async Task FullLayoutRefresh_ProducesIdenticalPagesAndLines()
    {
        var harness = CreateHarness("alpha", "beta", "gamma", "delta");
        SetCaretAtEnd(harness, 1);
        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Breaks,
            new EditorBreakRequest(EditorBreakKind.SectionNextPage)));
        SetCaret(harness, ParagraphIndexByText(harness.Document, "gamma"));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorLayoutCommandIds.PageSetup.Columns,
            new EditorColumnLayoutRequest(2, 8f, Separator: true, EqualWidth: true)));

        var before = harness.Session.Layout;
        var beforePages = before.Pages.Select(page => page.Bounds).ToArray();
        var beforeLines = before.Lines.Select(line => (line.X, line.Y, line.ParagraphIndex)).ToArray();

        harness.Session.RefreshLayout();

        var after = harness.Session.Layout;
        Assert.Equal(beforePages, after.Pages.Select(page => page.Bounds).ToArray());
        Assert.Equal(beforeLines, after.Lines.Select(line => (line.X, line.Y, line.ParagraphIndex)).ToArray());
    }

    private static PaginationHarness CreateHarness(params string[] texts)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.SectionProperties.PageWidth = 240f;
        document.SectionProperties.PageHeight = 320f;
        document.SectionProperties.MarginLeft = 10f;
        document.SectionProperties.MarginRight = 10f;
        document.SectionProperties.MarginTop = 10f;
        document.SectionProperties.MarginBottom = 10f;
        foreach (var text in texts)
        {
            document.Blocks.Add(new ParagraphBlock(text));
        }

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(session);
        var dispatcher = new EditorCommandDispatcher { History = history };
        var router = new EditorCommandRouterAdapter(dispatcher, session);
        new EditorLayoutCommandMap(router, session).Register();
        return new PaginationHarness(document, session, router);
    }

    private static void SetCaret(PaginationHarness harness, int paragraphIndex)
    {
        var point = new TextPosition(paragraphIndex, 0);
        harness.Session.SetSelection(new TextRange(point, point));
    }

    private static void SetCaretAtEnd(PaginationHarness harness, int paragraphIndex)
    {
        var length = GetText(harness.Document.GetParagraph(paragraphIndex)).Length;
        var point = new TextPosition(paragraphIndex, length);
        harness.Session.SetSelection(new TextRange(point, point));
    }

    private static int ParagraphIndexByText(Document document, string text)
    {
        for (var index = 0; index < document.ParagraphCount; index++)
        {
            if (GetText(document.GetParagraph(index)) == text)
            {
                return index;
            }
        }

        throw new InvalidOperationException($"段落不存在：{text}");
    }

    private static int SectionOf(DocumentLayout layout, Document document, string text)
    {
        return layout.ParagraphSectionIndices[ParagraphIndexByText(document, text)];
    }

    private static int PageOfParagraph(DocumentLayout layout, int paragraphIndex)
    {
        var range = layout.ParagraphLineRanges[paragraphIndex];
        return layout.LineIndex.GetPageForLine(range.Start);
    }

    private static string GetText(ParagraphBlock paragraph)
    {
        return DocumentEditHelpers.GetParagraphText(paragraph);
    }

    private sealed record PaginationHarness(
        Document Document,
        EditorController Session,
        EditorCommandRouterAdapter Router);
}
