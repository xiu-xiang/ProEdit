namespace ProEdit.Editing;

public interface IEditorCommand
{
    void Execute(IEditorMutableSession session);
}

/// <summary>由命令路由器创建的命令携带原始命令 ID，供统一授权门禁分类。</summary>
public interface ICommandIdCarrier
{
    string CommandId { get; }
}

public interface IEditorUndoableCommand : IEditorCommand
{
    bool IsUndoable { get; }
}

public interface IEditorCommandHistory
{
    bool ShouldRecord(IEditorCommand command);
    void ExecuteWithHistory(IEditorMutableSession session, IEditorCommand command, Action execute);
}

public interface IEditorCommandHandler
{
    void Handle(IEditorMutableSession session, IEditorCommand command);
}

public interface IEditorCommandExecutionObserver
{
    void OnCommandExecuting(IEditorCommand command, IEditorMutableSession session);
    void OnCommandExecuted(IEditorCommand command, IEditorMutableSession session, bool recordHistory);
}

public interface IEditorCommandHandler<in TCommand> : IEditorCommandHandler where TCommand : IEditorCommand
{
    void Handle(IEditorMutableSession session, TCommand command);
}

public abstract class EditorCommandHandler<TCommand> : IEditorCommandHandler<TCommand> where TCommand : IEditorCommand
{
    public abstract void Handle(IEditorMutableSession session, TCommand command);

    void IEditorCommandHandler.Handle(IEditorMutableSession session, IEditorCommand command)
    {
        Handle(session, (TCommand)command);
    }
}

public sealed class EditorCommandDispatcher
{
    private readonly Dictionary<Type, object> _handlers = new();
    public IEditorCommandHistory? History { get; set; }
    public IEditorCommandExecutionObserver? ExecutionObserver { get; set; }
    public EditAuthorizationGate? Authorization { get; set; }
    public IEditOperationClassifier? OperationClassifier { get; set; }

    public void Register<TCommand>(IEditorCommandHandler<TCommand> handler) where TCommand : IEditorCommand
    {
        _handlers[typeof(TCommand)] = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public void Dispatch(IEditorCommand command, IEditorMutableSession session)
    {
        Dispatch(command, session, recordHistory: true);
    }

    public void Dispatch(IEditorCommand command, IEditorMutableSession session, bool recordHistory)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(session);

        // 事务开始前的统一授权检查；被拒绝时不执行、不记录历史、不触发宏观察器。
        if (Authorization is not null && OperationClassifier is not null)
        {
            var operation = OperationClassifier.ClassifyCommand(command);
            if (!Authorization.Check(session, operation).Allowed)
            {
                return;
            }
        }

        ExecutionObserver?.OnCommandExecuting(command, session);

        if (recordHistory)
        {
            var history = History;
            if (history is not null && history.ShouldRecord(command))
            {
                history.ExecuteWithHistory(session, command, () => ExecuteCommand(command, session));
                ExecutionObserver?.OnCommandExecuted(command, session, recordHistory);
                return;
            }
        }

        ExecuteCommand(command, session);
        ExecutionObserver?.OnCommandExecuted(command, session, recordHistory);
    }

    private void ExecuteCommand(IEditorCommand command, IEditorMutableSession session)
    {
        if (_handlers.TryGetValue(command.GetType(), out var handler))
        {
            ((IEditorCommandHandler)handler).Handle(session, command);
            return;
        }

        command.Execute(session);
    }
}
