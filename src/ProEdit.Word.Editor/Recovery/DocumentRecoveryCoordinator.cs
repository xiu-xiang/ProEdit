using ProEdit.Word.Editor.Diagnostics;

namespace ProEdit.Word.Editor.Recovery;

/// <summary>
/// 单个文档会话的恢复快照协调器：负责节流、并发抑制与诊断上报。
/// 快照内容由调用方提供，通常是在编辑线程取得一致快照后序列化的 DOCX 字节。
/// </summary>
public sealed class DocumentRecoveryCoordinator
{
    private readonly IDocumentRecoveryStore _store;
    private readonly Func<CancellationToken, ValueTask<byte[]>> _captureSnapshot;
    private readonly DocumentRecoveryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Action<EditorDiagnostic>? _diagnosticSink;
    private DateTimeOffset _lastSnapshotAt = DateTimeOffset.MinValue;
    private int _capturing;
    private bool _disposed;

    public DocumentRecoveryCoordinator(
        IDocumentRecoveryStore store,
        Guid documentId,
        string? sourceLocation,
        string? baselineStorageVersion,
        Func<CancellationToken, ValueTask<byte[]>> captureSnapshot,
        DocumentRecoveryOptions? options = null,
        TimeProvider? timeProvider = null,
        Action<EditorDiagnostic>? diagnosticSink = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _captureSnapshot = captureSnapshot ?? throw new ArgumentNullException(nameof(captureSnapshot));
        _options = options ?? new DocumentRecoveryOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _diagnosticSink = diagnosticSink;
        DocumentId = documentId;
        SourceLocation = sourceLocation;
        BaselineStorageVersion = baselineStorageVersion;
    }

    /// <summary>当前会话文档标识。</summary>
    public Guid DocumentId { get; }

    /// <summary>源文档位置；未保存文档为 null。</summary>
    public string? SourceLocation { get; }

    /// <summary>会话基线存储版本，用于恢复时判断源文件是否已变化。</summary>
    public string? BaselineStorageVersion { get; private set; }

    /// <summary>更新基线版本（保存成功后调用）。</summary>
    public void UpdateBaseline(string? baselineStorageVersion)
    {
        BaselineStorageVersion = baselineStorageVersion;
    }

    /// <summary>
    /// 请求一次快照。若未启用、仍在节流间隔内或已有快照在执行，则直接返回 false。
    /// 失败不会向调用方抛异常，而是通过诊断上报。
    /// </summary>
    public async ValueTask<bool> TryCaptureAsync(CancellationToken token = default)
    {
        if (_disposed || !_options.Enabled)
        {
            return false;
        }

        if (Interlocked.CompareExchange(ref _capturing, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_lastSnapshotAt != DateTimeOffset.MinValue
                && now - _lastSnapshotAt < _options.MinimumInterval)
            {
                return false;
            }

            byte[] content;
            try
            {
                content = await _captureSnapshot(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            if (content.Length == 0)
            {
                return false;
            }

            try
            {
                await _store.SaveAsync(
                        DocumentId,
                        SourceLocation,
                        BaselineStorageVersion,
                        content,
                        now,
                        token)
                    .ConfigureAwait(false);
                _lastSnapshotAt = now;
                return true;
            }
            catch (DocumentRecoveryCapacityExceededException ex)
            {
                Report(EditorDiagnosticCategory.ResourceLimit,
                    "恢复快照容量超限，未写入新快照。",
                    "请保存文档或清理恢复目录。",
                    ex.Message);
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                Report(EditorDiagnosticCategory.PlatformUnavailable,
                    "恢复目录不可写，未保存恢复快照。",
                    "请检查目录权限或在宿主中禁用恢复。",
                    ex.Message);
                return false;
            }
            catch (IOException ex)
            {
                Report(EditorDiagnosticCategory.ResourceLimit,
                    "写入恢复快照失败。",
                    "请检查磁盘空间后重试。",
                    ex.Message);
                return false;
            }
        }
        finally
        {
            Volatile.Write(ref _capturing, 0);
        }
    }

    /// <summary>移除本文档全部恢复快照。</summary>
    public ValueTask DiscardAsync(CancellationToken token = default)
    {
        return _store.DiscardAsync(DocumentId, token);
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private void Report(EditorDiagnosticCategory category, string message, string suggestedAction, string detail)
    {
        _diagnosticSink?.Invoke(new EditorDiagnostic(
            category,
            $"{message} {detail}",
            SourceLocation,
            suggestedAction,
            DocumentId));
    }
}
