using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>需要授权校验的编辑操作类别。</summary>
public enum EditOperationKind
{
    /// <summary>只读/导航/界面状态操作，始终允许。</summary>
    None,
    /// <summary>正文内容修改（键入、粘贴、删除、替换、表格编辑等）。</summary>
    TextEdit,
    /// <summary>格式修改（字符、段落、样式、表格格式等）。</summary>
    Formatting,
    /// <summary>批注增删改。</summary>
    CommentEdit,
    /// <summary>填写内容控件/窗体域。</summary>
    ContentControlFill,
    /// <summary>接受或拒绝修订。</summary>
    RevisionAcceptReject,
    /// <summary>开启或关闭修订记录。</summary>
    RevisionToggle,
    /// <summary>撤销或重做。</summary>
    UndoRedo,
    /// <summary>启用、修改或解除文档保护。</summary>
    ProtectionChange,
    /// <summary>宏/脚本执行入口。</summary>
    MacroExecution
}

/// <summary>授权请求；主体身份仅来自宿主，不采信文档内用户名。</summary>
public sealed class EditAuthorizationRequest
{
    public Document Document { get; }
    public EditOperationKind Operation { get; }
    public string? Principal { get; }
    public TextRange? TargetRange { get; }
    public string? Password { get; }

    public EditAuthorizationRequest(
        Document document,
        EditOperationKind operation,
        string? principal = null,
        TextRange? targetRange = null,
        string? password = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Operation = operation;
        Principal = principal;
        TargetRange = targetRange;
        Password = password;
    }
}

/// <summary>授权结果。</summary>
public readonly record struct EditAuthorizationResult
{
    public bool Allowed { get; }
    public string Reason { get; }

    public EditAuthorizationResult(bool allowed, string reason)
    {
        Allowed = allowed;
        Reason = reason ?? string.Empty;
    }

    public static EditAuthorizationResult Allow { get; } = new(true, string.Empty);

    public static EditAuthorizationResult Deny(string reason) => new(false, reason);
}

/// <summary>统一编辑授权服务；在事务开始与实际提交时调用。</summary>
public interface IEditAuthorization
{
    EditAuthorizationResult Authorize(EditAuthorizationRequest request);
}

/// <summary>宿主提供当前操作主体；撤销/重做等历史操作也受当前主体权限约束。</summary>
public interface IEditPrincipalProvider
{
    string? CurrentPrincipal { get; }
}

/// <summary>宿主未提供主体时的默认实现：匿名主体，不采信文档内用户名。</summary>
public sealed class AnonymousEditPrincipalProvider : IEditPrincipalProvider
{
    public string? CurrentPrincipal => null;
}

/// <summary>
/// 宿主提供的文档保护密码校验与派生；文件内的用户名与哈希不得作为可信认证凭据。
/// </summary>
public interface IEditProtectionCredentialService
{
    /// <summary>校验密码是否与 w:documentProtection 中的哈希匹配。</summary>
    bool VerifyPassword(string password, DocumentProtectionSettings protection);

    /// <summary>按标准算法将密码派生写入保护设置（盐、哈希、算法编号与迭代次数）。</summary>
    void ApplyPassword(string password, DocumentProtectionSettings protection);
}

/// <summary>提供当前编辑选区在正文中的范围，用于可编辑范围包含性校验。</summary>
public interface IEditSelectionRangeProvider
{
    TextRange? GetSelectionRange();
}
