namespace ProEdit.Word.Editor.Storage;

/// <summary>
/// 宿主定义的文档位置标识。核心不假定它一定是本地文件路径，
/// 显示名称与日志都不应直接暴露文档内容。
/// </summary>
public readonly record struct DocumentLocation(string Id, string? DisplayName = null)
{
    /// <summary>用于界面展示的名称；未提供时退回标识本身。</summary>
    public string DisplayNameOrDefault => string.IsNullOrWhiteSpace(DisplayName) ? Id : DisplayName;
}

/// <summary>
/// 文档存储版本，可表示文件指纹或远程 ETag。用于检测外部改写。
/// </summary>
public readonly record struct StorageVersion(string Value)
{
    public override string ToString() => Value;
}

/// <summary>
/// 文档存储抽象：读取流，以及带期望版本的原子写入。
/// </summary>
public interface IDocumentStorage
{
    /// <summary>读取当前位置的版本；位置不存在时返回 false。</summary>
    bool TryGetVersion(string path, out StorageVersion version);

    /// <summary>打开只读内容流。</summary>
    ValueTask<Stream> OpenReadAsync(DocumentLocation location, CancellationToken token);

    /// <summary>
    /// 开始一次写入会话。若 <paramref name="expectedVersion"/> 与当前存储版本不一致，
    /// 实现应抛出 <see cref="DocumentStorageConflictException"/>，不得覆盖已有内容。
    /// </summary>
    ValueTask<IWriteSession> BeginWriteAsync(
        DocumentLocation location,
        StorageVersion? expectedVersion,
        CancellationToken token);
}

/// <summary>
/// 一次写入会话。未调用 <see cref="CommitAsync"/> 即释放时，正式目标必须保持不变。
/// </summary>
public interface IWriteSession : IAsyncDisposable
{
    /// <summary>写入目标内容；调用方写入完成后调用 <see cref="CommitAsync"/>。</summary>
    Stream Content { get; }

    /// <summary>提交并返回新的存储版本。</summary>
    ValueTask<StorageVersion> CommitAsync(CancellationToken token);
}

/// <summary>期望版本与实际存储版本不一致时抛出。</summary>
public sealed class DocumentStorageConflictException : IOException
{
    public DocumentStorageConflictException(string location, StorageVersion? expectedVersion, StorageVersion? actualVersion)
        : base($"文档已被外部修改：{location}")
    {
        Location = location;
        ExpectedVersion = expectedVersion;
        ActualVersion = actualVersion;
    }

    /// <summary>发生冲突的文档位置。</summary>
    public string Location { get; }

    /// <summary>宿主提供的期望版本。</summary>
    public StorageVersion? ExpectedVersion { get; }

    /// <summary>存储中的实际版本；目标不存在时为 null。</summary>
    public StorageVersion? ActualVersion { get; }
}
