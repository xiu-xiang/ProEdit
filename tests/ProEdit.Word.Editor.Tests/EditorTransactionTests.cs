using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 编辑事务语义测试：异常回滚、嵌套命令合并、撤销失败保留历史栈。
/// </summary>
public sealed class EditorTransactionTests
{
    [Fact]
    public void ExecuteWithHistory_WhenExecuteThrows_RestoresDocumentAndSkipsHistory()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            history.ExecuteWithHistory(session, new InsertTextCommand("Beta"), () =>
            {
                session.InsertText("Beta");
                throw new InvalidOperationException("命令中途失败");
            }));

        Assert.Equal("命令中途失败", ex.Message);
        Assert.Equal("Alpha", GetParagraphText(session, 0));
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(0, history.Version);
    }

    [Fact]
    public async Task ExecuteWithHistory_WhenExecuteThrows_KeepsRedoStack()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        history.ExecuteWithHistory(session, new InsertTextCommand("!"), () => session.InsertText("!"));
        await history.UndoAsync();

        Assert.True(history.CanRedo);

        Assert.Throws<InvalidOperationException>(() =>
            history.ExecuteWithHistory(session, new InsertTextCommand("X"), () =>
            {
                session.InsertText("X");
                throw new InvalidOperationException("失败");
            }));

        Assert.Equal("Alpha", GetParagraphText(session, 0));
        Assert.True(history.CanRedo);
        Assert.False(history.CanUndo);
    }

    [Fact]
    public async Task NestedExecuteWithHistory_ProducesSingleUndoEntry()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        history.ExecuteWithHistory(session, new InsertTextCommand("A"), () =>
        {
            session.InsertText("A");
            history.ExecuteWithHistory(session, new InsertTextCommand("B"), () => session.InsertText("B"));
            session.InsertText("C");
        });

        Assert.Equal("AlphaABC", GetParagraphText(session, 0));
        Assert.True(history.CanUndo);

        await history.UndoAsync();

        Assert.Equal("Alpha", GetParagraphText(session, 0));
        Assert.False(history.CanUndo);
        Assert.True(history.CanRedo);

        await history.RedoAsync();

        Assert.Equal("AlphaABC", GetParagraphText(session, 0));
    }

    [Fact]
    public void NestedCommandFailure_RollsBackWholeTransaction()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        Assert.Throws<InvalidOperationException>(() =>
            history.ExecuteWithHistory(session, new InsertTextCommand("A"), () =>
            {
                session.InsertText("A");
                history.ExecuteWithHistory(session, new InsertTextCommand("B"), () => throw new InvalidOperationException("子命令失败"));
            }));

        Assert.Equal("Alpha", GetParagraphText(session, 0));
        Assert.False(history.CanUndo);
    }

    [Fact]
    public void FailedTransactionInsideBatchEdit_RestoresTextAndLeavesNoHistory()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);

        using (session.BeginBatchEdit())
        {
            Assert.Throws<InvalidOperationException>(() =>
                history.ExecuteWithHistory(session, new InsertTextCommand("B"), () =>
                {
                    session.InsertText("B");
                    throw new InvalidOperationException("批处理内失败");
                }));
        }

        Assert.Equal("Alpha", GetParagraphText(session, 0));
        Assert.False(history.CanUndo);
    }

    [Fact]
    public async Task UndoAndRedo_WorkOnRealCommandsDispatchedThroughHistory()
    {
        var session = CreateSessionWithText("Alpha");
        var dispatcher = new EditorCommandDispatcher();
        new BasicEditingModule().Register(new EditorModuleContext(new EditorServices(), dispatcher));
        var history = new EditorCommandHistory(session);
        dispatcher.History = history;

        dispatcher.Dispatch(new InsertTextCommand("!"), session);

        Assert.Equal("Alpha!", GetParagraphText(session, 0));

        await history.UndoAsync();
        Assert.Equal("Alpha", GetParagraphText(session, 0));

        await history.RedoAsync();
        Assert.Equal("Alpha!", GetParagraphText(session, 0));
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
