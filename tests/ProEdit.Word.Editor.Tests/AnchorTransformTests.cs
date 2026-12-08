using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class AnchorTransformTests
{
    [Fact]
    public void PositionMaps_ApplyInsertSplitMergeAndDeleteOnlyWithinTheSameStory()
    {
        var (editor, _, _) = CreateEditor(new ParagraphBlock("abcd"));
        IEditorPositionMapSource source = editor;
        var maps = new List<DocumentPositionMap>();
        source.PositionsMapped += maps.Add;
        var anchor = new TextPosition(0, 2);
        var otherStory = new DocumentStoryId(new HeaderFooter());
        editor.SetSelection(new TextRange(anchor, anchor));
        editor.InsertText("X");
        editor.InsertParagraphBreak();
        editor.Backspace();
        editor.Backspace();

        Assert.Equal(4, maps.Count);
        Assert.All(maps, map => Assert.Equal(source.StoryId, map.StoryId));
        Assert.Equal(anchor, maps[0].Map(source.StoryId, anchor, AnchorAffinity.Left));
        Assert.Equal(new TextPosition(0, 3), maps[0].Map(source.StoryId, anchor, AnchorAffinity.Right));
        Assert.Equal(new TextPosition(1, 0), maps[1].Map(source.StoryId, new TextPosition(0, 3), AnchorAffinity.Right));
        Assert.Equal(new TextPosition(0, 3), maps[2].Map(source.StoryId, new TextPosition(1, 0), AnchorAffinity.Right));
        Assert.Equal(anchor, maps[3].Map(source.StoryId, new TextPosition(0, 3), AnchorAffinity.Right));
        Assert.Equal(anchor, maps[0].Map(otherStory, anchor, AnchorAffinity.Right));
        Assert.Equal("abcd", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task Bookmark_WrapsExistingSelectionAndSurvivesSaveReopen()
    {
        var (editor, router, history) = CreateEditor(new ParagraphBlock("abcd"));
        editor.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 3)));

        Assert.True(await router.ExecuteAsync(EditorInsertCommandIds.Links.Bookmark, new EditorBookmarkInsertRequest("Section1")));
        var paragraph = editor.Document.GetParagraph(0);
        Assert.Equal("abcd", DocumentEditHelpers.GetParagraphText(paragraph));
        var start = Assert.IsType<BookmarkStartInline>(paragraph.Inlines[1]);
        Assert.Equal(start.Id, Assert.IsType<BookmarkEndInline>(paragraph.Inlines[3]).Id);

        // 链接可指向书签，文字及定位应在 DOCX 往返后仍匹配。
        editor.SetSelection(new TextRange(new TextPosition(0, 4), new TextPosition(0, 4)));
        Assert.True(await router.ExecuteAsync(EditorInsertCommandIds.Links.Hyperlink,
            new EditorHyperlinkInsertRequest(null, "Section1", "jump", null)));
        using var stream = new MemoryStream();
        new DocxExporter().Save(editor.Document, stream);
        using var input = new MemoryStream(stream.ToArray());
        var reopened = new DocxImporter().Load(input).GetParagraph(0);
        Assert.Equal("abcdjump", DocumentEditHelpers.GetParagraphText(reopened));
        Assert.Equal("Section1", Assert.Single(reopened.Inlines.OfType<BookmarkStartInline>()).Name);
        Assert.Contains(reopened.Inlines.OfType<RunInline>(), run => run.Hyperlink?.Anchor == "Section1");

        await history.UndoAsync();
        await history.UndoAsync();
        Assert.Empty(editor.Document.GetParagraph(0).Inlines.OfType<BookmarkStartInline>());
        Assert.Equal("abcd", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task Bookmark_DeletingItsTextCollapsesTheAnchors()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("abcd"));
        var selection = new TextRange(new TextPosition(0, 1), new TextPosition(0, 3));
        editor.SetSelection(selection);
        Assert.True(await router.ExecuteAsync(EditorInsertCommandIds.Links.Bookmark, new EditorBookmarkInsertRequest("Section1")));
        editor.SetSelection(selection);
        editor.DeleteForward();
        var paragraph = editor.Document.GetParagraph(0);

        Assert.Equal("ad", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.IsType<BookmarkStartInline>(paragraph.Inlines[1]);
        Assert.IsType<BookmarkEndInline>(paragraph.Inlines[2]);
    }

    [Fact]
    public async Task Bookmark_StartExcludesBoundaryInsertionAndEndIncludesIt()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("abcd"));
        editor.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 3)));
        var request = new EditorBookmarkInsertRequest("Section1");
        Assert.True(await router.ExecuteAsync(EditorInsertCommandIds.Links.Bookmark, request));
        Assert.False(await router.ExecuteAsync(EditorInsertCommandIds.Links.Bookmark, request));

        editor.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 1)));
        editor.InsertText("L");
        editor.SetSelection(new TextRange(new TextPosition(0, 4), new TextPosition(0, 4)));
        editor.InsertText("R");

        var inlines = editor.Document.GetParagraph(0).Inlines;
        Assert.Equal("aL", Assert.IsType<RunInline>(inlines[0]).Text.GetText());
        Assert.IsType<BookmarkStartInline>(inlines[1]);
        Assert.Equal("bcR", Assert.IsType<RunInline>(inlines[2]).Text.GetText());
        Assert.IsType<BookmarkEndInline>(inlines[3]);
    }

    [Theory]
    [InlineData("file:///C:/Windows/example.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("relative.docx")]
    public async Task Hyperlink_InsertionRejectsUnsupportedAddresses(string address)
    {
        var (editor, router, history) = CreateEditor(new ParagraphBlock("original"));
        var request = new EditorHyperlinkInsertRequest(address, null, "link", null);

        Assert.False(await router.ExecuteAsync(EditorInsertCommandIds.Links.Hyperlink, request));
        Assert.Equal("original", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.False(history.CanUndo);
    }

    [Fact]
    public async Task CrossDocumentPaste_RemapsConflictingBookmarkAndInternalLink()
    {
        var original = new ParagraphBlock();
        original.Inlines.Add(new BookmarkStartInline(1, "Section1"));
        original.Inlines.Add(new RunInline("source"));
        original.Inlines.Add(new BookmarkEndInline(1));
        original.Inlines.Add(new RunInline(" link") { Hyperlink = new HyperlinkInfo(null, "Section1", null) });
        var (source, _, _) = CreateEditor(original);
        source.SelectAll();
        var clipboard = new EditorClipboardServiceAdapter(source);
        Assert.True(new EditorClipboardController(source, clipboard).CopySelection());

        var (target, router, _) = CreateEditor(new ParagraphBlock("target"));
        Assert.True(await router.ExecuteAsync(EditorInsertCommandIds.Links.Bookmark, new EditorBookmarkInsertRequest("Section1")));
        target.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 6)));
        Assert.True(new EditorClipboardController(target, clipboard).Paste(ClipboardPasteMode.KeepSource));

        var paragraph = target.Document.GetParagraph(0);
        var copied = Assert.Single(DocumentBookmarkIndex.GetStarts(target.Document), item => item.Name == "Section1_1");
        Assert.NotEqual(1, copied.Id);
        Assert.Contains(paragraph.Inlines.OfType<BookmarkEndInline>(), item => item.Id == copied.Id);
        Assert.Contains(paragraph.Inlines.OfType<RunInline>(), item => item.Hyperlink?.Anchor == copied.Name);
    }

    [Fact]
    public async Task CrossParagraphDeletion_MovesInteriorBookmarkToJoinAndUndoRestoresIt()
    {
        var (editor, router, history) = CreateEditor(new ParagraphBlock("before"));
        editor.Document.Blocks.Add(new ParagraphBlock("inside"));
        editor.Document.Blocks.Add(new ParagraphBlock("after"));
        editor.RefreshLayout();
        editor.SetSelection(new TextRange(new TextPosition(1, 1), new TextPosition(1, 4)));
        Assert.True(await router.ExecuteAsync(EditorInsertCommandIds.Links.Bookmark, new EditorBookmarkInsertRequest("Middle")));

        editor.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(2, 2)));
        history.ExecuteWithHistory(editor, new DeleteForwardCommand(), editor.DeleteForward);
        var merged = editor.Document.GetParagraph(0);
        Assert.Equal("beter", DocumentEditHelpers.GetParagraphText(merged));
        var start = Assert.IsType<BookmarkStartInline>(merged.Inlines[1]);
        Assert.Equal(start.Id, Assert.IsType<BookmarkEndInline>(merged.Inlines[2]).Id);

        await history.UndoAsync();
        Assert.Equal(3, editor.Document.ParagraphCount);
        Assert.Contains(editor.Document.GetParagraph(1).Inlines, inline => inline is BookmarkStartInline);
    }

    private static (EditorController Editor, EditorCommandRouterAdapter Router, EditorCommandHistory History)
        CreateEditor(ParagraphBlock paragraph)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(paragraph);
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        new EditorInsertCommandMap(router, editor, new EditorServices()).Register();
        return (editor, router, history);
    }
}
