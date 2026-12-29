using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>
/// 基于 w:documentProtection 与可编辑范围的统一编辑授权策略。
/// 保护是编辑策略而非文件加密；主体身份仅由宿主提供。
/// </summary>
public sealed class DocumentEditAuthorization : IEditAuthorization
{
    private readonly IEditPrincipalProvider? _principalProvider;
    private readonly IEditProtectionCredentialService? _credentialService;

    public DocumentEditAuthorization(
        IEditPrincipalProvider? principalProvider = null,
        IEditProtectionCredentialService? credentialService = null)
    {
        _principalProvider = principalProvider;
        _credentialService = credentialService;
    }

    /// <inheritdoc />
    public EditAuthorizationResult Authorize(EditAuthorizationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var protection = request.Document.Protection;
        if (!protection.IsEnforced)
        {
            return EditAuthorizationResult.Allow;
        }

        var mode = protection.Mode;
        if (request.Operation == EditOperationKind.None)
        {
            return EditAuthorizationResult.Allow;
        }

        if (request.Operation == EditOperationKind.ProtectionChange)
        {
            if (!protection.HasPassword)
            {
                return EditAuthorizationResult.Allow;
            }

            if (_credentialService is not null
                && !string.IsNullOrEmpty(request.Password)
                && _credentialService.VerifyPassword(request.Password, protection))
            {
                return EditAuthorizationResult.Allow;
            }

            return EditAuthorizationResult.Deny("文档保护已加密，需要提供正确密码才能更改保护设置。");
        }

        var insideEditableRange = IsInsidePermittedEditableRange(request);
        switch (mode)
        {
            case EditProtectionMode.ReadOnly:
                if (insideEditableRange && IsRangeAllowedOperation(request.Operation))
                {
                    return EditAuthorizationResult.Allow;
                }

                return EditAuthorizationResult.Deny("文档处于只读保护状态。");

            case EditProtectionMode.Comments:
                if (request.Operation == EditOperationKind.CommentEdit)
                {
                    return EditAuthorizationResult.Allow;
                }

                if (insideEditableRange && IsRangeAllowedOperation(request.Operation))
                {
                    return EditAuthorizationResult.Allow;
                }

                return EditAuthorizationResult.Deny("文档仅允许添加批注。");

            case EditProtectionMode.Forms:
                if (request.Operation == EditOperationKind.ContentControlFill)
                {
                    return EditAuthorizationResult.Allow;
                }

                if (insideEditableRange && IsRangeAllowedOperation(request.Operation))
                {
                    return EditAuthorizationResult.Allow;
                }

                return EditAuthorizationResult.Deny("文档仅允许填写内容控件/窗体域。");

            case EditProtectionMode.TrackedChanges:
                if (request.Operation is EditOperationKind.TextEdit
                    or EditOperationKind.Formatting
                    or EditOperationKind.CommentEdit
                    or EditOperationKind.ContentControlFill)
                {
                    return EditAuthorizationResult.Allow;
                }

                return EditAuthorizationResult.Deny("文档强制记录修订，不允许接受/拒绝修订、撤销或关闭修订记录。");

            default:
                return EditAuthorizationResult.Allow;
        }
    }

    private static bool IsRangeAllowedOperation(EditOperationKind operation) => operation is
        EditOperationKind.TextEdit
        or EditOperationKind.Formatting
        or EditOperationKind.ContentControlFill;

    private bool IsInsidePermittedEditableRange(EditAuthorizationRequest request)
    {
        var target = request.TargetRange;
        if (target is null || request.Document.EditableRanges.Count == 0)
        {
            return false;
        }

        var principal = request.Principal ?? _principalProvider?.CurrentPrincipal;
        foreach (var range in request.Document.EditableRanges.Values)
        {
            if (range.AllowsPrincipal(principal) && range.Contains(target.Value))
            {
                return true;
            }
        }

        return false;
    }
}
