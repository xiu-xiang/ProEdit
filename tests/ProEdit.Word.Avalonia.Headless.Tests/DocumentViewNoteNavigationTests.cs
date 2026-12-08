using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Avalonia;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F19 收尾：双击正文脚注/尾注引用应把注释目标交给宿主，面板可按编号选中注释。
/// </summary>
public sealed class DocumentViewNoteNavigationTests
{
    [AvaloniaFact]
    public async Task DoubleClickFootnoteReference_RaisesNoteNavigation()
    {
        var document = CreateDocument();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new FootnoteReferenceInline(1));
        document.Blocks.Add(paragraph);
        document.Footnotes[1] = new FootnoteDefinition(1);
        document.Footnotes[1].Blocks.Add(new ParagraphBlock("note"));

        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            NoteReferenceHit? captured = null;
            view.NoteReferenceInvoked += (_, hit) => captured = hit;
            await view.LoadDocumentAsync(document);
            Dispatcher.UIThread.RunJobs();

            ClickLineCenter(window, view, paragraphIndex: 1);

            var reference = Assert.IsType<NoteReferenceHit>(captured);
            Assert.True(reference.IsFootnote);
            Assert.Equal(1, reference.Id);
            Assert.Equal(new TextPosition(1, 0), reference.Position);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DoubleClickEndnoteReference_RaisesNoteNavigation()
    {
        var document = CreateDocument();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new EndnoteReferenceInline(2));
        document.Blocks.Add(paragraph);
        document.Endnotes[2] = new EndnoteDefinition(2);
        document.Endnotes[2].Blocks.Add(new ParagraphBlock("endnote"));

        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            NoteReferenceHit? captured = null;
            view.NoteReferenceInvoked += (_, hit) => captured = hit;
            await view.LoadDocumentAsync(document);
            Dispatcher.UIThread.RunJobs();

            ClickLineCenter(window, view, paragraphIndex: 1);

            var reference = Assert.IsType<NoteReferenceHit>(captured);
            Assert.False(reference.IsFootnote);
            Assert.Equal(2, reference.Id);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NotesPaneSelectNote_SelectsRequestedFootnote()
    {
        var document = CreateDocument();
        document.Footnotes[1] = new FootnoteDefinition(1);
        document.Footnotes[1].Blocks.Add(new ParagraphBlock("first"));
        document.Footnotes[2] = new FootnoteDefinition(2);
        document.Footnotes[2].Blocks.Add(new ParagraphBlock("second"));

        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            view.LoadDocument(document);
            var pane = new NotesPaneWindow(view);
            try
            {
                pane.SelectNote(NoteKind.Footnote, 2);
                Assert.Equal(2, pane.CurrentNote?.Id);
                Assert.Equal(NoteKind.Footnote, pane.CurrentNote?.Kind);
            }
            finally
            {
                pane.Close();
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static Document CreateDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("body"));
        return document;
    }

    private static void ClickLineCenter(Window window, DocumentView view, int paragraphIndex)
    {
        var line = Assert.Single(view.Layout.Lines, item => item.ParagraphIndex == paragraphIndex);
        var run = line.Runs.First(item => item.Length > 0);
        var scroll = view.EffectiveScrollOffset;
        var point = new Point(
            (line.X + run.X + run.Width / 2) * view.ZoomFactor - scroll.X,
            (line.Y + line.LineHeight / 2) * view.ZoomFactor - scroll.Y);

        for (var click = 0; click < 2; click++)
        {
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
    }
}
