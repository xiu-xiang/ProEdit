using System.IO;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

/// <summary>将 Avalonia 存储提供器适配为示例自有的文件接口。</summary>
public sealed class AvaloniaSampleDocumentStorage(Func<TopLevel?> owner) : ISampleDocumentStorage
{
    private IStorageProvider Storage => (owner() ?? throw new InvalidOperationException("窗口尚未就绪。")).StorageProvider;
    private static FilePickerFileType DocxType => new("Word 文档") { Patterns = new[] { "*.docx" } };

    /// <inheritdoc />
    public async Task<ISampleDocumentFile?> PickOpenAsync()
    {
        if (!Storage.CanOpen) throw new NotSupportedException("当前平台不支持打开文件对话框。");
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "打开 Word 文档", AllowMultiple = false, FileTypeFilter = new[] { DocxType }
        });
        return files.Count == 0 ? null : new StorageFile(files[0]);
    }

    /// <inheritdoc />
    public async Task<ISampleDocumentFile?> PickImageAsync()
    {
        if (!Storage.CanOpen) throw new NotSupportedException("当前平台不支持图片选择。");
        var files = await Storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "插入图片", AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("PNG / JPEG 图片") { Patterns = new[] { "*.png", "*.jpg", "*.jpeg" } } }
        });
        return files.Count == 0 ? null : new StorageFile(files[0]);
    }

    /// <inheritdoc />
    public async Task<ISampleDocumentFile?> PickSaveAsync(string suggestedName, string title)
    {
        if (!Storage.CanSave) throw new NotSupportedException("当前平台不支持保存文件对话框。");
        var file = await Storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title, SuggestedFileName = suggestedName, DefaultExtension = "docx",
            FileTypeChoices = new[] { DocxType }, ShowOverwritePrompt = true
        });
        return file is null ? null : new StorageFile(file);
    }

    // 文件句柄的生命周期由保存服务管理；适配层不持有当前文档状态。
    private sealed class StorageFile(IStorageFile file) : ISampleDocumentFile
    {
        public string Name => file.Name;
        public Task<Stream> OpenReadAsync() => file.OpenReadAsync();
        public Task<Stream> OpenWriteAsync() => file.OpenWriteAsync();
        public void Dispose() => file.Dispose();
    }
}
