using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 字素边界编辑测试：代理对、组合附加符与 ZWJ 序列不得被删除或移动截断。
/// </summary>
public sealed class GraphemeEditingTests
{
    [Fact]
    public void Backspace_RemovesWholeSurrogatePair()
    {
        var session = CreateSessionWithText("A😀");
        session.SetSelection(new TextRange(new TextPosition(0, 3), new TextPosition(0, 3)));

        session.Backspace();

        Assert.Equal("A", GetParagraphText(session, 0));
        Assert.Equal(1, session.Caret.Offset);
    }

    [Fact]
    public void Backspace_RemovesCombiningSequence()
    {
        var session = CreateSessionWithText("e\u0301x");
        session.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(0, 2)));

        session.Backspace();

        Assert.Equal("x", GetParagraphText(session, 0));
        Assert.Equal(0, session.Caret.Offset);
    }

    [Fact]
    public void Backspace_RemovesWholeZwjSequence()
    {
        const string family = "👨\u200D👩\u200D👧";
        var session = CreateSessionWithText(family + "X");
        session.SetSelection(new TextRange(new TextPosition(0, family.Length), new TextPosition(0, family.Length)));

        session.Backspace();

        Assert.Equal("X", GetParagraphText(session, 0));
        Assert.Equal(0, session.Caret.Offset);
    }

    [Fact]
    public void DeleteForward_RemovesWholeSurrogatePair()
    {
        var session = CreateSessionWithText("😀B");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        session.DeleteForward();

        Assert.Equal("B", GetParagraphText(session, 0));
        Assert.Equal(0, session.Caret.Offset);
    }

    [Fact]
    public void MoveLeftAndRight_JumpWholeSurrogatePair()
    {
        var session = CreateSessionWithText("A😀B");
        session.SetSelection(new TextRange(new TextPosition(0, 3), new TextPosition(0, 3)));

        session.MoveLeft(false);
        Assert.Equal(1, session.Caret.Offset);

        session.MoveRight(false);
        Assert.Equal(3, session.Caret.Offset);
    }

    [Fact]
    public async Task BackspaceCommand_UndoRestoresWholeGrapheme()
    {
        var session = CreateSessionWithText("A😀");
        session.SetSelection(new TextRange(new TextPosition(0, 3), new TextPosition(0, 3)));
        var dispatcher = new EditorCommandDispatcher();
        new BasicEditingModule().Register(new EditorModuleContext(new EditorServices(), dispatcher));
        var history = new EditorCommandHistory(session);
        dispatcher.History = history;

        dispatcher.Dispatch(new BackspaceCommand(), session);
        Assert.Equal("A", GetParagraphText(session, 0));

        await history.UndoAsync();
        Assert.Equal("A😀", GetParagraphText(session, 0));
    }

    [Fact]
    public void ClickInsideSurrogatePair_PlacesCaretOnBoundary()
    {
        var session = CreateSessionWithText("😀B");
        Assert.True(session.TryGetCaretPoint(new TextPosition(0, 0), out var start, out _));
        Assert.True(session.TryGetCaretPoint(new TextPosition(0, 2), out var afterEmoji, out _));

        session.SetCaretFromPoint((start.X + afterEmoji.X) / 2f, start.Y, false);

        var offset = session.Caret.Offset;
        Assert.True(offset is 0 or 2, $"caret offset {offset} 落在代理对内部");
    }

    [Fact]
    public void Navigator_ReturnsStableBoundaries()
    {
        const string text = "a😀e\u0301";

        Assert.Equal(1, GraphemeNavigator.NextBoundary(text, 0));
        Assert.Equal(3, GraphemeNavigator.NextBoundary(text, 1));
        Assert.Equal(5, GraphemeNavigator.NextBoundary(text, 3));
        Assert.Equal(5, GraphemeNavigator.NextBoundary(text, 5));

        Assert.Equal(3, GraphemeNavigator.PreviousBoundary(text, 5));
        Assert.Equal(1, GraphemeNavigator.PreviousBoundary(text, 3));
        Assert.Equal(0, GraphemeNavigator.PreviousBoundary(text, 1));
    }

    private static EditorController CreateSessionWithText(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock());

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.InsertText(text);
        session.UpdateLayout(800, 600);
        return session;
    }

    private static string GetParagraphText(EditorController session, int index)
    {
        return DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(index));
    }
}
