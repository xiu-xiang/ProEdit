using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

/// <summary>
/// Word 命令到编辑授权操作类别的集中映射。未知命令按保守策略视为正文修改，
/// 仅只读/导航类命令显式归类为 <see cref="EditOperationKind.None"/>。
/// </summary>
public sealed class WordEditOperationClassifier : IEditOperationClassifier
{
    public EditOperationKind ClassifyCommandId(string commandId)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return EditOperationKind.TextEdit;
        }

        if (commandId.StartsWith("view.macros.", StringComparison.Ordinal))
        {
            return EditOperationKind.MacroExecution;
        }

        if (commandId.StartsWith("view.", StringComparison.Ordinal)
            || commandId.StartsWith("edit.select.", StringComparison.Ordinal)
            || commandId == EditorHomeCommandIds.Editing.Find
            || commandId.StartsWith("review.proofing.wordCount", StringComparison.Ordinal)
            || commandId.StartsWith("review.speech.", StringComparison.Ordinal)
            || commandId.StartsWith("review.accessibility.", StringComparison.Ordinal)
            || commandId == EditorReviewCommandIds.Language.Translate
            || commandId == EditorReviewCommandIds.Tracking.ShowMarkup
            || commandId == EditorReviewCommandIds.Tracking.ReviewingPane
            || commandId == EditorReviewCommandIds.Changes.PreviousChange
            || commandId == EditorReviewCommandIds.Changes.NextChange
            || commandId == EditorReviewCommandIds.Comments.PreviousComment
            || commandId == EditorReviewCommandIds.Comments.NextComment
            || commandId.StartsWith("review.compare.", StringComparison.Ordinal)
            || commandId.StartsWith("clipboard.copy", StringComparison.Ordinal)
            || commandId.StartsWith("refs.notes.next", StringComparison.Ordinal)
            || commandId.StartsWith("refs.notes.show", StringComparison.Ordinal)
            || commandId.StartsWith("mailings.preview.first", StringComparison.Ordinal)
            || commandId.StartsWith("mailings.preview.previous", StringComparison.Ordinal)
            || commandId.StartsWith("mailings.preview.next", StringComparison.Ordinal)
            || commandId.StartsWith("mailings.preview.last", StringComparison.Ordinal)
            || commandId.StartsWith("mailings.preview.find", StringComparison.Ordinal))
        {
            return EditOperationKind.None;
        }

        // 保护设置命令由命令处理器携带密码载荷显式校验，避免统一门禁在无密码上下文误拒。
        if (commandId == EditorReviewCommandIds.Protect.RestrictEditing)
        {
            return EditOperationKind.None;
        }

        if (commandId == EditorHomeCommandIds.Editing.Undo
            || commandId == EditorHomeCommandIds.Editing.Redo)
        {
            return EditOperationKind.UndoRedo;
        }

        if (commandId.StartsWith("review.comments.", StringComparison.Ordinal))
        {
            return EditOperationKind.CommentEdit;
        }

        if (commandId == EditorReviewCommandIds.Tracking.TrackChangesToggle)
        {
            return EditOperationKind.RevisionToggle;
        }

        if (commandId.StartsWith("review.changes.accept", StringComparison.Ordinal)
            || commandId.StartsWith("review.changes.reject", StringComparison.Ordinal))
        {
            return EditOperationKind.RevisionAcceptReject;
        }

        if (commandId.StartsWith("font.case.", StringComparison.Ordinal)
            || commandId == EditorHomeCommandIds.Paragraph.Sort
            || commandId.StartsWith("clipboard.paste", StringComparison.Ordinal)
            || commandId == EditorHomeCommandIds.Clipboard.Cut
            || commandId.StartsWith("edit.replace", StringComparison.Ordinal)
            || commandId.StartsWith("insert.", StringComparison.Ordinal)
            || commandId.StartsWith("table.", StringComparison.Ordinal)
            || commandId.StartsWith("refs.", StringComparison.Ordinal)
            || commandId.StartsWith("mailings.", StringComparison.Ordinal)
            || commandId.StartsWith("draw.", StringComparison.Ordinal)
            || commandId == EditorReviewCommandIds.Proofing.ApplySuggestion)
        {
            return EditOperationKind.TextEdit;
        }

        if (commandId.StartsWith("font.", StringComparison.Ordinal)
            || commandId.StartsWith("para.", StringComparison.Ordinal)
            || commandId.StartsWith("style.", StringComparison.Ordinal)
            || commandId.StartsWith("layout.", StringComparison.Ordinal)
            || commandId.StartsWith("design.", StringComparison.Ordinal)
            || commandId == EditorReviewCommandIds.Language.SetLanguage)
        {
            return EditOperationKind.Formatting;
        }

        return EditOperationKind.TextEdit;
    }

    public EditOperationKind ClassifyCommand(IEditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command is ICommandIdCarrier carrier)
        {
            return ClassifyCommandId(carrier.CommandId);
        }

        return command switch
        {
            MoveLeftCommand or MoveRightCommand or MoveUpCommand or MoveDownCommand
                or MoveLineStartCommand or MoveLineEndCommand or MoveDocumentStartCommand
                or MoveDocumentEndCommand or MovePageUpCommand or MovePageDownCommand
                or SelectAllCommand or SetCaretFromPointCommand or SelectWordFromPointCommand
                or SelectParagraphFromPointCommand => EditOperationKind.None,
            _ => EditOperationKind.TextEdit
        };
    }
}
