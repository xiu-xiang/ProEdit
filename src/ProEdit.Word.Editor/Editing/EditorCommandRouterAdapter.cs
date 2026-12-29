using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

public sealed class EditorCommandRouterAdapter : IEditorCommandRouter, IEditorAsyncCommandRouter
{
    private readonly Dictionary<string, CommandBinding> _bindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AsyncCommandBinding> _asyncBindings = new(StringComparer.OrdinalIgnoreCase);
    private readonly EditorCommandDispatcher _dispatcher;
    private readonly IEditorMutableSession _session;
    private readonly IEditorCommandObserver? _observer;
    private readonly IEditorFormatProfileService? _formatProfileService;
    private readonly EditAuthorizationGate? _authorization;
    private readonly IEditOperationClassifier? _operationClassifier;

    public EditorCommandRouterAdapter(
        EditorCommandDispatcher dispatcher,
        IEditorMutableSession session,
        IEditorCommandObserver? observer = null,
        IEditorFormatProfileService? formatProfileService = null,
        EditAuthorizationGate? authorization = null,
        IEditOperationClassifier? operationClassifier = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _observer = observer;
        _formatProfileService = formatProfileService;
        _authorization = authorization;
        _operationClassifier = operationClassifier;
    }

    public void Register<TCommand>(
        string commandId,
        Func<object?, TCommand?> commandFactory,
        Func<object?, bool>? canExecute = null) where TCommand : IEditorCommand
    {
        if (canExecute is null)
        {
            Register(commandId, commandFactory, (Func<RibbonContextSnapshot?, object?, bool>?)null);
            return;
        }

        Register(commandId, commandFactory, (_, payload) => canExecute(payload));
    }

    public void Register<TCommand>(
        string commandId,
        Func<object?, TCommand?> commandFactory,
        Func<RibbonContextSnapshot?, object?, bool>? canExecute) where TCommand : IEditorCommand
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            throw new ArgumentException("Command id is required.", nameof(commandId));
        }

        ArgumentNullException.ThrowIfNull(commandFactory);
        _bindings[commandId] = new CommandBinding(payload => commandFactory(payload), canExecute);
    }

    public void RegisterAction(
        string commandId,
        Action<IEditorMutableSession, object?> execute,
        Func<object?, bool>? canExecute = null,
        bool isUndoable = true)
    {
        if (canExecute is null)
        {
            RegisterAction(commandId, execute, (Func<RibbonContextSnapshot?, object?, bool>?)null, isUndoable);
            return;
        }

        RegisterAction(commandId, execute, (_, payload) => canExecute(payload), isUndoable);
    }

    public void RegisterAction(
        string commandId,
        Action<IEditorMutableSession, object?> execute,
        Func<RibbonContextSnapshot?, object?, bool>? canExecute,
        bool isUndoable = true)
    {
        ArgumentNullException.ThrowIfNull(execute);
        Register(commandId, payload => new EditorPayloadCommand(commandId, payload, execute, isUndoable), canExecute);
    }

    public void RegisterAsyncAction(
        string commandId,
        Func<object?, CancellationToken, ValueTask<EditorAsyncCommandResult>> prepare,
        Func<RibbonContextSnapshot?, object?, bool>? canExecute = null)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            throw new ArgumentException("Command id is required.", nameof(commandId));
        }

        ArgumentNullException.ThrowIfNull(prepare);
        _asyncBindings[commandId] = new AsyncCommandBinding(prepare, canExecute);
    }

    public bool CanExecute(string commandId, object? payload = null, RibbonContextSnapshot? context = null)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return false;
        }

        if (_formatProfileService is not null && !_formatProfileService.CanExecuteCommand(commandId))
        {
            return false;
        }

        // UI 可用性同步反映授权状态；保护设置命令保持可用以便宿主校验密码。
        if (_authorization is not null && _operationClassifier is not null)
        {
            var operation = _operationClassifier.ClassifyCommandId(commandId);
            if (operation != EditOperationKind.None
                && operation != EditOperationKind.ProtectionChange
                && !_authorization.Check(_session, operation).Allowed)
            {
                return false;
            }
        }

        if (_asyncBindings.TryGetValue(commandId, out var asyncBinding))
        {
            return asyncBinding.CanExecute?.Invoke(context, payload) ?? true;
        }

        if (!_bindings.TryGetValue(commandId, out var binding))
        {
            return false;
        }

        return binding.CanExecute?.Invoke(context, payload) ?? true;
    }

    public async ValueTask<bool> ExecuteAsync(string commandId, object? payload = null, RibbonContextSnapshot? context = null, bool recordHistory = true)
    {
        if (!CanExecute(commandId, payload, context))
        {
            return false;
        }

        if (_asyncBindings.TryGetValue(commandId, out var asyncBinding))
        {
            EditorAsyncCommandResult result;
            try
            {
                result = await asyncBinding.Prepare(payload, CancellationToken.None).ConfigureAwait(true);
            }
            catch
            {
                return false;
            }

            if (result.FollowUp is not null)
            {
                _dispatcher.Dispatch(result.FollowUp, _session, recordHistory);
                _observer?.OnCommandExecuted(commandId, payload, recordHistory);
            }

            return result.Succeeded;
        }

        var binding = _bindings[commandId];
        var command = binding.Factory(payload);
        if (command is null)
        {
            return false;
        }

        _dispatcher.Dispatch(command, _session, recordHistory);
        _observer?.OnCommandExecuted(commandId, payload, recordHistory);
        return true;
    }

    private readonly record struct CommandBinding(
        Func<object?, IEditorCommand?> Factory,
        Func<RibbonContextSnapshot?, object?, bool>? CanExecute);

    private readonly record struct AsyncCommandBinding(
        Func<object?, CancellationToken, ValueTask<EditorAsyncCommandResult>> Prepare,
        Func<RibbonContextSnapshot?, object?, bool>? CanExecute);
}
