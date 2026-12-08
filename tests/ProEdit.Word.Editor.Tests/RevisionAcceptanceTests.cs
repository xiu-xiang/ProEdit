using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class RevisionAcceptanceTests
{
    [Fact]
    public async Task AcceptInsert_KeepsTextAndRemovesMarkers()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock());
        editor.InsertText("Hello");
        Assert.Contains(editor.Document.GetParagraph(0).Inlines, static inline => inline is RevisionStartInline);

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));

        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        AssertNoRevisionMarkers(editor.Document);
    }

    [Fact]
    public async Task RejectInsert_RemovesInsertedText()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock());
        editor.InsertText("Hello");

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.RejectAll));

        Assert.Equal(string.Empty, DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        AssertNoRevisionMarkers(editor.Document);
    }

    [Fact]
    public async Task AcceptDelete_RemovesContent_RejectDelete_KeepsContent()
    {
        var (accepted, acceptedRouter, _) = CreateEditor(new ParagraphBlock("Hello"));
        accepted.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 3)));
        accepted.DeleteForward();
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(accepted.Document.GetParagraph(0)));

        Assert.True(await acceptedRouter.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.Equal("Hlo", DocumentEditHelpers.GetParagraphText(accepted.Document.GetParagraph(0)));

        var (rejected, rejectedRouter, _) = CreateEditor(new ParagraphBlock("Hello"));
        rejected.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 3)));
        rejected.DeleteForward();

        Assert.True(await rejectedRouter.ExecuteAsync(EditorReviewCommandIds.Changes.RejectAll));
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(rejected.Document.GetParagraph(0)));
        AssertNoRevisionMarkers(rejected.Document);
    }

    [Fact]
    public async Task FormatChange_RejectRestoresPreviousFormatting_AcceptKeepsIt()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello"));
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        var formatter = new EditorTextFormattingApplier(editor);
        Assert.True(formatter.Apply(static style => style.FontWeight = DocFontWeight.Bold));

        var revision = Assert.Single(editor.Document.Revisions.Timeline);
        Assert.Equal(RevisionKind.FormatChange, revision.Kind);
        Assert.NotEmpty(revision.FormatSnapshots);
        Assert.True(IsBold(editor.Document, 2));

        editor.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(0, 2)));
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.Reject));

        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.False(IsBold(editor.Document, 2));

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        Assert.True(formatter.Apply(static style => style.FontWeight = DocFontWeight.Bold));
        editor.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(0, 2)));
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.Accept));
        Assert.True(IsBold(editor.Document, 2));
        AssertNoRevisionMarkers(editor.Document);
    }

    [Fact]
    public async Task NestedRevisions_AcceptAllRemovesDeletedOuterContentInDeterministicOrder()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock());
        var paragraph = editor.Document.GetParagraph(0);
        var deleteRevision = new RevisionInfo { Id = 1, Kind = RevisionKind.Delete };
        var insertRevision = new RevisionInfo { Id = 2, Kind = RevisionKind.Insert };
        paragraph.Inlines.Add(new RunInline("A"));
        paragraph.Inlines.Add(new RevisionStartInline(deleteRevision));
        paragraph.Inlines.Add(new RunInline("B"));
        paragraph.Inlines.Add(new RevisionStartInline(insertRevision));
        paragraph.Inlines.Add(new RunInline("C"));
        paragraph.Inlines.Add(new RevisionEndInline(RevisionKind.Insert, 2));
        paragraph.Inlines.Add(new RunInline("D"));
        paragraph.Inlines.Add(new RevisionEndInline(RevisionKind.Delete, 1));
        paragraph.Inlines.Add(new RunInline("E"));

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));

        Assert.Equal("AE", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        AssertNoRevisionMarkers(editor.Document);
    }

    [Fact]
    public async Task NestedRevisions_RejectAllRemovesInsertButKeepsDeletedContent()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock());
        var paragraph = editor.Document.GetParagraph(0);
        var deleteRevision = new RevisionInfo { Id = 1, Kind = RevisionKind.Delete };
        var insertRevision = new RevisionInfo { Id = 2, Kind = RevisionKind.Insert };
        paragraph.Inlines.Add(new RunInline("A"));
        paragraph.Inlines.Add(new RevisionStartInline(deleteRevision));
        paragraph.Inlines.Add(new RunInline("B"));
        paragraph.Inlines.Add(new RevisionStartInline(insertRevision));
        paragraph.Inlines.Add(new RunInline("C"));
        paragraph.Inlines.Add(new RevisionEndInline(RevisionKind.Insert, 2));
        paragraph.Inlines.Add(new RunInline("D"));
        paragraph.Inlines.Add(new RevisionEndInline(RevisionKind.Delete, 1));
        paragraph.Inlines.Add(new RunInline("E"));

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.RejectAll));

        Assert.Equal("ABDE", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        AssertNoRevisionMarkers(editor.Document);
    }

    [Fact]
    public async Task AcceptAll_UndoRestoresTrackedDocument()
    {
        var (editor, router, history) = CreateEditor(new ParagraphBlock("Hello"));
        editor.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 3)));
        editor.DeleteForward();
        editor.SetSelection(new TextRange(new TextPosition(0, 5), new TextPosition(0, 5)));
        editor.InsertText("!");

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.Equal("Hlo!", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        AssertNoRevisionMarkers(editor.Document);

        await history.UndoAsync();
        Assert.Equal("Hello!", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Contains(editor.Document.GetParagraph(0).Inlines, static inline => inline is RevisionStartInline);
    }

    [Fact]
    public async Task AcceptDeleteInsideComment_KeepsCommentAsEmptyAnchor()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello world"));
        editor.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 11)));
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Comments.NewComment,
            new EditorCommentInsertRequest("note")));
        var commentId = Assert.Single(editor.Document.Comments).Key;

        editor.Document.TrackChangesEnabled = true;
        editor.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 11)));
        editor.DeleteForward();
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));

        Assert.Single(editor.Document.Comments);
        var inlines = editor.Document.GetParagraph(0).Inlines;
        Assert.Contains(inlines, inline => inline is CommentRangeStartInline start && start.Id == commentId);
        Assert.Contains(inlines, inline => inline is CommentRangeEndInline end && end.Id == commentId);
        Assert.Equal("Hello 1", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task AcceptDeleteCoveringCommentReference_RemovesThread()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello world"));
        editor.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 11)));
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Comments.NewComment,
            new EditorCommentInsertRequest("note")));

        editor.Document.TrackChangesEnabled = true;
        editor.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 12)));
        editor.DeleteForward();
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));

        Assert.Empty(editor.Document.Comments);
        Assert.Equal("Hello ", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.DoesNotContain(editor.Document.GetParagraph(0).Inlines, static inline =>
            inline is CommentRangeStartInline or CommentRangeEndInline or CommentReferenceInline);
    }

    [Fact]
    public async Task DeleteTextInsideTableCell_IsTrackedAndAcceptable()
    {
        var document = new Document { TrackChangesEnabled = true };
        document.Blocks.Clear();
        var cell = new TableCell(new[] { new ParagraphBlock("abc") });
        var table = new TableBlock(new[] { new TableRow(new[] { cell }) });
        document.Blocks.Add(table);
        var (editor, router, _) = CreateEditorForDocument(document);

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 2)));
        editor.DeleteForward();
        Assert.Equal("abc", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Contains(editor.Document.GetParagraph(0).Inlines, static inline => inline is RevisionStartInline start && start.Revision.Kind == RevisionKind.Delete);

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));

        Assert.Equal("c", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    private static bool IsBold(Document document, int offset)
    {
        foreach (var run in document.GetParagraph(0).Inlines.OfType<RunInline>())
        {
            if (offset < run.Text.Length)
            {
                return run.Style?.FontWeight == DocFontWeight.Bold;
            }

            offset -= run.Text.Length;
        }

        return false;
    }

    private static void AssertNoRevisionMarkers(Document document)
    {
        for (var paragraphIndex = 0; paragraphIndex < document.ParagraphCount; paragraphIndex++)
        {
            Assert.DoesNotContain(document.GetParagraph(paragraphIndex).Inlines, static inline =>
                inline is RevisionStartInline or RevisionEndInline
                    or RevisionRangeStartInline or RevisionRangeEndInline);
        }
    }

    private static (EditorController Editor, EditorCommandRouterAdapter Router, EditorCommandHistory History)
        CreateEditor(params ParagraphBlock[] paragraphs)
    {
        var document = new Document { TrackChangesEnabled = true };
        document.Blocks.Clear();
        foreach (var paragraph in paragraphs)
        {
            document.Blocks.Add(paragraph);
        }

        if (document.Blocks.Count == 0)
        {
            document.Blocks.Add(new ParagraphBlock());
        }

        return CreateEditorForDocument(document);
    }

    private static (EditorController Editor, EditorCommandRouterAdapter Router, EditorCommandHistory History)
        CreateEditorForDocument(Document document)
    {
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        new EditorReviewCommandMap(router, editor, new EditorServices()).Register();
        return (editor, router, history);
    }
}
