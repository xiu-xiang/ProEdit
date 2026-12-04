namespace ProEdit.Editing;

/// <summary>
/// 可查询最近一次写入是否成功的剪贴板服务。剪切命令据此决定是否删除选区，
/// 避免系统写入失败时仍删除原文。
/// </summary>
public interface IClipboardWriteResult
{
    /// <summary>最近一次 SetText/SetContent 是否失败。</summary>
    bool LastWriteFailed { get; }
}
