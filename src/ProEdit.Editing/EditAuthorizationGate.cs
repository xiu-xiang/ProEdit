using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>命令到授权操作类别的分类器，供 UI 禁用检查与事务执行检查共用。</summary>
public interface IEditOperationClassifier
{
    EditOperationKind ClassifyCommandId(string commandId);

    EditOperationKind ClassifyCommand(IEditorCommand command);
}

/// <summary>
/// 统一授权门禁：组合授权策略、宿主主体、当前选区范围与操作类别归一化。
/// </summary>
public sealed class EditAuthorizationGate
{
    public IEditAuthorization? Authorization { get; set; }

    public IEditPrincipalProvider? PrincipalProvider { get; set; }

    public IEditSelectionRangeProvider? SelectionRangeProvider { get; set; }

    /// <summary>在校验前按当前上下文调整操作类别（如内容控件内键入视为填写控件）。</summary>
    public Func<IEditorMutableSession, EditOperationKind, EditOperationKind>? OperationNormalizer { get; set; }

    /// <summary>最近一次拒绝原因，供宿主在界面提示。</summary>
    public string LastDenialReason { get; private set; } = string.Empty;

    /// <summary>对当前操作执行授权校验；无授权策略或非编辑操作时直接允许。</summary>
    public EditAuthorizationResult Check(
        IEditorMutableSession session,
        EditOperationKind operation,
        TextRange? targetRange = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (Authorization is null || operation == EditOperationKind.None)
        {
            return EditAuthorizationResult.Allow;
        }

        var normalized = OperationNormalizer?.Invoke(session, operation) ?? operation;
        if (normalized == EditOperationKind.None)
        {
            return EditAuthorizationResult.Allow;
        }

        var range = targetRange ?? SelectionRangeProvider?.GetSelectionRange();
        var result = Authorization.Authorize(new EditAuthorizationRequest(
            session.Document,
            normalized,
            PrincipalProvider?.CurrentPrincipal,
            range));
        if (!result.Allowed)
        {
            LastDenialReason = result.Reason;
        }

        return result;
    }

    public EditAuthorizationResult AuthorizeExplicit(EditAuthorizationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Authorization is null)
        {
            return EditAuthorizationResult.Allow;
        }

        var result = Authorization.Authorize(request);
        if (!result.Allowed)
        {
            LastDenialReason = result.Reason;
        }

        return result;
    }

    public void ResetDenial()
    {
        LastDenialReason = string.Empty;
    }
}

/// <summary>将会话选区作为授权范围提供者。</summary>
public sealed class SessionSelectionRangeProvider : IEditSelectionRangeProvider
{
    private readonly IEditorSession _session;

    public SessionSelectionRangeProvider(IEditorSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public TextRange? GetSelectionRange() => _session.Selection.Normalize();
}
