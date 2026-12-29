using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using ProEdit.Word.Editor.Language;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F30 朗读/翻译服务生命周期：翻译取消与服务失败不修改文档，过期预览不覆盖新输入，
/// 应用可撤销；语音取消/完成/文档切换后清除高亮并释放播放会话。
/// </summary>
public sealed class LanguageServiceCancellationTests
{
    [Fact]
    public async Task TranslationPreview_Cancellation_DoesNotModifyDocument()
    {
        var editor = CreateEditor("Hello world");
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        var service = new BlockingTranslationService();
        using var cts = new CancellationTokenSource();

        var task = new DocumentTranslationService()
            .CreatePreviewAsync(editor, service, "zh-CN", "en-US", null, cts.Token);
        await service.Started.Task;
        cts.Cancel();
        var result = await task;

        Assert.False(result.Succeeded);
        Assert.Equal(TranslationFailure.Canceled, result.Failure);
        Assert.Null(result.Preview);
        Assert.Contains("未修改", result.ErrorMessage);
        Assert.Equal("Hello world", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task TranslationPreview_UnavailableFailureAndEmptySelection_ReportExplicitErrors()
    {
        var editor = CreateEditor("Hello world");
        var service = new DocumentTranslationService();

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        var unavailable = await service.CreatePreviewAsync(editor, null, "zh-CN");
        Assert.Equal(TranslationFailure.Unavailable, unavailable.Failure);
        Assert.Contains("未配置翻译服务", unavailable.ErrorMessage);

        var failedService = new FixedTranslationService(TranslationResult.Fail(TranslationFailure.ServiceFailed, "翻译服务超时，文档内容未修改。"));
        var failed = await service.CreatePreviewAsync(editor, failedService, "zh-CN");
        Assert.Equal(TranslationFailure.ServiceFailed, failed.Failure);
        Assert.Contains("超时", failed.ErrorMessage);

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
        var empty = await service.CreatePreviewAsync(editor, failedService, "zh-CN");
        Assert.Equal(TranslationFailure.EmptySelection, empty.Failure);
        Assert.Equal("Hello world", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task TranslationPreview_StaleVersion_CannotOverwriteNewInput()
    {
        var document = CreateDocument("Hello");
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var services = new EditorServices();
        var dispatcher = new EditorCommandDispatcher();
        var router = EditorHomeServiceRegistry.Register(services, dispatcher, editor);
        Assert.True(services.TryGet<IEditorDocumentState>(out var documentState));
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));

        var translation = new DocumentTranslationService();
        var preview = await translation.CreatePreviewAsync(
            editor,
            new FixedTranslationService(TranslationResult.Success("你好")),
            "zh-CN",
            "en-US",
            documentState);
        Assert.True(preview.Succeeded);
        Assert.NotNull(preview.Preview);

        // 翻译等待期间用户输入新内容：文档状态改变，旧预览不得覆盖新输入。
        editor.SetSelection(new TextRange(new TextPosition(0, 5), new TextPosition(0, 5)));
        dispatcher.Dispatch(new InsertTextCommand("!"), editor);
        Assert.Equal("Hello!", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        var versionBeforeApply = documentState.Revision;

        Assert.False(await router.ExecuteAsync(EditorReviewCommandIds.Language.ApplyTranslation, preview.Preview));

        Assert.Equal("Hello!", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.Equal(versionBeforeApply, documentState.Revision);
    }

    [Fact]
    public async Task TranslationApply_IsUndoableInSingleTransaction()
    {
        var document = CreateDocument("Hello");
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var services = new EditorServices();
        var dispatcher = new EditorCommandDispatcher();
        var router = EditorHomeServiceRegistry.Register(services, dispatcher, editor);
        Assert.True(services.TryGet<IEditorDocumentState>(out var documentState));
        Assert.True(services.TryGet<IUndoRedoService>(out var undo));
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));

        var preview = await new DocumentTranslationService().CreatePreviewAsync(
            editor,
            new FixedTranslationService(TranslationResult.Success("你好")),
            "zh-CN",
            "en-US",
            documentState);
        Assert.True(preview.Succeeded);

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Language.ApplyTranslation, preview.Preview));
        Assert.Equal("你好", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.True(undo.CanUndo);

        await undo.UndoAsync();
        Assert.Equal("Hello", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
    }

    [Fact]
    public async Task SpeechPlayback_CancelDocumentSwitchAndCompletionClearHighlightAndReleaseSession()
    {
        var documentA = CreateDocument("Hello world");
        var editor = new EditorController(new EditorTestTextMeasurer(), documentA);
        editor.UpdateLayout(800, 600);
        var speechService = new FakeSpeechService();
        var controller = new SpeechPlaybackController(editor);
        var range = new TextRange(new TextPosition(0, 0), new TextPosition(0, 5));

        var unavailable = await controller.StartAsync(null, "Hello", "en-US", range);
        Assert.Equal(SpeechFailure.Unavailable, unavailable.Failure);
        Assert.Contains("语音朗读引擎", unavailable.ErrorMessage);
        Assert.Null(controller.Highlight);

        var emptyText = await controller.StartAsync(speechService, " ", "en-US", range);
        Assert.Equal(SpeechFailure.EmptySelection, emptyText.Failure);
        Assert.Null(controller.Highlight);

        var started = await controller.StartAsync(speechService, "Hello", "en-US", range);
        Assert.True(started.Succeeded);
        Assert.Equal(SpeechPlaybackState.Speaking, controller.State);
        Assert.NotNull(controller.Highlight);
        Assert.Same(documentA, controller.Highlight!.Document);
        var firstPlayback = speechService.Sessions[0];

        Assert.True((await controller.PauseAsync()).Succeeded);
        Assert.Equal(SpeechPlaybackState.Paused, controller.State);
        Assert.True(firstPlayback.PauseCalled);
        Assert.True((await controller.ResumeAsync()).Succeeded);
        Assert.Equal(SpeechPlaybackState.Speaking, controller.State);
        Assert.True(firstPlayback.ResumeCalled);

        // 文档切换/关闭：取消旧文档朗读，清除旧高亮并停止/释放播放会话。
        var documentB = CreateDocument("Other doc");
        Assert.True(await controller.CancelIfDocumentInactiveAsync(documentB));
        Assert.Null(controller.Highlight);
        Assert.Equal(SpeechPlaybackState.Idle, controller.State);
        Assert.True(firstPlayback.StopCalled);
        Assert.True(firstPlayback.Disposed);

        // 重新朗读后自然完成：同样清除高亮并释放会话。
        var secondStarted = await controller.StartAsync(speechService, "Hello", "en-US", range);
        Assert.True(secondStarted.Succeeded);
        var secondPlayback = speechService.Sessions[1];
        Assert.NotNull(controller.Highlight);
        secondPlayback.RaiseCompleted();
        Assert.Null(controller.Highlight);
        Assert.Equal(SpeechPlaybackState.Idle, controller.State);
        Assert.True(secondPlayback.Disposed);
    }

    [Fact]
    public async Task SpeechStop_WhenEngineStopFails_StillClearsHighlight()
    {
        var editor = CreateEditor("Hello");
        var speechService = new FakeSpeechService { ThrowOnStop = true };
        var controller = new SpeechPlaybackController(editor);
        var started = await controller.StartAsync(
            speechService,
            "Hello",
            "en-US",
            new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        Assert.True(started.Succeeded);
        Assert.NotNull(controller.Highlight);

        var stopped = await controller.StopAsync();

        Assert.False(stopped.Succeeded);
        Assert.Equal(SpeechFailure.Failed, stopped.Failure);
        Assert.Contains("停止朗读失败", stopped.ErrorMessage);
        Assert.Null(controller.Highlight);
        Assert.Equal(SpeechPlaybackState.Idle, controller.State);
    }

    private static EditorController CreateEditor(string text)
    {
        var editor = new EditorController(new EditorTestTextMeasurer(), CreateDocument(text));
        editor.UpdateLayout(800, 600);
        return editor;
    }

    private static Document CreateDocument(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        return document;
    }

    private sealed class BlockingTranslationService : ITranslationService
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<TranslationResult> TranslateAsync(
            TranslationRequest request,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(true);
            var completion = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            return await completion.Task;
        }
    }

    private sealed class FixedTranslationService : ITranslationService
    {
        private readonly TranslationResult _result;

        public FixedTranslationService(TranslationResult result)
        {
            _result = result;
        }

        public ValueTask<TranslationResult> TranslateAsync(
            TranslationRequest request,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(_result);
        }
    }

    private sealed class FakeSpeechService : ISpeechService
    {
        public bool IsAvailable { get; init; } = true;

        public bool ThrowOnStop { get; init; }

        public List<FakeSpeechSession> Sessions { get; } = new();

        public ValueTask<SpeechStartResult> StartAsync(
            SpeechRequest request,
            CancellationToken cancellationToken = default)
        {
            var session = new FakeSpeechSession(ThrowOnStop);
            Sessions.Add(session);
            return ValueTask.FromResult(SpeechStartResult.Success(session));
        }
    }

    private sealed class FakeSpeechSession : ISpeechPlaybackSession
    {
        private readonly bool _throwOnStop;

        public FakeSpeechSession(bool throwOnStop)
        {
            _throwOnStop = throwOnStop;
        }

        public bool IsPaused { get; private set; }

        public bool PauseCalled { get; private set; }

        public bool ResumeCalled { get; private set; }

        public bool StopCalled { get; private set; }

        public bool Disposed { get; private set; }

        public event EventHandler? Completed;

        public ValueTask PauseAsync(CancellationToken cancellationToken = default)
        {
            PauseCalled = true;
            IsPaused = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask ResumeAsync(CancellationToken cancellationToken = default)
        {
            ResumeCalled = true;
            IsPaused = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalled = true;
            if (_throwOnStop)
            {
                throw new InvalidOperationException("engine stop failed");
            }

            return ValueTask.CompletedTask;
        }

        public void RaiseCompleted()
        {
            Completed?.Invoke(this, EventArgs.Empty);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
