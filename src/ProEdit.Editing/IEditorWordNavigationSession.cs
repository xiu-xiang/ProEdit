namespace ProEdit.Editing;

/// <summary>提供按词移动能力，不扩张基础编辑会话的必需接口。</summary>
public interface IEditorWordNavigationSession
{
    /// <summary>向前或向后移动一个词，可从原锚点扩展选区。</summary>
    void MoveWord(bool forward, bool extendSelection);
}
