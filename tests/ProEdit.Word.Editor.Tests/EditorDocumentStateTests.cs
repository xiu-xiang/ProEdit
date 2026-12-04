using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 文档内容状态测试：脏标记、保存点、撤销回到保存点，以及修订号只增不减。
/// </summary>
public sealed class EditorDocumentStateTests
{
    [Fact]
    public void NewHistory_IsClean()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        Assert.False(history.IsDirty);
        Assert.Equal(0, history.Revision);
        Assert.Equal(1, history.ContentStateId);
    }

    [Fact]
    public void MarkDirty_MakesCleanDocumentDirty()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        Assert.False(history.IsDirty);

        history.MarkDirty();
        Assert.True(history.IsDirty);

        history.MarkSaved();
        Assert.False(history.IsDirty);
    }

    [Fact]
    public async Task EditMarksDirty_AndMarkSavedClearsIt()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);
        var initialState = history.ContentStateId;

        history.ExecuteWithHistory(session, new InsertTextCommand("!"), () => session.InsertText("!"));

        Assert.True(history.IsDirty);
        Assert.NotEqual(initialState, history.ContentStateId);
        Assert.Equal(1, history.Revision);

        history.MarkSaved();
        Assert.False(history.IsDirty);

        await Task.CompletedTask;
    }

    [Fact]
    public async Task UndoToSavedPoint_ClearsDirty_AndRedoReappliesDirty()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () => session.InsertText("A"));
        history.MarkSaved();
        Assert.False(history.IsDirty);

        history.ExecuteWithHistory(session, new InsertTextCommand("B"), () => session.InsertText("B"));
        Assert.True(history.IsDirty);

        await history.UndoAsync();
        Assert.False(history.IsDirty);
        Assert.Equal("AlphaA", GetParagraphText(session, 0));

        await history.RedoAsync();
        Assert.True(history.IsDirty);
        Assert.Equal("AlphaAB", GetParagraphText(session, 0));
    }

    [Fact]
    public async Task MarkSavedSnapshot_LeavesLaterEditDirty()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);
        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () => session.InsertText("A"));
        var savingState = history.ContentStateId;
        // 模拟后台写入期间又输入了一个字符。
        history.ExecuteWithHistory(session, new InsertTextCommand("B"), () => session.InsertText("B"));
        history.MarkSaved(savingState);

        Assert.True(history.IsDirty);
        await history.UndoAsync();
        Assert.False(history.IsDirty);
    }

    [Fact]
    public async Task UndoPastSavedPoint_IsDirty_RedoBackIsClean()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () => session.InsertText("A"));
        history.MarkSaved();

        await history.UndoAsync();
        Assert.True(history.IsDirty);

        await history.RedoAsync();
        Assert.False(history.IsDirty);
    }

    [Fact]
    public void Revision_StrictlyIncreases_EvenWhenReturningToSameState()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () => session.InsertText("A"));
        var firstRevision = history.Revision;
        var firstState = history.ContentStateId;

        var undo = history.UndoAsync();
        undo.GetAwaiter().GetResult();
        var secondRevision = history.Revision;
        Assert.True(secondRevision > firstRevision);

        var redo = history.RedoAsync();
        redo.GetAwaiter().GetResult();
        Assert.True(history.Revision > secondRevision);
        Assert.Equal(firstState, history.ContentStateId);
    }

    [Fact]
    public void FailedTransaction_DoesNotChangeStateOrRevision()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);
        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () => session.InsertText("A"));
        var stateId = history.ContentStateId;
        var revision = history.Revision;

        Assert.Throws<InvalidOperationException>(() =>
            history.ExecuteWithHistory(session, new InsertTextCommand("B"), () =>
            {
                session.InsertText("B");
                throw new InvalidOperationException("失败");
            }));

        Assert.Equal(stateId, history.ContentStateId);
        Assert.Equal(revision, history.Revision);
        Assert.True(history.IsDirty);
    }

    [Fact]
    public void NestedTransaction_AdvancesStateOnce()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);
        var before = history.ContentStateId;

        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () =>
        {
            session.InsertText("A");
            history.ExecuteWithHistory(session, new InsertTextCommand("B"), () => session.InsertText("B"));
        });

        Assert.Equal(before + 1, history.ContentStateId);
        Assert.Equal(1, history.Revision);
    }

    private static EditorController CreateSessionWithText(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock());

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.InsertText(text);
        session.SetSelection(new TextRange(new TextPosition(0, text.Length), new TextPosition(0, text.Length)));
        session.UpdateLayout(800, 600);
        return session;
    }

    private static string GetParagraphText(EditorController session, int index)
    {
        return DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(index));
    }
}
