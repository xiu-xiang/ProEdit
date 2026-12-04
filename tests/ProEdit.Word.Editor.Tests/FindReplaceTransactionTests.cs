using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F08 查找替换事务语义：快照逆序替换、版本守卫、正式命令入口一次撤销。
/// </summary>
public sealed class FindReplaceTransactionTests
{
    [Fact]
    public void ReplaceAll_CrossRunMatch_ReplacesWholeMatch()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("Hello ", new TextStyleProperties { FontFamily = "StartFont" }));
        paragraph.Inlines.Add(new RunInline("world", new TextStyleProperties { FontFamily = "EndFont" }));
        document.Blocks.Add(paragraph);

        var session = CreateSession(document);
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("lo wo", "LO-WO"));

        Assert.Equal(1, replaced);
        Assert.Equal("HelLO-WOrld", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_ReplacementInheritsMatchStartFormatting()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("Hello ", new TextStyleProperties { FontFamily = "StartFont" }));
        paragraph.Inlines.Add(new RunInline("world", new TextStyleProperties { FontFamily = "EndFont" }));
        document.Blocks.Add(paragraph);

        var session = CreateSession(document);
        var service = new EditorFindReplaceService(session);

        Assert.Equal(1, service.ReplaceAll(new EditorReplaceQuery("lo wo", "LO-WO")));

        var replacedRun = FindRunContaining(paragraph, "LO-WO");
        Assert.NotNull(replacedRun);
        Assert.Equal("StartFont", replacedRun!.Style?.FontFamily);
    }

    [Fact]
    public void ReplaceAll_ChineseText_ReplacesAllOccurrences()
    {
        var session = CreateSessionWithText("中文测试中文");
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("中文", "英文"));

        Assert.Equal(2, replaced);
        Assert.Equal("英文测试英文", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_EmptyQuery_ReturnsZeroWithoutChanges()
    {
        var session = CreateSessionWithText("Alpha");
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery(string.Empty, "X"));

        Assert.Equal(0, replaced);
        Assert.Equal("Alpha", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_RegexMetacharacters_TreatedLiterally()
    {
        var session = CreateSessionWithText("a^b .* ^");
        var service = new EditorFindReplaceService(session);

        Assert.Equal(2, service.ReplaceAll(new EditorReplaceQuery("^", "-")));
        Assert.Equal("a-b .* -", GetParagraphText(session, 0));

        Assert.Equal(1, service.ReplaceAll(new EditorReplaceQuery(".*", "Z")));
        Assert.Equal("a-b Z -", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_TableCells_ReplaceWithinCellsOnly()
    {
        var document = new Document();
        document.Blocks.Clear();
        var firstCell = new TableCell(new[] { new ParagraphBlock("cat") });
        var secondCell = new TableCell(new[] { new ParagraphBlock("cat") });
        var row = new TableRow(new[] { firstCell, secondCell });
        document.Blocks.Add(new TableBlock(new[] { row }));

        var session = CreateSession(document);
        var service = new EditorFindReplaceService(session);

        Assert.Equal(2, service.ReplaceAll(new EditorReplaceQuery("cat", "dog")));
        Assert.Equal("dog", GetParagraphText(session, 0));
        Assert.Equal("dog", GetParagraphText(session, 1));

        // “atca”只存在于跨单元格拼接串中，单段匹配不得命中。
        Assert.Equal(0, service.ReplaceAll(new EditorReplaceQuery("atca", "x")));
        Assert.Equal("dog", GetParagraphText(session, 0));
        Assert.Equal("dog", GetParagraphText(session, 1));
    }

    [Fact]
    public void ReplaceAll_MatchCase_RespectsCase()
    {
        var session = CreateSessionWithText("Alpha alpha ALPHA");
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("alpha", "x", MatchCase: true));

        Assert.Equal(1, replaced);
        Assert.Equal("Alpha x ALPHA", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_WholeWord_SkipsEmbeddedMatches()
    {
        var session = CreateSessionWithText("cat concatenate cat");
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("cat", "dog", WholeWord: true));

        Assert.Equal(2, replaced);
        Assert.Equal("dog concatenate dog", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_ReplacementContainingSearchText_DoesNotReReplace()
    {
        var session = CreateSessionWithText("cat cat");
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("cat", "cats"));

        Assert.Equal(2, replaced);
        Assert.Equal("cats cats", GetParagraphText(session, 0));
    }

    [Fact]
    public void ReplaceAll_ReplacementContainsLineBreak_ReturnsZero()
    {
        var session = CreateSessionWithText("cat cat");
        var service = new EditorFindReplaceService(session);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("cat", "a\nb"));

        Assert.Equal(0, replaced);
        Assert.Equal("cat cat", GetParagraphText(session, 0));
        Assert.Equal(1, session.Document.ParagraphCount);
    }

    [Fact]
    public void ReplaceAll_StaleRevision_ReturnsZeroAndLeavesDocument()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);
        var service = new EditorFindReplaceService(session, history);
        var staleRevision = history.Revision;

        history.ExecuteWithHistory(session, new InsertTextCommand("!"), () => session.InsertText("!"));
        Assert.NotEqual(staleRevision, history.Revision);

        var replaced = service.ReplaceAll(new EditorReplaceQuery("Alpha", "Beta"), staleRevision);

        Assert.Equal(0, replaced);
        Assert.Equal("Alpha!", GetParagraphText(session, 0));
    }

    [Fact]
    public void TryFindNext_StaleRevision_DoesNotMoveSelection()
    {
        var session = CreateSessionWithText("Alpha beta");
        var history = new EditorCommandHistory(session);
        var service = new EditorFindReplaceService(session, history);
        var staleRevision = history.Revision;

        history.ExecuteWithHistory(session, new InsertTextCommand("!"), () => session.InsertText("!"));
        session.SetSelection(new TextRange(new TextPosition(0, 6), new TextPosition(0, 6)));
        var selectionBefore = session.Selection;

        var found = service.TryFindNext(new EditorFindQuery("Alpha"), staleRevision, out _);

        Assert.False(found);
        Assert.Equal(selectionBefore, session.Selection);
    }

    [Fact]
    public void TryReplaceNext_StaleRevision_DoesNotModifyDocument()
    {
        var session = CreateSessionWithText("Alpha");
        var history = new EditorCommandHistory(session);
        var service = new EditorFindReplaceService(session, history);
        var staleRevision = history.Revision;

        history.ExecuteWithHistory(session, new InsertTextCommand("!"), () => session.InsertText("!"));

        var replaced = service.TryReplaceNext(new EditorReplaceQuery("Alpha", "Beta"), staleRevision, out _);

        Assert.False(replaced);
        Assert.Equal("Alpha!", GetParagraphText(session, 0));
    }

    [Fact]
    public async Task ReplaceAll_ThroughCommandRoute_UndoRestoresAllInOneStep()
    {
        var session = CreateSessionWithText("cat cat");
        var history = new EditorCommandHistory(session);
        var dispatcher = new EditorCommandDispatcher { History = history };
        var router = new EditorCommandRouterAdapter(dispatcher, session);
        var service = new EditorFindReplaceService(session, history);
        var services = new EditorServices();
        services.Register<IFindReplaceService>(service);

        var commandMap = new EditorHomeCommandMap(
            router,
            session,
            services,
            findReplaceService: service);
        commandMap.Register();

        var executed = await router.ExecuteAsync(
            EditorHomeCommandIds.Editing.ReplaceAll,
            new EditorReplaceQuery("cat", "dog"));

        Assert.True(executed);
        Assert.Equal("dog dog", GetParagraphText(session, 0));

        await history.UndoAsync();

        Assert.Equal("cat cat", GetParagraphText(session, 0));
        Assert.False(history.CanUndo);
        Assert.True(history.CanRedo);
    }

    private static EditorController CreateSessionWithText(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock());

        var session = CreateSession(document);
        session.InsertText(text);
        session.SetSelection(new TextRange(new TextPosition(0, text.Length), new TextPosition(0, text.Length)));
        return session;
    }

    private static EditorController CreateSession(Document document)
    {
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        return session;
    }

    private static string GetParagraphText(EditorController session, int index)
    {
        return DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(index));
    }

    private static RunInline? FindRunContaining(ParagraphBlock paragraph, string text)
    {
        foreach (var inline in paragraph.Inlines)
        {
            if (inline is RunInline run && run.GetText().Contains(text, StringComparison.Ordinal))
            {
                return run;
            }
        }

        return null;
    }

    private sealed class InsertTextCommand(string text) : IEditorUndoableCommand
    {
        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session) => session.InsertText(text);
    }
}
