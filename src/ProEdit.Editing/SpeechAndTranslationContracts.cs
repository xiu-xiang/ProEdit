namespace ProEdit.Editing;

/// <summary>语音朗读启动/控制失败分类，宿主必须按场景给出明确提示。</summary>
public enum SpeechFailure
{
    None,
    Unavailable,
    InvalidRequest,
    EmptySelection,
    Failed,
    Canceled,
    NoActiveSession
}

/// <summary>朗读请求：只提交已选择的文本与语言，不携带文档路径或载荷。</summary>
public sealed record SpeechRequest(string Text, string? Language);

/// <summary>一次朗读的可控会话；实现由宿主平台语音引擎或测试替身提供。</summary>
public interface ISpeechPlaybackSession : IAsyncDisposable
{
    bool IsPaused { get; }
    ValueTask PauseAsync(CancellationToken cancellationToken = default);
    ValueTask ResumeAsync(CancellationToken cancellationToken = default);
    ValueTask StopAsync(CancellationToken cancellationToken = default);
    event EventHandler? Completed;
}

/// <summary>朗读启动结果。</summary>
public sealed record SpeechStartResult(
    bool Succeeded,
    ISpeechPlaybackSession? Session,
    SpeechFailure Failure,
    string? ErrorMessage)
{
    public static SpeechStartResult Success(ISpeechPlaybackSession session) => new(true, session, SpeechFailure.None, null);

    public static SpeechStartResult Unavailable(string message) => new(false, null, SpeechFailure.Unavailable, message);

    public static SpeechStartResult Fail(SpeechFailure failure, string message) => new(false, null, failure, message);
}

/// <summary>朗读控制（暂停/恢复/停止）结果。</summary>
public sealed record SpeechControlResult(bool Succeeded, SpeechFailure Failure, string? ErrorMessage)
{
    public static SpeechControlResult Ok() => new(true, SpeechFailure.None, null);

    public static SpeechControlResult Error(SpeechFailure failure, string message) => new(false, failure, message);
}

/// <summary>宿主语音引擎契约；没有可用引擎时 IsAvailable=false，编辑器必须禁用/说明而非假装成功。</summary>
public interface ISpeechService
{
    bool IsAvailable { get; }

    ValueTask<SpeechStartResult> StartAsync(SpeechRequest request, CancellationToken cancellationToken = default);
}

/// <summary>翻译失败分类。</summary>
public enum TranslationFailure
{
    None,
    Unavailable,
    EmptySelection,
    InvalidRequest,
    ServiceFailed,
    Canceled,
    EmptyResult,
    StaleDocumentVersion
}

/// <summary>翻译请求：仅包含提交翻译的文本、源语言与目标语言。</summary>
public sealed record TranslationRequest(string Text, string? SourceLanguage, string TargetLanguage);

/// <summary>宿主翻译服务返回结果。</summary>
public sealed record TranslationResult(
    bool Succeeded,
    string? TranslatedText,
    TranslationFailure Failure,
    string? ErrorMessage)
{
    public static TranslationResult Success(string translatedText) => new(true, translatedText, TranslationFailure.None, null);

    public static TranslationResult Fail(TranslationFailure failure, string message) => new(false, null, failure, message);
}

/// <summary>宿主配置的翻译服务契约；未配置时编辑器返回明确不可用提示，文档保持不变。</summary>
public interface ITranslationService
{
    ValueTask<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>翻译命令载荷：由菜单/宿主指定目标语言与可选源语言。</summary>
public sealed record EditorTranslationRequest(string TargetLanguage, string? SourceLanguage = null);
