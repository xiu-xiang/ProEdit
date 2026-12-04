using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F11 对象交互：图片插入校验、缩放撤销、删除锚点段落/内联图片后的撤销恢复。
/// </summary>
public sealed class ObjectInteractionTests
{
    [Fact]
    public async Task InsertPicture_ValidImage_AddsInlineWithDetectedContentType()
    {
        var harness = CreateHarness();
        var data = ImageAssetInspectorTests.BuildPng(32, 16);

        Assert.True(await harness.Router.ExecuteAsync(
            EditorInsertCommandIds.Illustrations.Pictures,
            new EditorImageInsertRequest(data, 100f, 50f, "image/jpeg")));

        var image = Assert.Single(GetParagraph(harness).Inlines.OfType<ImageInline>());
        Assert.Equal(data, image.Data);
        Assert.Equal("image/png", image.ContentType);
        Assert.Equal(100f, image.Width);
        Assert.Equal(50f, image.Height);
        Assert.Null(harness.InsertMap.LastImageInsertError);
    }

    [Fact]
    public async Task InsertPicture_CorruptData_IsRejectedBeforeModelWrite()
    {
        var harness = CreateHarness();

        Assert.True(await harness.Router.ExecuteAsync(
            EditorInsertCommandIds.Illustrations.Pictures,
            new EditorImageInsertRequest(new byte[] { 1, 2, 3, 4 }, 100f, 50f, "image/png")));

        Assert.Empty(GetParagraph(harness).Inlines.OfType<ImageInline>());
        Assert.False(string.IsNullOrWhiteSpace(harness.InsertMap.LastImageInsertError));
    }

    [Fact]
    public async Task InsertPicture_OverPixelBudget_IsRejected()
    {
        var harness = CreateHarness();
        var oversized = ImageAssetInspectorTests.BuildPng(20000, 20000);

        Assert.True(await harness.Router.ExecuteAsync(
            EditorInsertCommandIds.Illustrations.Pictures,
            new EditorImageInsertRequest(oversized, 100f, 50f, "image/png")));

        Assert.Empty(GetParagraph(harness).Inlines.OfType<ImageInline>());
        Assert.False(string.IsNullOrWhiteSpace(harness.InsertMap.LastImageInsertError));
    }

    [Fact]
    public async Task ResizeImageCommand_UndoRestoresOriginalSize()
    {
        var harness = CreateHarness();
        var data = ImageAssetInspectorTests.BuildPng(16, 16);
        Assert.True(await harness.Router.ExecuteAsync(
            EditorInsertCommandIds.Illustrations.Pictures,
            new EditorImageInsertRequest(data, 120f, 60f, "image/png")));
        var image = Assert.Single(GetParagraph(harness).Inlines.OfType<ImageInline>());
        var inlineIndex = GetParagraph(harness).Inlines.IndexOf(image);

        harness.Dispatcher.Dispatch(new ResizeImageCommand(0, inlineIndex, 200f, 100f), harness.Session);
        Assert.Equal(200f, image.Width);
        Assert.Equal(100f, image.Height);

        await harness.History.UndoAsync();
        var restored = Assert.Single(GetParagraph(harness).Inlines.OfType<ImageInline>());
        Assert.Equal(120f, restored.Width);
        Assert.Equal(60f, restored.Height);
    }

    [Fact]
    public async Task DeleteInlineImage_UndoRestoresObject()
    {
        var harness = CreateHarness();
        var data = ImageAssetInspectorTests.BuildPng(8, 8);
        Assert.True(await harness.Router.ExecuteAsync(
            EditorInsertCommandIds.Illustrations.Pictures,
            new EditorImageInsertRequest(data, 80f, 80f, "image/png")));

        var paragraph = GetParagraph(harness);
        var length = DocumentEditHelpers.GetParagraphLength(paragraph);
        harness.Session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, length)));
        harness.Dispatcher.Dispatch(new DeleteSelectionCommand(), harness.Session);

        Assert.Empty(GetParagraph(harness).Inlines.OfType<ImageInline>());

        await harness.History.UndoAsync();
        var restored = Assert.Single(GetParagraph(harness).Inlines.OfType<ImageInline>());
        Assert.Equal(data, restored.Data);
        Assert.Equal(80f, restored.Width);
    }

    [Fact]
    public async Task DeleteFloatingAnchorParagraph_UndoRestoresAnchorAndMedia()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        var image = new ImageInline(ImageAssetInspectorTests.BuildPng(12, 12), 90f, 70f, "image/png");
        var floating = new FloatingObject(image);
        floating.Anchor.HorizontalReference = FloatingHorizontalReference.Page;
        floating.Anchor.VerticalReference = FloatingVerticalReference.Margin;
        floating.Anchor.OffsetX = 12f;
        floating.Anchor.OffsetY = 18f;
        floating.Anchor.WrapStyle = FloatingWrapStyle.Square;
        floating.Anchor.BehindText = false;
        paragraph.FloatingObjects.Add(floating);
        document.Blocks.Add(paragraph);

        var harness = CreateHarness(document);

        harness.Dispatcher.Dispatch(new RemoveFirstBlockCommand(), harness.Session);

        Assert.DoesNotContain(harness.Document.Blocks, block => block is ParagraphBlock);

        await harness.History.UndoAsync();
        var restoredParagraph = Assert.IsType<ParagraphBlock>(Assert.Single(harness.Document.Blocks));
        var restoredFloating = Assert.Single(restoredParagraph.FloatingObjects);
        var restoredImage = Assert.IsType<ImageInline>(restoredFloating.Content);
        Assert.Equal(image.Data, restoredImage.Data);
        Assert.Equal(FloatingHorizontalReference.Page, restoredFloating.Anchor.HorizontalReference);
        Assert.Equal(FloatingVerticalReference.Margin, restoredFloating.Anchor.VerticalReference);
        Assert.Equal(12f, restoredFloating.Anchor.OffsetX);
        Assert.Equal(18f, restoredFloating.Anchor.OffsetY);
        Assert.Equal(FloatingWrapStyle.Square, restoredFloating.Anchor.WrapStyle);
    }

    private static ImageHarness CreateHarness(Document? document = null)
    {
        if (document is null)
        {
            document = new Document();
            document.Blocks.Clear();
            document.Blocks.Add(new ParagraphBlock());
        }

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(session);
        var dispatcher = new EditorCommandDispatcher { History = history };
        var router = new EditorCommandRouterAdapter(dispatcher, session);
        var services = new EditorServices();
        services.Register<IImageAssetInspector>(new ImageAssetInspector());
        var insertMap = new EditorInsertCommandMap(router, session, services);
        insertMap.Register();
        return new ImageHarness(document, session, history, dispatcher, router, insertMap);
    }

    private static ParagraphBlock GetParagraph(ImageHarness harness)
    {
        return harness.Document.GetParagraph(0);
    }

    private sealed record ImageHarness(
        Document Document,
        EditorController Session,
        EditorCommandHistory History,
        EditorCommandDispatcher Dispatcher,
        EditorCommandRouterAdapter Router,
        EditorInsertCommandMap InsertMap);

    private sealed class DeleteSelectionCommand : IEditorUndoableCommand
    {
        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session) => session.Backspace();
    }

    private sealed class RemoveFirstBlockCommand : IEditorUndoableCommand
    {
        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session)
        {
            if (session.Document.Blocks.Count == 0)
            {
                return;
            }

            session.Document.Blocks.RemoveAt(0);
            session.RefreshLayout();
        }
    }
}
