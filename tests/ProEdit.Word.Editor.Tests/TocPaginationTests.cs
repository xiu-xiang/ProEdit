using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.OpenXml;
using ProEdit.Primitives;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F20 目录：标题生成稳定锚点与超链接条目，页码随布局收敛，
/// 标题删除/新增后目录同步，分节页码与 PAGE 域共用格式。
/// </summary>
public sealed class TocPaginationTests
{
    [Fact]
    public async Task InsertTableOfContents_CreatesLinkedEntriesAndPageNumbers()
    {
        var harness = CreateHarness(
            new ParagraphBlock("Body"),
            Heading("Chapter One", 1),
            new ParagraphBlock("content"),
            new PageBreakBlock(),
            Heading("Section Two", 2));
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, true, true)));

        var update = Assert.IsType<TableOfContentsUpdateResult>(harness.Map.LastTableOfContentsUpdate);
        Assert.True(update.Updated);
        Assert.True(update.Converged);
        Assert.Null(update.Message);

        var toc = GetTocParagraphs(harness.Document);
        Assert.Contains(toc, paragraph => Text(paragraph).Contains("Chapter One\t1", StringComparison.Ordinal));
        Assert.Contains(toc, paragraph => Text(paragraph).Contains("Section Two\t2", StringComparison.Ordinal));

        var entry = Assert.Single(toc, paragraph => Text(paragraph).Contains("Chapter One", StringComparison.Ordinal));
        var run = Assert.Single(entry.Inlines.OfType<RunInline>(), item => item.GetText() == "Chapter One");
        Assert.StartsWith("_Toc", run.Hyperlink?.Anchor);
        Assert.True(DocumentBookmarkIndex.TryFindBodyPosition(
            harness.Document,
            run.Hyperlink!.Anchor!,
            out var anchorPosition));
        Assert.Equal("Heading 1", harness.Document.GetParagraph(anchorPosition.ParagraphIndex).StyleId);
    }

    [Fact]
    public async Task UpdateTableOfContents_RemovesDeletedHeadingAndKeepsRemainingAnchor()
    {
        var secondHeading = Heading("Section Two", 2);
        var harness = CreateHarness(
            new ParagraphBlock("Body"),
            Heading("Chapter One", 1),
            new PageBreakBlock(),
            secondHeading);
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, true, true)));
        var originalAnchor = FindHeadingAnchor(harness, "Chapter One");

        harness.Document.Blocks.Remove(secondHeading);
        harness.Session.RefreshLayout();

        Assert.True(await harness.Router.ExecuteAsync(EditorReferencesCommandIds.TableOfContents.Update));

        var update = Assert.IsType<TableOfContentsUpdateResult>(harness.Map.LastTableOfContentsUpdate);
        Assert.True(update.Updated);
        Assert.True(update.Converged);
        var toc = GetTocParagraphs(harness.Document);
        Assert.Contains(toc, paragraph => Text(paragraph).Contains("Chapter One", StringComparison.Ordinal));
        Assert.DoesNotContain(toc, paragraph => Text(paragraph).Contains("Section Two", StringComparison.Ordinal));
        Assert.Equal(originalAnchor, FindHeadingAnchor(harness, "Chapter One"));
        Assert.True(DocumentBookmarkIndex.TryFindBodyPosition(harness.Document, originalAnchor, out _));
    }

    [Fact]
    public async Task UpdateTableOfContents_AddsNewHeadingWithDistinctAnchor()
    {
        var harness = CreateHarness(
            new ParagraphBlock("Body"),
            Heading("Chapter One", 1));
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, true, true)));
        var originalAnchor = FindHeadingAnchor(harness, "Chapter One");

        harness.Document.Blocks.Add(Heading("Chapter Three", 3));
        harness.Session.RefreshLayout();

        Assert.True(await harness.Router.ExecuteAsync(EditorReferencesCommandIds.TableOfContents.Update));

        var toc = GetTocParagraphs(harness.Document);
        Assert.Contains(toc, paragraph => Text(paragraph).Contains("Chapter Three", StringComparison.Ordinal));
        var addedAnchor = FindHeadingAnchor(harness, "Chapter Three");
        Assert.NotEqual(originalAnchor, addedAnchor);
        Assert.Equal(originalAnchor, FindHeadingAnchor(harness, "Chapter One"));
    }

    [Fact]
    public async Task InsertTableOfContents_WithoutHyperlinksOrPageNumbers()
    {
        var harness = CreateHarness(
            new ParagraphBlock("Body"),
            Heading("Chapter One", 1));
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, false, false)));

        var entry = Assert.Single(
            GetTocParagraphs(harness.Document),
            paragraph => Text(paragraph).Contains("Chapter One", StringComparison.Ordinal));
        Assert.Equal("Chapter One", Text(entry));
        var run = Assert.Single(entry.Inlines.OfType<RunInline>());
        Assert.Null(run.Hyperlink);
    }

    [Fact]
    public async Task UpdateTableOfContents_UndoRestoresPreviousEntriesInOneStep()
    {
        var harness = CreateHarness(
            new ParagraphBlock("Body"),
            Heading("Chapter One", 1));
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, true, true)));

        harness.Document.Blocks.Add(Heading("Chapter Two", 2));
        harness.Session.RefreshLayout();
        Assert.True(await harness.Router.ExecuteAsync(EditorReferencesCommandIds.TableOfContents.Update));
        Assert.Contains(
            GetTocParagraphs(harness.Document),
            paragraph => Text(paragraph).Contains("Chapter Two", StringComparison.Ordinal));

        await harness.History.UndoAsync();

        var restored = GetTocParagraphs(harness.Document);
        Assert.Contains(restored, paragraph => Text(paragraph).Contains("Chapter One", StringComparison.Ordinal));
        Assert.DoesNotContain(restored, paragraph => Text(paragraph).Contains("Chapter Two", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MultiSectionTableOfContents_UsesSectionPageNumbering()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(Heading("Intro", 1));
        document.Sections.Add(new DocumentSection());
        document.GetSection(1).Properties.PageNumbering = new PageNumberingSettings
        {
            Start = 1,
            Format = PageNumberFormat.LowerRoman
        };
        document.Blocks.Add(new SectionBreakBlock
        {
            BreakType = SectionBreakType.NextPage,
            SectionIndex = 1
        });
        document.Blocks.Add(Heading("Second", 1));
        var harness = CreateHarness(document);
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, true, true)));

        Assert.True(harness.Session.Layout.Pages.Count >= 2);
        var toc = GetTocParagraphs(harness.Document);
        Assert.Contains(toc, paragraph => Text(paragraph).Contains("Intro\t1", StringComparison.Ordinal));
        Assert.Contains(toc, paragraph => Text(paragraph).Contains("Second\ti", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TableOfContentsAndField_RoundTripKeepsAnchorsLinksAndCachedResult()
    {
        var fieldParagraph = new ParagraphBlock();
        var instruction = "DATE \\@ \"yyyy-MM-dd\"";
        fieldParagraph.Inlines.Add(new FieldStartInline(instruction)
        {
            Definition = FieldInstructionParser.Parse(instruction)
        });
        fieldParagraph.Inlines.Add(new RunInline("2026-12-07"));
        fieldParagraph.Inlines.Add(new FieldEndInline());
        var harness = CreateHarness(
            new ParagraphBlock("Body"),
            Heading("Chapter One", 1),
            fieldParagraph);
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        Assert.True(await harness.Router.ExecuteAsync(
            EditorReferencesCommandIds.TableOfContents.Insert,
            new EditorTocInsertRequest(3, true, true)));
        var anchor = FindHeadingAnchor(harness, "Chapter One");

        using var stream = new MemoryStream();
        new DocxExporter().Save(harness.Document, stream);
        using var input = new MemoryStream(stream.ToArray());
        var reopened = new DocxImporter().Load(input);

        var toc = GetTocParagraphs(reopened);
        var entry = Assert.Single(toc, paragraph => Text(paragraph).Contains("Chapter One", StringComparison.Ordinal));
        var entryRun = Assert.Single(entry.Inlines.OfType<RunInline>(), run => run.GetText() == "Chapter One");
        Assert.Equal(anchor, entryRun.Hyperlink?.Anchor);
        Assert.True(DocumentBookmarkIndex.TryFindBodyPosition(reopened, anchor, out _));

        var reopenedField = reopened.Blocks.OfType<ParagraphBlock>()
            .First(paragraph => paragraph.Inlines.OfType<FieldStartInline>().Any());
        var fieldStart = Assert.Single(reopenedField.Inlines.OfType<FieldStartInline>());
        Assert.Equal(instruction, fieldStart.Instruction);
        Assert.Equal("2026-12-07", Text(reopenedField));
    }

    [Fact]
    public void PageNumberFormatter_UsesSectionStartAndFormat()
    {
        var settings = new LayoutSettings();
        var firstSection = PageSectionSettings.FromSettings(settings, null, 0);
        var secondSection = PageSectionSettings.FromSettings(settings, null, 1) with
        {
            PageNumbering = new PageNumberingSettings
            {
                Start = 1,
                Format = PageNumberFormat.LowerRoman
            }
        };
        var pages = new[]
        {
            new PageLayout(0, new DocRect(0, 0, 600, 800), new DocRect(0, 0, 500, 700)),
            new PageLayout(1, new DocRect(0, 0, 600, 800), new DocRect(0, 0, 500, 700)),
            new PageLayout(2, new DocRect(0, 0, 600, 800), new DocRect(0, 0, 500, 700))
        };

        var texts = PageNumberTextFormatter.BuildPageNumberTexts(
            pages,
            new[] { firstSection, secondSection, secondSection });

        Assert.Equal(new[] { "1", "i", "ii" }, texts);
    }

    private static string FindHeadingAnchor(TocHarness harness, string headingText)
    {
        for (var index = 0; index < harness.Document.ParagraphCount; index++)
        {
            var paragraph = harness.Document.GetParagraph(index);
            if (!string.Equals(DocumentEditHelpers.GetParagraphText(paragraph), headingText, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var start in paragraph.Inlines.OfType<BookmarkStartInline>())
            {
                if (start.Name.StartsWith("_Toc", StringComparison.OrdinalIgnoreCase))
                {
                    return start.Name;
                }
            }
        }

        throw new InvalidOperationException($"标题 {headingText} 没有目录锚点。");
    }

    private static List<ParagraphBlock> GetTocParagraphs(Document document)
    {
        var paragraphs = new List<ParagraphBlock>();
        var inside = false;
        foreach (var block in document.Blocks)
        {
            switch (block)
            {
                case ContentControlStartBlock start
                    when start.Properties.Tag?.StartsWith("TOC", StringComparison.OrdinalIgnoreCase) == true:
                    inside = true;
                    break;
                case ContentControlEndBlock when inside:
                    return paragraphs;
                case ParagraphBlock paragraph when inside:
                    paragraphs.Add(paragraph);
                    break;
            }
        }

        return paragraphs;
    }

    private static ParagraphBlock Heading(string text, int level)
    {
        return new ParagraphBlock(text) { StyleId = $"Heading {level}" };
    }

    private static string Text(ParagraphBlock paragraph)
    {
        return DocumentEditHelpers.GetParagraphText(paragraph);
    }

    private static TocHarness CreateHarness(params Block[] blocks)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.AddRange(blocks);
        return CreateHarness(document);
    }

    private static TocHarness CreateHarness(Document document)
    {
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(session);
        var dispatcher = new EditorCommandDispatcher { History = history };
        var router = new EditorCommandRouterAdapter(dispatcher, session);
        var map = new EditorReferencesCommandMap(router, session, new EditorServices());
        map.Register();
        return new TocHarness(document, session, history, router, map);
    }

    private sealed record TocHarness(
        Document Document,
        EditorController Session,
        EditorCommandHistory History,
        EditorCommandRouterAdapter Router,
        EditorReferencesCommandMap Map);
}
