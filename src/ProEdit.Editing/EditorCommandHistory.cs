﻿﻿﻿﻿using ProEdit.Documents;
using ProEdit.Primitives;

namespace ProEdit.Editing;

public sealed class EditorCommandHistory : IEditorCommandHistory, IUndoRedoService, IEditorDocumentState
{
    private readonly IEditorMutableSession _session;
    private readonly Stack<HistoryEntry> _undo = new();
    private readonly Stack<HistoryEntry> _redo = new();
    private bool _isRestoring;
    private int _transactionDepth;
    // 内容状态标识与保存点：撤销/重做回到同一状态时标识相同，而 Revision 始终递增。
    private int _nextStateId = 1;
    private int _currentStateId = 1;
    private int _savedStateId = 1;

    public EditorCommandHistory(IEditorMutableSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>提交前复核授权；权限在命令执行期间变化时回滚快照。</summary>
    public EditAuthorizationGate? Authorization { get; set; }

    public IEditOperationClassifier? OperationClassifier { get; set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int Version { get; private set; }

    /// <inheritdoc />
    public int ContentStateId => _currentStateId;

    /// <inheritdoc />
    public long Revision => Version;

    /// <inheritdoc />
    public bool IsDirty => _currentStateId != _savedStateId;

    /// <inheritdoc />
    public void MarkSaved()
    {
        MarkSaved(_currentStateId);
    }

    /// <inheritdoc />
    public void MarkSaved(int contentStateId)
    {
        _savedStateId = contentStateId;
    }

    /// <inheritdoc />
    public void MarkDirty()
    {
        // 分配一个必定不同于保存点的新状态，用于恢复副本等“未写入正式文件”的内容。
        _currentStateId = ++_nextStateId;
        Version++;
    }


    /// <summary>当前是否处于外层编辑事务中（用于嵌套命令合并）。</summary>
    public bool IsInTransaction => _transactionDepth > 0;

    public bool ShouldRecord(IEditorCommand command)
    {
        return !_isRestoring && command is IEditorUndoableCommand undoable && undoable.IsUndoable;
    }

    public void ExecuteWithHistory(IEditorMutableSession session, IEditorCommand command, Action execute)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(execute);

        if (_isRestoring)
        {
            execute();
            return;
        }

        // 嵌套命令属于同一事务：只执行，不单独捕获快照，避免产生多条撤销记录。
        if (_transactionDepth > 0)
        {
            _transactionDepth++;
            try
            {
                execute();
            }
            finally
            {
                _transactionDepth--;
            }

            return;
        }

        var before = CaptureSnapshot(session);
        var beforeStateId = _currentStateId;
        _transactionDepth = 1;
        try
        {
            execute();
        }
        catch (Exception ex)
        {
            // 事务失败：恢复执行前快照，不写入历史，也不清空重做栈。
            _transactionDepth = 0;
            try
            {
                RestoreSnapshot(before);
            }
            catch (Exception restoreEx)
            {
                throw new AggregateException("编辑事务失败，且回滚恢复也失败。", ex, restoreEx);
            }

            throw;
        }

        _transactionDepth = 0;

        // 实际提交前复核授权，防止异步等待或嵌套执行期间权限变化导致越权提交。
        if (Authorization is not null && OperationClassifier is not null)
        {
            var operation = OperationClassifier.ClassifyCommand(command);
            if (!Authorization.Check(session, operation).Allowed)
            {
                RestoreSnapshot(before);
                return;
            }
        }

        var after = CaptureSnapshot(session);
        var afterStateId = ++_nextStateId;
        _currentStateId = afterStateId;
        _undo.Push(new HistoryEntry(before, after, beforeStateId, afterStateId));
        _redo.Clear();
        Version++;
    }

    public ValueTask UndoAsync()
    {
        if (_undo.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        var entry = _undo.Peek();
        _isRestoring = true;
        try
        {
            // 恢复成功后才移动历史栈；失败时保留原栈并让调用方收到异常。
            RestoreSnapshot(entry.Before);
        }
        finally
        {
            _isRestoring = false;
        }

        _undo.Pop();
        _redo.Push(entry);
        _currentStateId = entry.BeforeStateId;
        Version++;
        return ValueTask.CompletedTask;
    }

    public ValueTask RedoAsync()
    {
        if (_redo.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        var entry = _redo.Peek();
        _isRestoring = true;
        try
        {
            RestoreSnapshot(entry.After);
        }
        finally
        {
            _isRestoring = false;
        }

        _redo.Pop();
        _undo.Push(entry);
        _currentStateId = entry.AfterStateId;
        Version++;
        return ValueTask.CompletedTask;
    }

    public void RecordSnapshot(EditorSessionSnapshot before, EditorSessionSnapshot after)
    {
        // 事务执行期间或恢复期间的快照由外层事务统一处理，避免重复入栈。
        if (_isRestoring || _transactionDepth > 0)
        {
            return;
        }

        var beforeStateId = _currentStateId;
        var afterStateId = ++_nextStateId;
        _currentStateId = afterStateId;
        _undo.Push(new HistoryEntry(before, after, beforeStateId, afterStateId));
        _redo.Clear();
        Version++;
    }

    private EditorSessionSnapshot CaptureSnapshot(IEditorMutableSession session)
    {
        var document = DocumentClone.Clone(session.Document);
        return new EditorSessionSnapshot(document, session.Selection, session.Caret)
        { HasTableCellSelection = session.SelectedTableCells.Count > 0, TableBookmark = TableSelectionBookmark.Capture(session) };
    }

    private void RestoreSnapshot(EditorSessionSnapshot snapshot)
    {
        DocumentClone.Copy(snapshot.Document, _session.Document);
        _session.RefreshLayout();
        // 文档整体替换后原位置不能线性换算，锚点需按稳定身份重新定位。
        if (_session is IEditorPositionMapPublisher publisher)
        {
            publisher.InvalidatePositions();
        }

        // 文档克隆后重新定位单元格，避免撤销丢失列选区而误改相邻列。
        if (snapshot.TableBookmark is { } bookmark && bookmark.Restore(_session)) return;
        if (snapshot.HasTableCellSelection) _session.RestoreTableSelection(snapshot.Selection);
        else _session.SetSelection(snapshot.Selection);
    }

    private readonly record struct HistoryEntry(
        EditorSessionSnapshot Before,
        EditorSessionSnapshot After,
        int BeforeStateId,
        int AfterStateId);
}

public readonly record struct EditorSessionSnapshot(Document Document, TextRange Selection, TextPosition Caret)
{
    /// <summary>快照中的选区是否为完整单元格矩形选区。</summary>
    public bool HasTableCellSelection { get; init; }
    /// <summary>用于恢复包含嵌套表格的完整网格选区。</summary>
    public TableSelectionBookmark? TableBookmark { get; init; }
}
