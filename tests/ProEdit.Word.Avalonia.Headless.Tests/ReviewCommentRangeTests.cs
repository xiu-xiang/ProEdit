using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Avalonia;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

public sealed class ReviewCommentRangeTests
{
    [Fact]
    public void BuildCommentRanges_ReturnsSpanAndDegradesMissingEndToEmptyAnchor()
    {
        var document = CreateCommentedDocument();

        var ranges = ReviewingHelpers.BuildCommentRanges(document);

        Assert.Equal(
            new TextRange(new TextPosition(0, 3), new TextPosition(0, 6)),
            ranges[1]);
        // 仅剩起始标记的批注退化为该位置的空范围。
        Assert.Equal(
            new TextRange(new TextPosition(0, 10), new TextPosition(0, 10)),
            ranges[2]);

        // 跨段范围以起始段和结束段的段落索引记录。
        var crossParagraph = new Document();
        var first = crossParagraph.GetParagraph(0);
        first.Inlines.Add(new RunInline("abc"));
        first.Inlines.Add(new CommentRangeStartInline(3));
        var second = new ParagraphBlock();
        second.Inlines.Add(new RunInline("def"));
        second.Inlines.Add(new CommentRangeEndInline(3));
        second.Inlines.Add(new CommentReferenceInline(3));
        crossParagraph.Blocks.Add(second);
        Assert.Equal(
            new TextRange(new TextPosition(0, 3), new TextPosition(1, 3)),
            ReviewingHelpers.BuildCommentRanges(crossParagraph)[3]);
    }

    [AvaloniaFact]
    public async Task SelectRange_HighlightsCommentRangeInLayout()
    {
        var document = CreateCommentedDocument();
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            await view.LoadDocumentAsync(document);
            Dispatcher.UIThread.RunJobs();
            var range = ReviewingHelpers.BuildCommentRanges(document)[1];

            view.SelectRange(range, ensureVisible: true);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(range, view.Selection);
            Assert.True(view.Layout.CommentHighlightsByParagraph.TryGetValue(0, out var spans));
            var span = Assert.Single(spans);
            Assert.Equal(1, span.Id);
            Assert.Equal(3, span.StartOffset);
            Assert.Equal(6, span.EndOffset);
        }
        finally
        {
            window.Close();
        }
    }

    private static Document CreateCommentedDocument()
    {
        var document = new Document();
        var paragraph = document.GetParagraph(0);
        paragraph.Inlines.Add(new RunInline("abc"));
        paragraph.Inlines.Add(new CommentRangeStartInline(1));
        paragraph.Inlines.Add(new RunInline("def"));
        paragraph.Inlines.Add(new CommentRangeEndInline(1));
        paragraph.Inlines.Add(new CommentReferenceInline(1));
        paragraph.Inlines.Add(new RunInline("ghi"));
        paragraph.Inlines.Add(new CommentRangeStartInline(2));
        paragraph.Inlines.Add(new RunInline("jkl"));
        return document;
    }
}
