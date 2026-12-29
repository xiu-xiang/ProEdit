using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Language;

/// <summary>朗读播放状态。</summary>
public enum SpeechPlaybackState
{
    Idle,
    Speaking,
    Paused
}

/// <summary>当前朗读高亮范围：绑定到发起朗读的文档实例，文档替换后不得沿用旧高亮。</summary>
public sealed record SpeechHighlight(Document Document, TextRange Range);

/// <summary>
/// 朗读播放控制器：管理宿主语音会话、暂停/恢复/停止、范围高亮与文档生命周期。
/// 停止、完成或文档关闭后立即清除高亮并释放会话，避免旧文档残留高亮。
/// </summary>
public sealed class SpeechPlaybackController : IAsyncDisposable
{
    private readonly IEditorMutableSession _session;
    private ISpeechPlaybackSession? _playback;
    private bool _isPaused;

    public SpeechPlaybackController(IEditorMutableSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    public SpeechPlaybackState State { get; private set; } = SpeechPlaybackState.Idle;

    public SpeechHighlight? Highlight { get; private set; }

    public string? LastError { get; private set; }

    public event EventHandler? StateChanged;

    /// <summary>启动朗读；无语音引擎、空选区或引擎失败均返回明确失败结果且不设置高亮。</summary>
    public async ValueTask<SpeechStartResult> StartAsync(
        ISpeechService? service,
        string text,
        string? language,
        TextRange range,
        CancellationToken cancellationToken = default)
    {
        if (service is null || !service.IsAvailable)
        {
            LastError = "当前宿主未提供可用的语音朗读引擎。";
            return SpeechStartResult.Unavailable(LastError);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            LastError = "请先选择要朗读的文本。";
            return SpeechStartResult.Fail(SpeechFailure.EmptySelection, LastError);
        }

        await StopAsync(cancellationToken);

        SpeechStartResult result;
        try
        {
            result = await service.StartAsync(new SpeechRequest(text, language), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            LastError = "语音朗读启动已取消。";
            return SpeechStartResult.Fail(SpeechFailure.Canceled, LastError);
        }
        catch (Exception ex)
        {
            LastError = "语音引擎启动失败：" + ex.Message;
            return SpeechStartResult.Fail(SpeechFailure.Failed, LastError);
        }

        if (!result.Succeeded || result.Session is null)
        {
            LastError = result.ErrorMessage ?? "语音引擎启动失败。";
            return result;
        }

        _playback = result.Session;
        _playback.Completed += OnPlaybackCompleted;
        _isPaused = false;
        State = SpeechPlaybackState.Speaking;
        Highlight = new SpeechHighlight(_session.Document, range.Normalize());
        LastError = null;
        RaiseStateChanged();
        return result;
    }

    public async ValueTask<SpeechControlResult> PauseAsync()
    {
        if (_playback is null)
        {
            return SpeechControlResult.Error(SpeechFailure.NoActiveSession, "当前没有正在进行的朗读。");
        }

        try
        {
            await _playback.PauseAsync();
            _isPaused = true;
            State = SpeechPlaybackState.Paused;
            RaiseStateChanged();
            return SpeechControlResult.Ok();
        }
        catch (Exception ex)
        {
            return SpeechControlResult.Error(SpeechFailure.Failed, "暂停朗读失败：" + ex.Message);
        }
    }

    public async ValueTask<SpeechControlResult> ResumeAsync()
    {
        if (_playback is null)
        {
            return SpeechControlResult.Error(SpeechFailure.NoActiveSession, "当前没有可恢复的朗读。");
        }

        try
        {
            await _playback.ResumeAsync();
            _isPaused = false;
            State = SpeechPlaybackState.Speaking;
            RaiseStateChanged();
            return SpeechControlResult.Ok();
        }
        catch (Exception ex)
        {
            return SpeechControlResult.Error(SpeechFailure.Failed, "恢复朗读失败：" + ex.Message);
        }
    }

    /// <summary>停止朗读并立即清除高亮；即使语音引擎停止失败，也不会保留旧文档高亮。</summary>
    public async ValueTask<SpeechControlResult> StopAsync(CancellationToken cancellationToken = default)
    {
        var playback = _playback;
        _playback = null;
        _isPaused = false;
        State = SpeechPlaybackState.Idle;
        var hadHighlight = Highlight is not null;
        Highlight = null;
        if (playback is not null)
        {
            playback.Completed -= OnPlaybackCompleted;
            RaiseStateChanged();
            try
            {
                await playback.StopAsync(cancellationToken);
                await playback.DisposeAsync();
                LastError = null;
                return SpeechControlResult.Ok();
            }
            catch (Exception ex)
            {
                LastError = "停止朗读失败：" + ex.Message;
                return SpeechControlResult.Error(SpeechFailure.Failed, LastError);
            }
        }

        if (hadHighlight)
        {
            RaiseStateChanged();
        }

        return SpeechControlResult.Ok();
    }

    /// <summary>文档替换/关闭时调用：若高亮属于非活动文档，立即停止并清除高亮。</summary>
    public async ValueTask<bool> CancelIfDocumentInactiveAsync(Document? activeDocument)
    {
        if (Highlight is null)
        {
            return false;
        }

        if (activeDocument is not null && ReferenceEquals(Highlight.Document, activeDocument))
        {
            return false;
        }

        await StopAsync();
        return true;
    }

    private void OnPlaybackCompleted(object? sender, EventArgs e)
    {
        var playback = _playback;
        _playback = null;
        _isPaused = false;
        State = SpeechPlaybackState.Idle;
        Highlight = null;
        if (playback is not null)
        {
            playback.Completed -= OnPlaybackCompleted;
            _ = DisposePlaybackAsync(playback);
        }

        RaiseStateChanged();
    }

    private static async Task DisposePlaybackAsync(ISpeechPlaybackSession playback)
    {
        try
        {
            await playback.DisposeAsync();
        }
        catch (Exception)
        {
            // 完成后的释放失败不影响已清除的高亮与状态。
        }
    }

    private void RaiseStateChanged()
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        StateChanged = null;
    }
}
