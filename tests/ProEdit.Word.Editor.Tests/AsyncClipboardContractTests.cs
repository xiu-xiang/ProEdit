using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 异步剪贴板契约与版本变化取消：等待平台读写期间发生编辑时必须放弃后续操作。
/// </summary>
public sealed class AsyncClipboardContractTests
{
    [Fact]
    public async Task Cut_IsCancelled_WhenDocumentChangesDuringWrite()
    {
        var session = CreateSession("剪切");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 2)));
        var history = new EditorCommandHistory(session);
        var clipboard = new ControllablePlatformClipboard();
        var controller = new EditorClipboardController(session, clipboard, documentState: history);

        var task = controller.PrepareCutAsync().AsTask();
        await clipboard.WriteStarted.Task;
        history.ExecuteWithHistory(session, new InsertTextCommand("X"), () => session.InsertText("X"));
        clipboard.CompleteWrite(succeeded: true);

        var result = await task;
        Assert.False(result.Succeeded);
        Assert.Null(result.FollowUp);
        Assert.Contains("X", GetParagraphText(session));
    }

    [Fact]
    public async Task Paste_IsCancelled_WhenDocumentChangesDuringRead()
    {
        var session = CreateSession("原文");
        var history = new EditorCommandHistory(session);
        var clipboard = new ControllablePlatformClipboard();
        var controller = new EditorClipboardController(session, clipboard, documentState: history);

        var task = controller.PreparePasteAsync(ClipboardPasteMode.KeepSource).AsTask();
        await clipboard.ReadStarted.Task;
        history.ExecuteWithHistory(session, new InsertTextCommand("Y"), () => session.InsertText("Y"));
        clipboard.CompleteRead(ClipboardDocumentConverter.FromDocument(CreateDocument("粘贴")));

        var result = await task;
        Assert.False(result.Succeeded);
        Assert.Null(result.FollowUp);
        Assert.DoesNotContain("粘贴", GetParagraphText(session));
    }

    [Fact]
    public async Task Paste_ReturnsFollowUpCommand_WhenStateIsUnchanged()
    {
        var session = CreateSession("原文");
        var clipboard = new ControllablePlatformClipboard();
        var controller = new EditorClipboardController(session, clipboard);

        var task = controller.PreparePasteAsync(ClipboardPasteMode.KeepSource).AsTask();
        await clipboard.ReadStarted.Task;
        clipboard.CompleteRead(ClipboardDocumentConverter.FromDocument(CreateDocument("粘贴")));

        var result = await task;
        Assert.True(result.Succeeded);
        Assert.NotNull(result.FollowUp);

        result.FollowUp!.Execute(session);
        Assert.Contains("粘贴", GetParagraphText(session));
    }

    [Fact]
    public async Task Copy_ReturnsFalse_WhenPlatformWriteFails()
    {
        var session = CreateSession("复制");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 2)));
        var clipboard = new ControllablePlatformClipboard { WriteSucceeds = false };
        var controller = new EditorClipboardController(session, clipboard);
        clipboard.CompleteWrite(succeeded: false);

        Assert.False(await controller.CopySelectionAsync());
    }

    private static Document CreateDocument(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        return document;
    }

    private static EditorController CreateSession(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock());
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.InsertText(text);
        session.UpdateLayout(800, 600);
        return session;
    }

    private static string GetParagraphText(EditorController session)
    {
        return DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(0));
    }

    private sealed class ControllablePlatformClipboard : IClipboardService, IPlatformClipboard, IClipboardWriteResult
    {
        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<bool> _writeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<ClipboardContent?> _readCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool WriteSucceeds { get; set; } = true;
        public bool LastWriteFailed { get; private set; }
        public bool CanCopy => true;
        public bool CanCut => true;
        public bool CanPaste => true;
        public IReadOnlyList<string> SupportedFormats => Array.Empty<string>();

        public void CompleteWrite(bool succeeded)
        {
            WriteSucceeds = succeeded;
            _writeCompletion.TrySetResult(succeeded);
        }

        public void CompleteRead(ClipboardContent content)
        {
            _readCompletion.TrySetResult(content);
        }

        public bool TryGetText(out string text)
        {
            text = string.Empty;
            return false;
        }

        public void SetText(string text)
        {
        }

        public bool TryGetContent(out ClipboardContent content)
        {
            content = ClipboardContent.Empty();
            return false;
        }

        public void SetContent(ClipboardContent content)
        {
        }

        public ValueTask<string?> ReadTextAsync(CancellationToken token = default)
        {
            return ValueTask.FromResult<string?>(null);
        }

        public ValueTask<bool> WriteTextAsync(string text, CancellationToken token = default)
        {
            return ValueTask.FromResult(true);
        }

        public async ValueTask<ClipboardContent?> ReadContentAsync(CancellationToken token = default)
        {
            ReadStarted.TrySetResult();
            return await _readCompletion.Task.ConfigureAwait(false);
        }

        public async ValueTask<bool> WriteContentAsync(ClipboardContent content, CancellationToken token = default)
        {
            WriteStarted.TrySetResult();
            var succeeded = await _writeCompletion.Task.ConfigureAwait(false);
            LastWriteFailed = !succeeded;
            return succeeded;
        }
    }
}
