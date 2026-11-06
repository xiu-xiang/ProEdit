using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

/// <summary>隔离示例的文件选择和系统剪贴板能力。</summary>
public interface ISamplePlatformService
{
    /// <summary>当前成功打开或保存的文档名称；未绑定文件时为空。</summary>
    string? CurrentDocumentName => null;
    /// <summary>选择并导入 DOCX；取消时返回空值。</summary>
    Task<Document?> ImportAsync();
    /// <summary>选择位置导出 DOCX；返回是否完成。</summary>
    Task<bool> ExportAsync(Document document);
    /// <summary>保存到当前文件或另存为；取消时返回 false。</summary>
    Task<bool> SaveAsync(Document document, bool saveAs);
    /// <summary>清除当前文件目标，避免重置示例后覆盖原文档。</summary>
    void ResetSaveTarget();
    /// <summary>选择并验证图片，取消返回空值。</summary>
    Task<EditorImageInsertRequest?> PickImageAsync() => Task.FromResult<EditorImageInsertRequest?>(null);
    /// <summary>读取剪贴板纯文本。</summary>
    Task<string?> ReadTextAsync();
    /// <summary>写入剪贴板纯文本。</summary>
    Task WriteTextAsync(string text);
    /// <summary>读取带格式的剪贴板片段；不支持时返回空值，由调用方读取纯文本。</summary>
    Task<ClipboardContent?> ReadContentAsync() => Task.FromResult<ClipboardContent?>(null);
    /// <summary>写入格式化片段；仅支持文本的平台保留纯文本回退。</summary>
    Task WriteContentAsync(ClipboardContent content) => WriteTextAsync(ClipboardPlainTextSerializer.ToPlainText(content));
}
