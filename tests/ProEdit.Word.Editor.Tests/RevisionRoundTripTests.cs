using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class RevisionRoundTripTests
{
    [Fact]
    public void InsertAndDelete_ExportReimport_PreservesAuthorsAndAcceptance()
    {
        var document = CreateTrackedDocument("Hello");
        var editor = CreateEditor(document);
        document.RevisionAuthorOverride = "Alice";
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        editor.InsertText("A");

        document.RevisionAuthorOverride = "Bob";
        editor.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(0, 4)));
        editor.DeleteForward();
        Assert.Equal("AHello", DocumentEditHelpers.GetParagraphText(document.GetParagraph(0)));

        var reopened = SaveAndReopen(document);

        var insert = Assert.Single(reopened.Revisions.Timeline, static revision => revision.Kind == RevisionKind.Insert);
        var delete = Assert.Single(reopened.Revisions.Timeline, static revision => revision.Kind == RevisionKind.Delete);
        Assert.Equal("Alice", insert.Author);
        Assert.Equal("Bob", delete.Author);
        Assert.NotNull(insert.Date);
        Assert.NotNull(delete.Date);

        var (reopenedEditor, router, _) = CreateEditorWithCommands(reopened);
        Assert.True(router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll).GetAwaiter().GetResult());
        Assert.Equal("AHlo", DocumentEditHelpers.GetParagraphText(reopenedEditor.Document.GetParagraph(0)));
    }

    [Fact]
    public void RejectAfterReimport_RestoresOriginalText()
    {
        var document = CreateTrackedDocument("Hello");
        var editor = CreateEditor(document);
        editor.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 3)));
        editor.DeleteForward();

        var reopened = SaveAndReopen(document);
        var (reopenedEditor, router, _) = CreateEditorWithCommands(reopened);
        Assert.True(router.ExecuteAsync(EditorReviewCommandIds.Changes.RejectAll).GetAwaiter().GetResult());

        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(reopenedEditor.Document.GetParagraph(0)));
    }

    [Fact]
    public void FormatChange_ExportReimport_KeepsTextAndCurrentFormatting()
    {
        var document = CreateTrackedDocument("Hello");
        var editor = CreateEditor(document);
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        var formatter = new EditorTextFormattingApplier(editor);
        Assert.True(formatter.Apply(static style => style.FontWeight = DocFontWeight.Bold));
        Assert.Contains(document.Revisions.Timeline, static revision => revision.Kind == RevisionKind.FormatChange);

        var reopened = SaveAndReopen(document);

        var paragraph = reopened.GetParagraph(0);
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(paragraph));
        var run = Assert.Single(paragraph.Inlines.OfType<RunInline>());
        Assert.Equal(DocFontWeight.Bold, run.Style?.FontWeight);
        // 格式修订尚无 rPrChange 写回，重开后不再带修订标记。
        Assert.DoesNotContain(paragraph.Inlines, static inline => inline is RevisionStartInline or RevisionEndInline);
        Assert.DoesNotContain(reopened.Revisions.Timeline, static revision => revision.Kind == RevisionKind.FormatChange);
    }

    private static Document CreateTrackedDocument(string text)
    {
        var document = new Document { TrackChangesEnabled = true };
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        return document;
    }

    private static EditorController CreateEditor(Document document)
    {
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        return editor;
    }

    private static Document SaveAndReopen(Document document)
    {
        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        using var input = new MemoryStream(stream.ToArray());
        return new DocxImporter().Load(input);
    }

    private static (EditorController Editor, EditorCommandRouterAdapter Router, EditorCommandHistory History)
        CreateEditorWithCommands(Document document)
    {
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        new EditorReviewCommandMap(router, editor, new EditorServices()).Register();
        return (editor, router, history);
    }
}
