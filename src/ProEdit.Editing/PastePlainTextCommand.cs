namespace ProEdit.Editing;

/// <summary>将剪贴板纯文本按换行拆分为段落，并作为一个操作撤销。</summary>
public sealed class PastePlainTextCommand(string text) : IEditorUndoableCommand
{
    /// <inheritdoc />
    public bool IsUndoable => !string.IsNullOrEmpty(text);
    /// <inheritdoc />
    public void Execute(IEditorMutableSession session) => Insert(session, text.AsSpan());

    // 与同步剪贴板入口复用相同的 CR/LF/CRLF 处理，避免多行粘贴形成单个异常长段落。
    internal static bool Insert(IEditorMutableSession session, ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        var inserted = false;
        var lineStart = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var value = text[i];
            if (value != '\r' && value != '\n')
            {
                continue;
            }

            var segment = text.Slice(lineStart, i - lineStart);
            if (!segment.IsEmpty)
            {
                session.InsertText(segment);
                inserted = true;
            }

            session.InsertParagraphBreak();
            inserted = true;

            if (value == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            lineStart = i + 1;
        }

        if (lineStart <= text.Length - 1)
        {
            var tail = text.Slice(lineStart);
            if (!tail.IsEmpty)
            {
                session.InsertText(tail);
                inserted = true;
            }
        }

        return inserted;
    }

}
