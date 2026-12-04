using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 剪贴板写入失败时不得删除原文：剪切应先确认系统写入成功。
/// </summary>
public sealed class ClipboardWriteFailureTests
{
    [Fact]
    public void Cut_DoesNotDeleteSelection_WhenClipboardWriteFails()
    {
        var session = CreateSession("剪切文本");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 4)));
        var controller = new EditorClipboardController(session, new FailingClipboard());

        Assert.False(controller.CutSelection());
        Assert.Equal("剪切文本", DocumentEditHelpers.GetParagraphText(session.Document.GetParagraph(0)));
    }

    [Fact]
    public void Copy_ReturnsFalse_WhenClipboardWriteFails()
    {
        var session = CreateSession("复制文本");
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 4)));
        var controller = new EditorClipboardController(session, new FailingClipboard());

        Assert.False(controller.CopySelection());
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

    private sealed class FailingClipboard : IClipboardService, IClipboardWriteResult
    {
        public bool CanCopy => true;
        public bool CanCut => true;
        public bool CanPaste => true;
        public bool LastWriteFailed { get; private set; }
        public IReadOnlyList<string> SupportedFormats => Array.Empty<string>();

        public bool TryGetText(out string text)
        {
            text = string.Empty;
            return false;
        }

        public void SetText(string text)
        {
            LastWriteFailed = true;
        }

        public bool TryGetContent(out ClipboardContent content)
        {
            content = ClipboardContent.Empty();
            return false;
        }

        public void SetContent(ClipboardContent content)
        {
            LastWriteFailed = true;
        }
    }
}
