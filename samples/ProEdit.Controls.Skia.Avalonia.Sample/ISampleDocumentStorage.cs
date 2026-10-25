using System.IO;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

/// <summary>隔离文件选择与流访问，供文档保存服务及其测试使用。</summary>
public interface ISampleDocumentStorage
{
    /// <summary>选择要打开的文件；取消返回空值。</summary>
    Task<ISampleDocumentFile?> PickOpenAsync();
    /// <summary>选择图片；取消返回空值。</summary>
    Task<ISampleDocumentFile?> PickImageAsync() => Task.FromResult<ISampleDocumentFile?>(null);
    /// <summary>选择保存位置；取消返回空值。</summary>
    Task<ISampleDocumentFile?> PickSaveAsync(string suggestedName, string title);
}

/// <summary>一个可保留到后续保存操作的文件访问凭据。</summary>
public interface ISampleDocumentFile : IDisposable
{
    /// <summary>显示名称。</summary>
    string Name { get; }
    /// <summary>打开读取流；调用者负责释放。</summary>
    Task<Stream> OpenReadAsync();
    /// <summary>打开写入流；调用者负责释放。</summary>
    Task<Stream> OpenWriteAsync();
}
