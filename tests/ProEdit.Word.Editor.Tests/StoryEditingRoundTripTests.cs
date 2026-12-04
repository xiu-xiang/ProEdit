using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F14 故事编辑：页眉页脚链接/取消链接、脚注引用清理与页脚页码分页。
/// </summary>
public sealed class StoryEditingRoundTripTests
{
    [Fact]
    public void UnlinkSecondSectionHeader_ClonesContentWithoutChangingFirstSection()
    {
        var document = CreateTwoSectionDocument();

        Assert.True(HeaderFooterStoryService.IsLinked(document, 1, HeaderFooterVariant.Default, footer: false));
        HeaderFooterStoryService.ResolveEffective(document, 1, HeaderFooterVariant.Default, footer: false, out var source);
        Assert.Equal(0, source);

        var owned = HeaderFooterStoryService.EnsureOwned(
            document,
            1,
            HeaderFooterVariant.Default,
            footer: false,
            out var unlinked);

        Assert.True(unlinked);
        Assert.False(HeaderFooterStoryService.IsLinked(document, 1, HeaderFooterVariant.Default, footer: false));
        Assert.Equal("First Header", StoryText(owned));
        Assert.Equal("First Header", StoryText(document.Sections[0].Header));

        owned.Blocks.Clear();
        owned.Blocks.Add(new ParagraphBlock("Second Header"));
        Assert.Equal("First Header", StoryText(document.Sections[0].Header));
        Assert.Equal("Second Header", StoryText(document.Sections[1].Header));
    }

    [Fact]
    public async Task HeaderEditInSecondSection_UndoRestoresLink()
    {
        var document = CreateTwoSectionDocument();
        var harness = CreateHarness(document);
        var request = new EditorHeaderFooterUpdateRequest(
            new[] { new ParagraphBlock("Second Header") },
            Target: document.Sections[1].Header,
            TargetSectionIndex: 1,
            Variant: HeaderFooterVariant.Default,
            IsFooter: false);

        Assert.True(await harness.Router.ExecuteAsync(EditorInsertCommandIds.HeaderFooter.Header, request));

        Assert.Equal("First Header", StoryText(document.Sections[0].Header));
        Assert.Equal("Second Header", StoryText(document.Sections[1].Header));
        Assert.False(HeaderFooterStoryService.IsLinked(document, 1, HeaderFooterVariant.Default, footer: false));

        await harness.History.UndoAsync();

        Assert.Equal("First Header", StoryText(document.Sections[0].Header));
        Assert.Equal(string.Empty, StoryText(document.Sections[1].Header));
        Assert.True(HeaderFooterStoryService.IsLinked(document, 1, HeaderFooterVariant.Default, footer: false));
    }

    [Fact]
    public async Task DeleteFootnoteReference_RemovesOrphanDefinition_AndUndoRestores()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("Body"));
        paragraph.Inlines.Add(new FootnoteReferenceInline(1));
        document.Blocks.Add(paragraph);
        var definition = new FootnoteDefinition(1);
        definition.Blocks.Add(new ParagraphBlock("Note"));
        document.Footnotes[1] = definition;

        var harness = CreateHarness(document);
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 4), new TextPosition(0, 5)));
        harness.Dispatcher.Dispatch(new DeleteSelectionCommand(), harness.Session);

        Assert.False(document.Footnotes.ContainsKey(1));
        Assert.DoesNotContain(document.GetParagraph(0).Inlines, inline => inline is FootnoteReferenceInline);

        await harness.History.UndoAsync();

        Assert.True(document.Footnotes.ContainsKey(1));
        Assert.Contains(document.GetParagraph(0).Inlines, inline => inline is FootnoteReferenceInline);
    }

    [Fact]
    public void FooterPageNumber_ResolvesToEachPageNumber()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.SectionProperties.PageWidth = 200f;
        document.SectionProperties.PageHeight = 60f;
        document.SectionProperties.MarginLeft = 5f;
        document.SectionProperties.MarginRight = 5f;
        document.SectionProperties.MarginTop = 5f;
        document.SectionProperties.MarginBottom = 5f;
        for (var index = 0; index < 200; index++)
        {
            document.Blocks.Add(new ParagraphBlock("line " + index));
        }

        document.Footer.Blocks.Clear();
        var footerParagraph = new ParagraphBlock();
        footerParagraph.Inlines.Add(new PageNumberInline());
        document.Footer.Blocks.Add(footerParagraph);
        document.Footer.IsDefined = true;

        var layout = new DocumentLayouter().Layout(
            document,
            new LayoutSettings
            {
                PageWidth = 200f,
                PageHeight = 60f,
                MarginLeft = 5f,
                MarginRight = 5f,
                MarginTop = 5f,
                MarginBottom = 5f
            },
            new EditorTestTextMeasurer());

        Assert.True(layout.Pages.Count >= 2);
        Assert.Equal(layout.Pages.Count, layout.HeaderFooters.Count);
        for (var page = 0; page < layout.Pages.Count; page++)
        {
            var footer = layout.HeaderFooters.Single(item => item.PageIndex == page);
            Assert.Contains(footer.FooterLines, line => line.Text.Contains((page + 1).ToString(), StringComparison.Ordinal));
        }
    }

    private static Document CreateTwoSectionDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("Body 1"));
        document.Blocks.Add(new SectionBreakBlock
        {
            BreakType = SectionBreakType.NextPage,
            SectionIndex = 1
        });
        document.Blocks.Add(new ParagraphBlock("Body 2"));

        var section = new DocumentSection(
            document.SectionProperties.Clone(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter(),
            new HeaderFooter());
        document.Sections.Add(section);

        var firstHeader = document.Sections[0].Header;
        firstHeader.Blocks.Clear();
        firstHeader.Blocks.Add(new ParagraphBlock("First Header"));
        firstHeader.IsDefined = true;
        return document;
    }

    private static StoryHarness CreateHarness(Document document)
    {
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(session);
        var dispatcher = new EditorCommandDispatcher { History = history };
        var router = new EditorCommandRouterAdapter(dispatcher, session);
        var services = new EditorServices();
        new EditorInsertCommandMap(router, session, services).Register();
        return new StoryHarness(document, session, history, dispatcher, router);
    }

    private static string StoryText(HeaderFooter headerFooter)
    {
        return string.Concat(headerFooter.Blocks
            .OfType<ParagraphBlock>()
            .Select(DocumentEditHelpers.GetParagraphText));
    }

    private sealed record StoryHarness(
        Document Document,
        EditorController Session,
        EditorCommandHistory History,
        EditorCommandDispatcher Dispatcher,
        EditorCommandRouterAdapter Router);

    private sealed class DeleteSelectionCommand : IEditorUndoableCommand
    {
        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session) => session.Backspace();
    }
}
