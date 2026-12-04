using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 字符格式三态、空选区待定属性与跨段格式范围测试。
/// </summary>
public sealed class FormattingRangeTests
{
    [Fact]
    public async Task MixedBold_IsReportedAsMixed_ThenUnifiedAndUndoRestoresMixed()
    {
        var (session, applier, state, history) = CreateSession("abc");

        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 1)));
        ApplyWithHistory(history, session, applier, style => style.FontWeight = DocFontWeight.Bold);

        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 3)));
        var mixed = state.GetSnapshot().Bold;
        Assert.True(mixed.IsMixed);
        Assert.False(mixed.HasValue);

        ApplyWithHistory(history, session, applier, style => style.FontWeight = DocFontWeight.Bold);

        var uniform = state.GetSnapshot().Bold;
        Assert.True(uniform.HasValue);
        Assert.True(uniform.Value);

        await history.UndoAsync();

        var restored = state.GetSnapshot().Bold;
        Assert.True(restored.IsMixed);
    }

    [Fact]
    public void CollapsedSelectionFontSize_DoesNotChangeExistingText_AndAppliesToNextTyping()
    {
        var (session, applier, state, _) = CreateSession("abc");
        session.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(0, 2)));

        Assert.True(applier.Apply(style => style.FontSize = 30f));

        var paragraph = session.Document.GetParagraph(0);
        Assert.Equal("abc", DocumentEditHelpers.GetParagraphText(paragraph));

        var pending = state.GetSnapshot().FontSize;
        Assert.True(pending.HasValue);
        Assert.Equal(30f, pending.Value);

        session.InsertText("X");

        Assert.Equal("abXc", DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(0)));
        Assert.Equal(30f, StyleAt(session.Document.GetParagraph(0), 2)?.FontSize);
        Assert.Null(StyleAt(session.Document.GetParagraph(0), 0)?.FontSize);
        Assert.Null(StyleAt(session.Document.GetParagraph(0), 3)?.FontSize);
    }

    [Fact]
    public void PendingTypingStyle_IsClearedWhenCaretMoves()
    {
        var (session, applier, _, _) = CreateSession("abc");
        session.SetSelection(new TextRange(new TextPosition(0, 1), new TextPosition(0, 1)));
        applier.Apply(style => style.FontSize = 20f);
        Assert.NotNull(session.PendingTypingStyle);

        session.MoveLeft(false);

        Assert.Null(session.PendingTypingStyle);
    }

    [Fact]
    public void RangeAcrossParagraphs_AppliesOnlyCoveredCharacters()
    {
        var (session, applier, _, _) = CreateSession("abc", "def");
        session.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(1, 2)));

        applier.Apply(style => style.FontStyle = DocFontStyle.Italic);

        var first = session.Document.GetParagraph(0);
        var second = session.Document.GetParagraph(1);
        Assert.Null(StyleAt(first, 0)?.FontStyle);
        Assert.Equal(DocFontStyle.Italic, StyleAt(first, 2)?.FontStyle);
        Assert.Equal(DocFontStyle.Italic, StyleAt(second, 0)?.FontStyle);
        Assert.Null(StyleAt(second, 2)?.FontStyle);
    }

    [Fact]
    public void UniformFormatting_MergesAdjacentEquivalentRuns()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("a"));
        paragraph.Inlines.Add(new RunInline("b"));
        paragraph.Inlines.Add(new RunInline("c"));
        document.Blocks.Add(paragraph);

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var applier = new EditorTextFormattingApplier(session);

        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 3)));
        applier.Apply(style => style.FontWeight = DocFontWeight.Bold);

        Assert.Single(paragraph.Inlines);
        Assert.Equal("abc", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    private static void ApplyWithHistory(
        EditorCommandHistory history,
        IEditorMutableSession session,
        EditorTextFormattingApplier applier,
        Action<TextStyleProperties> apply)
    {
        history.ExecuteWithHistory(
            session,
            new TestUndoableCommand(),
            () => applier.Apply(apply));
    }

    private static TextStyleProperties? StyleAt(ParagraphBlock paragraph, int offset)
    {
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            if (inline is RunInline run && offset >= position && offset < position + length)
            {
                return run.Style;
            }

            position += length;
        }

        return null;
    }

    private static (EditorController Session, EditorTextFormattingApplier Applier, EditorFormattingStateAdapter State, EditorCommandHistory History)
        CreateSession(params string[] paragraphs)
    {
        var document = new Document();
        document.Blocks.Clear();
        foreach (var text in paragraphs)
        {
            var paragraph = new ParagraphBlock();
            paragraph.Text = text;
            document.Blocks.Add(paragraph);
        }

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var applier = new EditorTextFormattingApplier(session);
        var state = new EditorFormattingStateAdapter(session);
        var history = new EditorCommandHistory(session);
        return (session, applier, state, history);
    }

    private sealed class TestUndoableCommand : IEditorUndoableCommand
    {
        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session)
        {
        }
    }
}
