using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class CommentAnchorRoundTripTests
{
    [Fact]
    public async Task InsertBeforeComment_KeepsRangeOnOriginalText()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello world"));
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 6), new TextPosition(0, 11));

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        editor.InsertText("X");

        Assert.Equal("XHello world1", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Equal("world", GetCommentText(editor.Document, commentId));
    }

    [Fact]
    public async Task DeleteInsideComment_KeepsCommentAndShrinksRange()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello world"));
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 6), new TextPosition(0, 11));

        editor.SetSelection(new TextRange(new TextPosition(0, 7), new TextPosition(0, 9)));
        editor.DeleteForward();

        Assert.Single(editor.Document.Comments);
        Assert.Equal("Hello wld1", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Equal("wld", GetCommentText(editor.Document, commentId));
    }

    [Fact]
    public async Task DeleteWholeCommentedText_KeepsEmptyAnchor()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello world"));
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 6), new TextPosition(0, 11));

        editor.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 11)));
        editor.DeleteForward();

        Assert.Single(editor.Document.Comments);
        Assert.Equal("Hello 1", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Equal(string.Empty, GetCommentText(editor.Document, commentId));
    }

    [Fact]
    public async Task DeleteCommentReference_RemovesThreadAndUndoRestoresIt()
    {
        var (editor, router, history) = CreateEditor(new ParagraphBlock("Hello world"));
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 6), new TextPosition(0, 11));
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Comments.ReplyComment, commentId));
        Assert.Equal(2, editor.Document.Comments.Count);

        editor.SetSelection(new TextRange(new TextPosition(0, 11), new TextPosition(0, 12)));
        history.ExecuteWithHistory(editor, new DeleteForwardCommand(), editor.DeleteForward);

        Assert.Empty(editor.Document.Comments);
        Assert.DoesNotContain(editor.Document.GetParagraph(0).Inlines, static inline =>
            inline is CommentRangeStartInline or CommentRangeEndInline or CommentReferenceInline);
        Assert.Equal("Hello world", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));

        await history.UndoAsync();
        Assert.Equal(2, editor.Document.Comments.Count);
        Assert.Equal("Hello world1", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Equal("world", GetCommentText(editor.Document, commentId));
    }

    [Fact]
    public async Task DeleteReferenceOfEmptyComment_RemovesThreadWithoutThrowing()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock());
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 0), new TextPosition(0, 0));
        Assert.Equal("1", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 1)));
        editor.DeleteForward();

        Assert.Empty(editor.Document.Comments);
        Assert.Equal(string.Empty, DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task CrossParagraphDeletion_KeepsCommentRangeAndUndoRestoresParagraphs()
    {
        var (editor, router, history) = CreateEditor(
            new ParagraphBlock("Hello"),
            new ParagraphBlock("world"));
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 2), new TextPosition(1, 3));
        Assert.Equal("llo\nwor", GetCommentText(editor.Document, commentId));

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(1, 2)));
        history.ExecuteWithHistory(editor, new DeleteForwardCommand(), editor.DeleteForward);

        Assert.Equal(1, editor.Document.ParagraphCount);
        Assert.Single(editor.Document.Comments);
        // 起始段被整体删除后，仅保留结束段中仍处于批注范围的内容。
        Assert.Equal("r", GetCommentText(editor.Document, commentId));

        await history.UndoAsync();
        Assert.Equal(2, editor.Document.ParagraphCount);
        Assert.Equal("llo\nwor", GetCommentText(editor.Document, commentId));
    }

    [Fact]
    public async Task ReplyResolveAndUndo_RestoresThreadState()
    {
        var (editor, router, history) = CreateEditor(new ParagraphBlock("Hello world"));
        var commentId = await InsertCommentAsync(editor, router, new TextPosition(0, 6), new TextPosition(0, 11));

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Comments.ReplyComment, commentId));
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Comments.ResolveComment, commentId));
        var root = editor.Document.Comments[commentId];
        Assert.True(root.IsResolved);
        Assert.Equal(2, editor.Document.Comments.Count);

        await history.UndoAsync();
        Assert.False(editor.Document.Comments[commentId].IsResolved);

        await history.UndoAsync();
        Assert.Single(editor.Document.Comments);

        await history.UndoAsync();
        Assert.Empty(editor.Document.Comments);
        Assert.DoesNotContain(editor.Document.GetParagraph(0).Inlines, static inline =>
            inline is CommentRangeStartInline or CommentRangeEndInline or CommentReferenceInline);
    }

    [Fact]
    public async Task CommentThread_RoundTripPreservesAuthorThreadResolvedAndAnchor()
    {
        var (editor, router, _) = CreateEditor(new ParagraphBlock("Hello world"));
        var commentId = await InsertCommentAsync(
            editor,
            router,
            new TextPosition(0, 6),
            new TextPosition(0, 11),
            new EditorCommentInsertRequest("Please review", "Alice"));
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Comments.ReplyComment, commentId));
        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Comments.ResolveComment, commentId));

        using var stream = new MemoryStream();
        new DocxExporter().Save(editor.Document, stream);
        using var input = new MemoryStream(stream.ToArray());
        var reopened = new DocxImporter().Load(input);

        Assert.Equal(2, reopened.Comments.Count);
        var root = reopened.Comments[commentId];
        Assert.Equal("Alice", root.Author);
        Assert.NotNull(root.Date);
        Assert.True(root.IsResolved);
        Assert.Null(root.ParentId);

        var reply = Assert.Single(reopened.Comments.Values, definition => definition.ParentId == commentId);
        Assert.Equal(root.ThreadId, reply.ThreadId);
        Assert.Equal("world", GetCommentText(reopened, commentId));
    }

    private static async Task<int> InsertCommentAsync(
        EditorController editor,
        EditorCommandRouterAdapter router,
        TextPosition start,
        TextPosition end,
        EditorCommentInsertRequest? request = null)
    {
        editor.SetSelection(new TextRange(start, end));
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Comments.NewComment,
            request ?? new EditorCommentInsertRequest("Comment")));
        return Assert.Single(editor.Document.Comments).Key;
    }

    private static string GetCommentText(Document document, int commentId)
    {
        var endpoints = FindCommentEndpoints(document, commentId);
        if (endpoints is null)
        {
            return "<missing>";
        }

        var (start, end) = endpoints.Value;
        if (start.ParagraphIndex == end.ParagraphIndex)
        {
            var text = DocumentEditHelpers.GetParagraphText(document.GetParagraph(start.ParagraphIndex));
            return text.Substring(start.Offset, end.Offset - start.Offset);
        }

        var builder = new StringBuilder();
        var first = DocumentEditHelpers.GetParagraphText(document.GetParagraph(start.ParagraphIndex));
        builder.Append(first, start.Offset, first.Length - start.Offset);
        for (var index = start.ParagraphIndex + 1; index < end.ParagraphIndex; index++)
        {
            builder.Append('\n');
            builder.Append(DocumentEditHelpers.GetParagraphText(document.GetParagraph(index)));
        }

        builder.Append('\n');
        var last = DocumentEditHelpers.GetParagraphText(document.GetParagraph(end.ParagraphIndex));
        builder.Append(last, 0, end.Offset);
        return builder.ToString();
    }

    private static (TextPosition Start, TextPosition End)? FindCommentEndpoints(Document document, int commentId)
    {
        TextPosition? start = null;
        for (var paragraphIndex = 0; paragraphIndex < document.ParagraphCount; paragraphIndex++)
        {
            var paragraph = document.GetParagraph(paragraphIndex);
            var offset = 0;
            foreach (var inline in paragraph.Inlines)
            {
                switch (inline)
                {
                    case CommentRangeStartInline commentStart when commentStart.Id == commentId:
                        start ??= new TextPosition(paragraphIndex, offset);
                        break;
                    case CommentRangeEndInline commentEnd when commentEnd.Id == commentId:
                        if (start is { } startPosition)
                        {
                            return (startPosition, new TextPosition(paragraphIndex, offset));
                        }

                        break;
                }

                offset += DocumentEditHelpers.GetInlineLength(inline);
            }
        }

        return start is { } onlyStart ? (onlyStart, onlyStart) : null;
    }

    private static (EditorController Editor, EditorCommandRouterAdapter Router, EditorCommandHistory History)
        CreateEditor(params ParagraphBlock[] paragraphs)
    {
        var document = new Document();
        document.Blocks.Clear();
        foreach (var paragraph in paragraphs)
        {
            document.Blocks.Add(paragraph);
        }

        if (document.Blocks.Count == 0)
        {
            document.Blocks.Add(new ParagraphBlock());
        }

        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        new EditorReviewCommandMap(router, editor, new EditorServices()).Register();
        return (editor, router, history);
    }
}
