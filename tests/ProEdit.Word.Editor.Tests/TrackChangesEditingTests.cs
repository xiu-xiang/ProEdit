using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class TrackChangesEditingTests
{
    [Fact]
    public void InsertText_WithTrackChanges_AddsRevisionMarkers()
    {
        var document = new Document { TrackChangesEnabled = true };
        var session = new EditorController(new EditorTestTextMeasurer(), document);

        session.InsertText("Hello");

        var paragraph = document.GetParagraph(0);
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Contains(paragraph.Inlines, inline => inline is RevisionStartInline start && start.Revision.Kind == RevisionKind.Insert);
        Assert.Contains(paragraph.Inlines, inline => inline is RevisionEndInline end && end.Kind == RevisionKind.Insert);

        var run = paragraph.Inlines.OfType<RunInline>().Single();
        Assert.Equal("Hello", run.GetText());

        var revision = Assert.Single(document.Revisions.Timeline);
        Assert.Equal(RevisionKind.Insert, revision.Kind);
        Assert.True(revision.Id.HasValue);
    }

    [Fact]
    public void Backspace_WithTrackChanges_WrapsDeletionRange()
    {
        var document = new Document();
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.InsertText("Hello");
        document.TrackChangesEnabled = true;

        session.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 1)));
        session.Backspace();

        var paragraph = document.GetParagraph(0);
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Contains(paragraph.Inlines, inline => inline is RevisionStartInline start && start.Revision.Kind == RevisionKind.Delete);
        Assert.Contains(paragraph.Inlines, inline => inline is RevisionEndInline end && end.Kind == RevisionKind.Delete);

        var revision = Assert.Single(document.Revisions.Timeline);
        Assert.Equal(RevisionKind.Delete, revision.Kind);
    }

    [Fact]
    public void ConsecutiveTyping_SameAuthor_MergesIntoOneRevision()
    {
        var document = new Document { TrackChangesEnabled = true, RevisionAuthorOverride = "Alice" };
        var session = new EditorController(new EditorTestTextMeasurer(), document);

        session.InsertText("a");
        session.InsertText("b");
        session.InsertText("c");

        var paragraph = document.GetParagraph(0);
        Assert.Equal("abc", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Single(document.Revisions.Timeline);
        Assert.Single(paragraph.Inlines.OfType<RevisionStartInline>());
        Assert.Single(paragraph.Inlines.OfType<RevisionEndInline>());
    }

    [Fact]
    public void ConsecutiveTyping_DifferentAuthor_StartsNewRevision()
    {
        var document = new Document { TrackChangesEnabled = true, RevisionAuthorOverride = "Alice" };
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.InsertText("a");

        document.RevisionAuthorOverride = "Bob";
        session.InsertText("b");

        var paragraph = document.GetParagraph(0);
        Assert.Equal("ab", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Equal(2, document.Revisions.Timeline.Count);
        Assert.Equal(2, paragraph.Inlines.OfType<RevisionStartInline>().Count());
        Assert.Equal("Bob", document.Revisions.Timeline[^1].Author);
    }

    [Fact]
    public void TypingAtLeftBoundary_MergesWithExistingInsertion()
    {
        var document = new Document { TrackChangesEnabled = true, RevisionAuthorOverride = "Alice" };
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.InsertText("bc");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        session.InsertText("a");

        var paragraph = document.GetParagraph(0);
        Assert.Equal("abc", DocumentEditHelpers.GetParagraphText(paragraph));
        Assert.Single(document.Revisions.Timeline);
        Assert.Single(paragraph.Inlines.OfType<RevisionStartInline>());
    }
}
