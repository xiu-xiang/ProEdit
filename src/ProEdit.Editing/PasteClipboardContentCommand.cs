namespace ProEdit.Editing;

/// <summary>把已从系统剪贴板读取的格式化片段作为一个可撤销操作粘贴。</summary>
public sealed class PasteClipboardContentCommand(ClipboardContent content, ClipboardPasteMode mode = ClipboardPasteMode.KeepSource) : IEditorUndoableCommand
{
    /// <inheritdoc />
    public bool IsUndoable => true;

    /// <inheritdoc />
    public void Execute(IEditorMutableSession session)
    {
        // 系统读取保持在平台层；共享命令只负责结构化编辑。
        new EditorClipboardController(session, new ContentClipboard(content)).Paste(mode);
    }

    // 命令中的剪贴板是不可变输入，不持有平台对象或全局静态状态。
    private sealed class ContentClipboard(ClipboardContent content) : IClipboardService
    {
        public bool CanCopy => false;
        public bool CanCut => false;
        public bool CanPaste => true;
        public IReadOnlyList<string> SupportedFormats => Array.Empty<string>();
        public bool TryGetText(out string text) { text = ClipboardPlainTextSerializer.ToPlainText(content); return text.Length > 0; }
        public void SetText(string text) { }
        public bool TryGetContent(out ClipboardContent value) { value = content; return true; }
        public void SetContent(ClipboardContent value) { }
    }
}
