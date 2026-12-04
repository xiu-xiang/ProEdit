using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>
/// 空选区（插入点）格式化的“待定输入属性”。应用后不修改已有文字，
/// 仅作用于随后输入的新文本，直到插入点或选区变化。
/// </summary>
public interface IEditorTypingStyleSession
{
    /// <summary>当前待定输入属性；没有时为 null。</summary>
    TextStyleProperties? PendingTypingStyle { get; }

    /// <summary>在插入点当前有效样式基础上应用修改并记录为待定属性。</summary>
    bool ApplyTypingStyle(Action<TextStyleProperties> apply);

    /// <summary>清除待定输入属性。</summary>
    void ClearTypingStyle();
}
