using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>限制编辑设置请求；Mode 为 None 表示解除保护。</summary>
public sealed class RestrictEditingRequest
{
    public EditProtectionMode Mode { get; }
    public bool Enforce { get; }
    public string? Password { get; }
    public IReadOnlyList<EditableRange>? EditableRanges { get; }
    public bool ReplaceEditableRanges { get; }

    public RestrictEditingRequest(
        EditProtectionMode mode,
        bool enforce = true,
        string? password = null,
        IReadOnlyList<EditableRange>? editableRanges = null,
        bool replaceEditableRanges = false)
    {
        Mode = mode;
        Enforce = enforce;
        Password = password;
        EditableRanges = editableRanges;
        ReplaceEditableRanges = replaceEditableRanges;
    }
}

/// <summary>宿主提供的“限制编辑”对话框交互入口。</summary>
public interface IRestrictEditingDialogService
{
    /// <summary>向用户收集保护模式与可编辑范围；返回空表示取消。</summary>
    ValueTask<RestrictEditingRequest?> RequestRestrictEditingAsync(Document document);
}
