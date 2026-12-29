using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

internal sealed class EditorPayloadCommand : IEditorUndoableCommand, ICommandIdCarrier
{
    private readonly object? _payload;
    private readonly Action<IEditorMutableSession, object?> _execute;
    public bool IsUndoable { get; }
    public string CommandId { get; }

    public EditorPayloadCommand(string commandId, object? payload, Action<IEditorMutableSession, object?> execute, bool isUndoable)
    {
        CommandId = commandId ?? throw new ArgumentNullException(nameof(commandId));
        _payload = payload;
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        IsUndoable = isUndoable;
    }

    public void Execute(IEditorMutableSession session)
    {
        _execute(session, _payload);
    }
}
