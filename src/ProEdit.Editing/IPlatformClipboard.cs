namespace ProEdit.Editing;

/// <summary>
/// 平台剪贴板的窄异步契约。共享编辑层只通过该接口访问系统剪贴板，
/// 状态查询与 CanExecute 不得调用这些方法。
/// </summary>
public interface IPlatformClipboard
{
    /// <summary>异步读取纯文本；失败或无内容返回 null。</summary>
    ValueTask<string?> ReadTextAsync(CancellationToken token = default);

    /// <summary>异步写入纯文本；返回是否成功。</summary>
    ValueTask<bool> WriteTextAsync(string text, CancellationToken token = default);

    /// <summary>按受支持格式优先级读取结构化内容；失败返回 null。</summary>
    ValueTask<ClipboardContent?> ReadContentAsync(CancellationToken token = default);

    /// <summary>写入结构化内容（应用格式/DOCX/RTF/HTML/纯文本）；返回是否成功。</summary>
    ValueTask<bool> WriteContentAsync(ClipboardContent content, CancellationToken token = default);
}
