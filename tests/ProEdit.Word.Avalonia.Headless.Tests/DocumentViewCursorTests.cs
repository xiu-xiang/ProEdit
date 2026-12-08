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

public sealed class DocumentViewCursorTests
{
    [AvaloniaFact]
    public async Task DoubleClickInternalLinkNavigatesToBookmark()
    {
        var document = new Document();
        var source = document.GetParagraph(0);
        source.Inlines.Add(new RunInline("jump") { Hyperlink = new HyperlinkInfo(null, "Target", null) });
        var target = new ParagraphBlock();
        target.Inlines.Add(new RunInline("xy"));
        target.Inlines.Add(new BookmarkStartInline(1, "Target"));
        target.Inlines.Add(new BookmarkEndInline(1));
        document.Blocks.Add(target);
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            await view.LoadDocumentAsync(document);
            Dispatcher.UIThread.RunJobs();
            var line = view.Layout.Lines.First(item => item.ParagraphIndex == 0);
            var scroll = view.EffectiveScrollOffset;
            var point = new Point(
                (line.X + line.Runs[0].Width / 3) * view.ZoomFactor - scroll.X,
                (line.Y + line.LineHeight / 2) * view.ZoomFactor - scroll.Y);

            // 单击仍移动正文光标，双击同一链接才跳转。
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(0, view.Caret.ParagraphIndex);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, view.Caret.ParagraphIndex);
            Assert.Equal(2, view.Caret.Offset);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DoubleClickBodyLinkNavigatesToHeaderBookmark()
    {
        var document = new Document();
        document.GetParagraph(0).Inlines.Add(
            new RunInline("jump") { Hyperlink = new HyperlinkInfo(null, "HeaderTarget", null) });
        var header = new ParagraphBlock();
        header.Inlines.Add(new RunInline("ab"));
        header.Inlines.Add(new BookmarkStartInline(1, "HeaderTarget"));
        header.Inlines.Add(new BookmarkEndInline(1));
        header.Inlines.Add(new RunInline("cd"));
        document.Header.Blocks.Add(header);
        document.Header.IsDefined = true;

        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            await view.LoadDocumentAsync(document);
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.TryGetService<IEditorPositionMapSource>(out var bodyMaps));
            var line = view.Layout.Lines.First(item => item.ParagraphIndex == 0);
            var scroll = view.EffectiveScrollOffset;
            var point = new Point(
                (line.X + line.Runs[0].Width / 3) * view.ZoomFactor - scroll.X,
                (line.Y + line.LineHeight / 2) * view.ZoomFactor - scroll.Y);

            for (var click = 0; click < 2; click++)
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            Assert.True(view.IsHeaderFooterEditing);
            Assert.True(view.TryGetService<IEditorPositionMapSource>(out var headerMaps));
            Assert.NotEqual(bodyMaps.StoryId, headerMaps.StoryId);
            var maps = new List<DocumentPositionMap>();
            headerMaps.PositionsMapped += maps.Add;
            // 输入落在目标书签边界，验证子故事内的插入点。
            window.KeyTextInput("!");
            Dispatcher.UIThread.RunJobs();
            var edited = Assert.IsType<ParagraphBlock>(Assert.Single(view.Document.Header.Blocks));
            Assert.Equal("ab!cd", DocumentEditHelpers.GetParagraphText(edited));
            Assert.Equal(headerMaps.StoryId, Assert.Single(maps).StoryId);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DoubleClickHeaderLinkNavigatesToBodyBookmark()
    {
        var document = new Document();
        var body = document.GetParagraph(0);
        body.Inlines.Add(new RunInline("ab"));
        body.Inlines.Add(new BookmarkStartInline(1, "BodyTarget"));
        body.Inlines.Add(new BookmarkEndInline(1));
        var header = new ParagraphBlock();
        header.Inlines.Add(new RunInline("jump") { Hyperlink = new HyperlinkInfo(null, "BodyTarget", null) });
        document.Header.Blocks.Add(header);
        document.Header.IsDefined = true;

        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        try
        {
            await view.LoadDocumentAsync(document);
            Dispatcher.UIThread.RunJobs();
            var line = Assert.Single(view.Layout.HeaderFooters[0].HeaderLines);
            var scroll = view.EffectiveScrollOffset;
            var point = new Point(
                (line.X + line.Runs[0].Width / 3) * view.ZoomFactor - scroll.X,
                (line.Y + line.LineHeight / 2) * view.ZoomFactor - scroll.Y);

            // 页眉链接经过真实点击路由，跳转后回到正文故事。
            for (var click = 0; click < 2; click++)
            {
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            Assert.False(view.IsHeaderFooterEditing);
            Assert.Equal(2, view.Caret.Offset);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DocumentViewShowsIBeamCursorOverPage()
    {
        var view = new DocumentView();
        var window = new Window
        {
            Width = 900,
            Height = 700,
            Content = view
        };

        window.Show();

        await Dispatcher.UIThread.InvokeAsync(() => { });

        var layout = view.Layout;
        Assert.NotEmpty(layout.Pages);

        var page = layout.Pages[0].Bounds;
        var docX = page.Left + page.Width * 0.5f;
        var docY = page.Top + page.Height * 0.5f;
        var offset = view.EffectiveScrollOffset;
        var viewPoint = new Point(docX * view.ZoomFactor - offset.X, docY * view.ZoomFactor - offset.Y);

        window.MouseMove(viewPoint);
        await Dispatcher.UIThread.InvokeAsync(() => { });

        Assert.NotNull(view.Cursor);

        window.Close();
    }
}
