using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProEdit.Word.Editor.Recovery;

/// <summary>恢复快照策略：数量、容量与节流均可由宿主配置。</summary>
public sealed class DocumentRecoveryOptions
{
    /// <summary>是否启用恢复快照。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>每文档保留的有效快照数量。</summary>
    public int MaxSnapshotsPerDocument { get; init; } = 3;

    /// <summary>恢复目录总容量上限（字节）。</summary>
    public long MaxTotalBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>两次快照之间的最小间隔。</summary>
    public TimeSpan MinimumInterval { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// 恢复快照清单。不包含文档内容与密码，仅保存定位、版本与校验信息。
/// </summary>
public sealed record DocumentRecoveryManifest(
    int FormatVersion,
    Guid DocumentId,
    string? SourceLocation,
    string? BaselineStorageVersion,
    DateTimeOffset CreatedAtUtc,
    long ContentLength,
    string Checksum)
{
    /// <summary>当前清单格式版本。</summary>
    public const int CurrentFormatVersion = 1;
}

/// <summary>一条恢复快照的清单与文件位置。</summary>
public sealed class DocumentRecoveryEntry
{
    public required string SnapshotPath { get; init; }
    public required string ManifestPath { get; init; }
    public required DocumentRecoveryManifest Manifest { get; init; }
}

/// <summary>
/// 恢复快照存储。快照与正式文件相互独立，不得覆盖正式文档。
/// </summary>
public interface IDocumentRecoveryStore
{
    /// <summary>写入一份快照；在校验通过前不暴露为有效快照。</summary>
    ValueTask<DocumentRecoveryEntry> SaveAsync(
        Guid documentId,
        string? sourceLocation,
        string? baselineStorageVersion,
        ReadOnlyMemory<byte> content,
        DateTimeOffset createdAtUtc,
        CancellationToken token);

    /// <summary>列出指定文档的有效快照，按时间倒序。</summary>
    ValueTask<IReadOnlyList<DocumentRecoveryEntry>> ListAsync(Guid documentId, CancellationToken token);

    /// <summary>列出所有文档的有效快照，按时间倒序。</summary>
    ValueTask<IReadOnlyList<DocumentRecoveryEntry>> ListAllAsync(CancellationToken token);

    /// <summary>读取快照内容并校验校验和；损坏时返回 null 并隔离。</summary>
    ValueTask<byte[]?> ReadContentAsync(DocumentRecoveryEntry entry, CancellationToken token);

    /// <summary>返回指定文档最新的完整快照。</summary>
    ValueTask<DocumentRecoveryEntry?> FindLatestValidAsync(Guid documentId, CancellationToken token);

    /// <summary>返回所有文档中最新且完整的快照。</summary>
    ValueTask<DocumentRecoveryEntry?> FindLatestValidAsync(CancellationToken token);

    /// <summary>移除指定文档的全部快照。</summary>
    ValueTask DiscardAsync(Guid documentId, CancellationToken token);
}

/// <summary>恢复目录超过容量上限时抛出，由宿主提示用户处理。</summary>
public sealed class DocumentRecoveryCapacityExceededException : IOException
{
    public DocumentRecoveryCapacityExceededException(long maxTotalBytes, long requiredBytes)
        : base($"恢复目录容量超限：上限 {maxTotalBytes} 字节，本次至少需要 {requiredBytes} 字节。")
    {
        MaxTotalBytes = maxTotalBytes;
        RequiredBytes = requiredBytes;
    }

    public long MaxTotalBytes { get; }
    public long RequiredBytes { get; }
}

/// <summary>恢复清单的 JSON 源生成上下文，避免运行时反射。</summary>
[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(DocumentRecoveryManifest))]
internal sealed partial class DocumentRecoveryJsonContext : JsonSerializerContext
{
}

/// <summary>恢复目录的默认位置。</summary>
public static class DocumentRecoveryPaths
{
    /// <summary>当前用户的本地应用数据下的恢复目录。</summary>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProEdit",
        "Word",
        "Recovery");
}
