using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.OpenXml;
using ProEdit.OpenXml.Encryption;
using ProEdit.Word.Editor.Editing;
using ProEdit.Word.Editor.Language;

namespace ProEdit.Word.Editor.Hosting;

/// <summary>打开文档 scope 的宿主配置；文本测量器等平台服务由宿主组合根注入。</summary>
public sealed class WordDocumentScopeOptions
{
    public ITextMeasurer? TextMeasurer { get; init; }

    public float ViewportWidth { get; init; } = 800f;

    public float ViewportHeight { get; init; } = 600f;

    /// <summary>打开密码加密 DOCX 时提供的密码；不保存到任何持久化位置。</summary>
    public string? Password { get; init; }

    public IClipboardService? ClipboardService { get; init; }

    public IEditorViewOptionsService? ViewOptionsService { get; init; }
}

/// <summary>文档状态变化通知；包含选区与可保存/修订状态，供宿主更新菜单与标题。</summary>
public sealed class WordDocumentStateChangedEventArgs : EventArgs
{
    public bool IsDirty { get; init; }

    public int ContentStateId { get; init; }

    public long Revision { get; init; }

    public TextRange Selection { get; init; }
}

/// <summary>
/// 可嵌入宿主使用的文档 scope：一次打开流、独立编辑/撤销、保存到宿主流、状态订阅与释放。
/// 实例之间不共享可变静态状态；释放后继续调用命令/保存会抛出 ObjectDisposedException。
/// </summary>
public sealed class WordDocumentScope : IAsyncDisposable
{
    private readonly EditorController _editor;
    private readonly EditorServices _services;
    private readonly EditorCommandDispatcher _dispatcher;
    private readonly EditorCommandRouterAdapter _router;
    private readonly string? _loadedPassword;
    private bool _disposed;

    private WordDocumentScope(
        EditorController editor,
        EditorServices services,
        EditorCommandDispatcher dispatcher,
        EditorCommandRouterAdapter router,
        IReadOnlyList<DocxImportDiagnostic> diagnostics,
        string? loadedPassword)
    {
        _editor = editor;
        _services = services;
        _dispatcher = dispatcher;
        _router = router;
        Diagnostics = diagnostics;
        _loadedPassword = loadedPassword;
    }

    /// <summary>当前文档模型。</summary>
    public Document Document => _editor.Document;

    /// <summary>导入诊断（未知/不支持内容等的明确记录）。</summary>
    public IReadOnlyList<DocxImportDiagnostic> Diagnostics { get; }

    public bool IsDisposed => _disposed;

    public bool IsDirty => TryGetDocumentState(out var state) && state.IsDirty;

    public int ContentStateId => TryGetDocumentState(out var state) ? state.ContentStateId : 0;

    public long Revision => TryGetDocumentState(out var state) ? state.Revision : 0;

    public TextRange Selection => _editor.Selection.Normalize();

    public EditorServices Services => _services;

    public event EventHandler<WordDocumentStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// 从 DOCX 流打开文档并创建独立编辑 scope。
    /// 加密文件未提供密码抛出 DocxEncryptionException(PasswordRequired)，密码错误抛出 InvalidPassword。
    /// </summary>
    public static async ValueTask<WordDocumentScope> OpenAsync(
        Stream input,
        WordDocumentScopeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(options);
        if (options.TextMeasurer is null)
        {
            throw new ArgumentException("宿主必须提供 ITextMeasurer 平台文本测量器。", nameof(options));
        }

        using var buffer = new MemoryStream();
        await input.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;

        string? password = options.Password;
        DocxImportResult import;
        if (DocxEncryptedPackage.IsEncrypted(buffer))
        {
            if (password is null)
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.PasswordRequired,
                    "该文档已使用密码加密，必须输入密码后才能打开。");
            }

            buffer.Position = 0;
            using var decrypted = new MemoryStream();
            DocxEncryptedPackage.Decrypt(buffer, decrypted, password);
            decrypted.Position = 0;
            import = new DocxImporter().LoadWithDiagnostics(decrypted);
        }
        else
        {
            buffer.Position = 0;
            import = new DocxImporter().LoadWithDiagnostics(buffer);
        }

        var document = import.Document
            ?? throw new InvalidDataException(import.Diagnostics.FirstOrDefault()?.Message ?? "无法导入 DOCX 文档。");
        var editor = new EditorController(options.TextMeasurer, document);
        editor.UpdateLayout(options.ViewportWidth, options.ViewportHeight);
        var services = new EditorServices();
        var dispatcher = new EditorCommandDispatcher();
        var router = EditorHomeServiceRegistry.Register(
            services,
            dispatcher,
            editor,
            clipboardService: options.ClipboardService,
            viewOptionsService: options.ViewOptionsService);
        var scope = new WordDocumentScope(editor, services, dispatcher, router, import.Diagnostics, password);
        editor.Changed += scope.OnEditorChanged;
        return scope;
    }

    /// <summary>选中指定范围；释放后调用抛出 ObjectDisposedException。</summary>
    public void SetSelection(TextRange selection)
    {
        ThrowIfDisposed();
        _editor.SetSelection(selection.Normalize());
    }

    /// <summary>在选区/光标位置插入文本并记入撤销历史；释放后调用抛出 ObjectDisposedException。</summary>
    public void InsertText(string text)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(text);
        _dispatcher.Dispatch(new InsertTextCommand(text), _editor);
    }

    /// <summary>通过公开命令路由执行命令；释放后抛出 ObjectDisposedException。</summary>
    public async ValueTask<bool> ExecuteCommandAsync(
        string commandId,
        object? payload = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        cancellationToken.ThrowIfCancellationRequested();
        return await _router.ExecuteAsync(commandId, payload);
    }

    public async ValueTask UndoAsync()
    {
        ThrowIfDisposed();
        if (_services.TryGet<IUndoRedoService>(out var undo))
        {
            await undo.UndoAsync();
        }
    }

    public async ValueTask RedoAsync()
    {
        ThrowIfDisposed();
        if (_services.TryGet<IUndoRedoService>(out var redo))
        {
            await redo.RedoAsync();
        }
    }

    /// <summary>
    /// 将当前文档导出到宿主输出流。未显式传入密码且文档以密码打开时沿用原密码继续加密；
    /// 保存成功后更新保存点状态。不会关闭宿主流。
    /// </summary>
    public async ValueTask SaveAsync(
        Stream output,
        string? password = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite)
        {
            throw new ArgumentException("输出流不可写。", nameof(output));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var savedStateId = ContentStateId;
        var snapshot = DocumentClone.Clone(_editor.Document);
        var effectivePassword = password ?? _loadedPassword;
        if (effectivePassword is null)
        {
            await Task.Run(() => new DocxExporter().Save(snapshot, output), cancellationToken);
        }
        else if (effectivePassword.Length == 0)
        {
            throw new ArgumentException("加密密码不能为空。", nameof(password));
        }
        else
        {
            using var plaintext = new MemoryStream();
            await Task.Run(() => new DocxExporter().Save(snapshot, plaintext), cancellationToken);
            plaintext.Position = 0;
            await Task.Run(() => DocxEncryptedPackage.Encrypt(plaintext, output, effectivePassword), cancellationToken);
        }

        if (_services.TryGet<IEditorDocumentState>(out var state))
        {
            state.MarkSaved(savedStateId);
        }

        RaiseStateChanged();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _editor.Changed -= OnEditorChanged;
        StateChanged = null;
        if (_services.TryGet<SpeechPlaybackController>(out var speech))
        {
            await speech.DisposeAsync();
        }
    }

    private bool TryGetDocumentState(out IEditorDocumentState state)
    {
        if (_services.TryGet<IEditorDocumentState>(out var resolved))
        {
            state = resolved;
            return true;
        }

        state = null!;
        return false;
    }

    private void OnEditorChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        if (_disposed)
        {
            return;
        }

        StateChanged?.Invoke(this, new WordDocumentStateChangedEventArgs
        {
            IsDirty = IsDirty,
            ContentStateId = ContentStateId,
            Revision = Revision,
            Selection = Selection
        });
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
