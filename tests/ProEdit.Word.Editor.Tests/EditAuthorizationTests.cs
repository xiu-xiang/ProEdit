using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>F27 限制编辑：统一授权门禁、事务提交复核与权限动态变化测试。</summary>
public sealed class EditAuthorizationTests
{
    [Fact]
    public async Task ReadOnlyProtection_DeniesKeyboardMenuClipboardAndUndo_KeepsModelHistoryDirtyUnchanged()
    {
        var (editor, dispatcher, router, history, services) = CreateEditor();
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.ReadOnly)));

        var state = services.GetRequired<IEditorDocumentState>();
        state.MarkSaved();
        var version = history.Version;
        var isDirty = state.IsDirty;
        var canUndo = history.CanUndo;

        Assert.False(router.CanExecute(EditorHomeCommandIds.Font.BoldToggle));
        Assert.False(router.CanExecute(EditorHomeCommandIds.Editing.ReplaceAll));
        Assert.False(router.CanExecute(EditorHomeCommandIds.Clipboard.Paste));
        Assert.False(router.CanExecute(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.False(router.CanExecute(EditorHomeCommandIds.Editing.Undo));
        Assert.False(router.CanExecute(EditorInsertCommandIds.Pages.PageBreak));
        Assert.False(router.CanExecute(EditorViewCommandIds.Macros.RecordMacro));
        Assert.True(router.CanExecute(EditorHomeCommandIds.Editing.Find));

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        dispatcher.Dispatch(new InsertTextCommand("X"), editor);
        Assert.False(await router.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle));
        Assert.False(await router.ExecuteAsync(
            EditorHomeCommandIds.Editing.ReplaceAll,
            new EditorReplaceQuery("Alpha", "Omega", false, false)));
        Assert.False(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.False(await router.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.False(await router.ExecuteAsync(EditorViewCommandIds.Macros.RecordMacro));

        Assert.Equal(new[] { "Alpha", "Beta" }, GetTexts(editor.Document));
        Assert.Equal(version, history.Version);
        Assert.Equal(isDirty, state.IsDirty);
        Assert.Equal(canUndo, history.CanUndo);
    }

    [Fact]
    public async Task CommentsProtection_AllowsCommentEditsOnly()
    {
        var (editor, _, router, _, _) = CreateEditor();
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.Comments)));

        Assert.True(router.CanExecute(EditorReviewCommandIds.Comments.NewComment));
        Assert.False(router.CanExecute(EditorHomeCommandIds.Font.BoldToggle));
        Assert.False(router.CanExecute(EditorHomeCommandIds.Editing.ReplaceAll));

        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Comments.NewComment,
            new EditorCommentInsertRequest("review note")));
        Assert.Single(editor.Document.Comments);
        Assert.Equal(new[] { "Beta" }, GetTexts(editor.Document).Skip(1));
        Assert.Contains("Alpha", GetTexts(editor.Document)[0]);
    }

    [Fact]
    public async Task FormsProtection_AllowsContentControlFill_RejectsOrdinaryTextEdits()
    {
        var (editor, dispatcher, router, _, _) = CreateEditor();
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.Forms)));

        Assert.False(router.CanExecute(EditorHomeCommandIds.Font.BoldToggle));
        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        dispatcher.Dispatch(new InsertTextCommand("X"), editor);
        Assert.Equal(new[] { "Alpha", "Beta" }, GetTexts(editor.Document));

        var gate = new EditAuthorizationGate { Authorization = new DocumentEditAuthorization() };
        var allowed = gate.Check(editor, EditOperationKind.ContentControlFill);
        Assert.True(allowed.Allowed);
        var denied = gate.Check(editor, EditOperationKind.TextEdit);
        Assert.False(denied.Allowed);
    }

    [Fact]
    public async Task TrackedChangesProtection_AllowsTextEdits_RejectsAcceptRejectAndUndo()
    {
        var (editor, dispatcher, router, history, services) = CreateEditor();
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.TrackedChanges)));
        Assert.True(editor.Document.TrackChangesEnabled);
        services.GetRequired<IEditorDocumentState>().MarkSaved();

        editor.SetSelection(new TextRange(new TextPosition(0, 5), new TextPosition(0, 5)));
        dispatcher.Dispatch(new InsertTextCommand("!"), editor);

        Assert.Equal("Alpha!", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        Assert.NotEmpty(editor.Document.Revisions.Timeline);
        Assert.False(router.CanExecute(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.False(router.CanExecute(EditorHomeCommandIds.Editing.Undo));
        Assert.False(await router.ExecuteAsync(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.False(await router.ExecuteAsync(EditorHomeCommandIds.Editing.Undo));
        Assert.NotEmpty(editor.Document.Revisions.Timeline);
        Assert.True(services.GetRequired<IEditorDocumentState>().IsDirty);
        Assert.True(history.CanUndo);
    }

    [Fact]
    public async Task EditableRange_AllowsInsideEdits_RejectsCrossBoundaryPasteDeleteAndReplaceAll()
    {
        var (editor, dispatcher, router, history, services) = CreateEditor();
        var range = new EditableRange
        {
            Id = 1,
            EditorGroup = "everyone",
            StartParagraphIndex = 1,
            StartOffset = 0,
            EndParagraphIndex = 1,
            EndOffset = 4
        };
        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(
                EditProtectionMode.ReadOnly,
                editableRanges: new[] { range },
                replaceEditableRanges: true)));
        services.GetRequired<IEditorDocumentState>().MarkSaved();
        var version = history.Version;

        // 跨越可编辑范围边界的删除被拒绝，模型/历史/脏状态不变。
        editor.SetSelection(new TextRange(new TextPosition(0, 2), new TextPosition(1, 2)));
        dispatcher.Dispatch(new DeleteForwardCommand(), editor);
        Assert.Equal(new[] { "Alpha", "Beta" }, GetTexts(editor.Document));
        Assert.Equal(version, history.Version);
        Assert.False(services.GetRequired<IEditorDocumentState>().IsDirty);

        // ReplaceAll 覆盖整篇文档，不被视为落在单个可编辑范围内。
        Assert.False(await router.ExecuteAsync(
            EditorHomeCommandIds.Editing.ReplaceAll,
            new EditorReplaceQuery("Beta", "Gamma", false, false)));
        Assert.Equal(new[] { "Alpha", "Beta" }, GetTexts(editor.Document));

        // 完全落在可编辑范围内的编辑允许。
        editor.SetSelection(new TextRange(new TextPosition(1, 0), new TextPosition(1, 4)));
        dispatcher.Dispatch(new InsertTextCommand("V"), editor);
        Assert.Equal(new[] { "Alpha", "V" }, GetTexts(editor.Document));
    }

    [Fact]
    public void CommitTimeAuthorizationChange_RollsBackSnapshotAndHistory()
    {
        var (editor, dispatcher, router, history, services) = CreateEditor();
        editor.SetSelection(new TextRange(new TextPosition(0, 5), new TextPosition(0, 5)));
        services.GetRequired<IEditorDocumentState>().MarkSaved();
        var version = history.Version;

        dispatcher.Dispatch(new EnableProtectionDuringExecutionCommand(), editor);

        Assert.Equal(new[] { "Alpha", "Beta" }, GetTexts(editor.Document));
        Assert.Equal(version, history.Version);
        Assert.False(history.CanUndo);
        Assert.False(services.GetRequired<IEditorDocumentState>().IsDirty);
        Assert.Equal("Alpha", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));
        _ = router;
    }

    [Fact]
    public async Task PasswordProtectedSettings_RequireHostCredentialVerification()
    {
        var (editor, _, router, _, _) = CreateEditor();
        editor.Document.Protection.EditMode = "readOnly";
        editor.Document.Protection.Enforcement = true;
        editor.Document.Protection.Hash = "SGFzaA==";

        await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.None));
        Assert.Equal("readOnly", editor.Document.Protection.EditMode);

        var (credentialEditor, _, credentialRouter, _, _) = CreateEditor(
            credential: new FakeCredentialService("secret"));
        credentialEditor.Document.Protection.EditMode = "readOnly";
        credentialEditor.Document.Protection.Enforcement = true;
        credentialEditor.Document.Protection.Hash = "SGFzaA==";

        await credentialRouter.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.None, password: "wrong"));
        Assert.Equal("readOnly", credentialEditor.Document.Protection.EditMode);
        Assert.True(await credentialRouter.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.None, password: "secret")));
        Assert.Null(credentialEditor.Document.Protection.EditMode);
        Assert.Null(credentialEditor.Document.Protection.Hash);
    }

    [Fact]
    public async Task EnvironmentPrincipal_AllowsCustomEditableRangeForCurrentUser()
    {
        var (editor, dispatcher, router, _, _) = CreateEditor();
        var ownRange = new EditableRange
        {
            Id = 10,
            EditorGroup = "custom",
            Editor = Environment.UserName,
            StartParagraphIndex = 1,
            StartOffset = 0,
            EndParagraphIndex = 1,
            EndOffset = 4
        };
        var otherRange = new EditableRange
        {
            Id = 11,
            EditorGroup = "custom",
            Editor = "other-user-not-current",
            StartParagraphIndex = 0,
            StartOffset = 0,
            EndParagraphIndex = 0,
            EndOffset = 5
        };
        await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(
                EditProtectionMode.ReadOnly,
                editableRanges: new[] { ownRange, otherRange },
                replaceEditableRanges: true));

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        dispatcher.Dispatch(new InsertTextCommand("X"), editor);
        Assert.Equal("Alpha", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(0)));

        editor.SetSelection(new TextRange(new TextPosition(1, 0), new TextPosition(1, 4)));
        dispatcher.Dispatch(new InsertTextCommand("X"), editor);
        Assert.Equal("X", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(1)));
    }

    [Fact]
    public async Task EditableRangeAnchors_MigrateOnParagraphSplitAndInsertion()
    {
        var (editor, dispatcher, router, _, _) = CreateEditor();
        var range = new EditableRange
        {
            Id = 1,
            EditorGroup = "everyone",
            StartParagraphIndex = 1,
            StartOffset = 0,
            EndParagraphIndex = 1,
            EndOffset = 4
        };
        await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(
                EditProtectionMode.ReadOnly,
                editableRanges: new[] { range },
                replaceEditableRanges: true));

        editor.SetSelection(new TextRange(new TextPosition(0, 5), new TextPosition(0, 5)));
        editor.InsertParagraphBreak();
        var stored = editor.Document.EditableRanges[1];
        Assert.Equal(2, stored.StartParagraphIndex);
        Assert.Equal(2, stored.EndParagraphIndex);
        Assert.Equal(0, stored.StartOffset);
        Assert.Equal(4, stored.EndOffset);

        editor.SetSelection(new TextRange(new TextPosition(2, 0), new TextPosition(2, 0)));
        dispatcher.Dispatch(new InsertTextCommand("XY"), editor);
        Assert.Equal("XYBeta", DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(2)));
        Assert.Equal(0, stored.StartOffset);
        Assert.Equal(6, stored.EndOffset);
        Assert.True(stored.Contains(new TextRange(new TextPosition(2, 0), new TextPosition(2, 6))));
        Assert.False(stored.Contains(new TextRange(new TextPosition(2, 0), new TextPosition(2, 7))));
    }

    [Fact]
    public void Classifier_DistinguishesOperationKinds()
    {
        var classifier = new WordEditOperationClassifier();
        Assert.Equal(EditOperationKind.None, classifier.ClassifyCommandId(EditorHomeCommandIds.Editing.Find));
        Assert.Equal(EditOperationKind.UndoRedo, classifier.ClassifyCommandId(EditorHomeCommandIds.Editing.Undo));
        Assert.Equal(EditOperationKind.CommentEdit, classifier.ClassifyCommandId(EditorReviewCommandIds.Comments.NewComment));
        Assert.Equal(EditOperationKind.RevisionToggle, classifier.ClassifyCommandId(EditorReviewCommandIds.Tracking.TrackChangesToggle));
        Assert.Equal(EditOperationKind.RevisionAcceptReject, classifier.ClassifyCommandId(EditorReviewCommandIds.Changes.AcceptAll));
        Assert.Equal(EditOperationKind.Formatting, classifier.ClassifyCommandId(EditorHomeCommandIds.Font.BoldToggle));
        Assert.Equal(EditOperationKind.TextEdit, classifier.ClassifyCommandId(EditorHomeCommandIds.Editing.ReplaceAll));
        Assert.Equal(EditOperationKind.None, classifier.ClassifyCommandId(EditorReviewCommandIds.Protect.RestrictEditing));
        Assert.Equal(EditOperationKind.MacroExecution, classifier.ClassifyCommandId(EditorViewCommandIds.Macros.RecordMacro));
    }

    private static (EditorController Editor, EditorCommandDispatcher Dispatcher, EditorCommandRouterAdapter Router, EditorCommandHistory History, EditorServices Services)
        CreateEditor(IEditPrincipalProvider? principal = null, IEditProtectionCredentialService? credential = null)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("Alpha"));
        document.Blocks.Add(new ParagraphBlock("Beta"));

        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var services = new EditorServices();
        if (principal is not null)
        {
            services.Register(principal);
        }

        if (credential is not null)
        {
            services.Register(credential);
        }

        var dispatcher = new EditorCommandDispatcher();
        var router = EditorHomeServiceRegistry.Register(services, dispatcher, editor);
        var history = Assert.IsType<EditorCommandHistory>(dispatcher.History);
        return (editor, dispatcher, router, history, services);
    }

    private static string[] GetTexts(Document document) => document.Blocks
        .OfType<ParagraphBlock>()
        .Select(static paragraph => DocumentEditHelpers.GetParagraphText(paragraph))
        .ToArray();

    /// <summary>在事务执行中途动态启用保护，用于验证提交前复核。</summary>
    private sealed class EnableProtectionDuringExecutionCommand : IEditorUndoableCommand
    {
        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session)
        {
            session.InsertText("!");
            session.Document.Protection.EditMode = "readOnly";
            session.Document.Protection.Enforcement = true;
        }
    }

    private sealed class FakeCredentialService : IEditProtectionCredentialService
    {
        private readonly string _password;

        public FakeCredentialService(string password)
        {
            _password = password;
        }

        public bool VerifyPassword(string password, DocumentProtectionSettings protection)
        {
            return string.Equals(password, _password, StringComparison.Ordinal);
        }

        public void ApplyPassword(string password, DocumentProtectionSettings protection)
        {
            _ = password;
            _ = protection;
        }
    }
}
