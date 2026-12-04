using System.Security.Cryptography;
using System.Text.Json;

namespace ProEdit.Word.Editor.Recovery;

/// <summary>
/// 基于本地目录的恢复快照存储。写入使用临时文件后重命名，
/// 未完整写入的快照不会被识别；损坏清单会被隔离而不是阻止启动。
/// </summary>
public sealed class FileDocumentRecoveryStore : IDocumentRecoveryStore
{
    private readonly string _rootDirectory;
    private readonly DocumentRecoveryOptions _options;

    public FileDocumentRecoveryStore(string rootDirectory, DocumentRecoveryOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
        {
            throw new ArgumentException("恢复目录不能为空。", nameof(rootDirectory));
        }

        _rootDirectory = Path.GetFullPath(rootDirectory);
        _options = options ?? new DocumentRecoveryOptions();
    }

    /// <summary>恢复目录根路径。</summary>
    public string RootDirectory => _rootDirectory;

    /// <inheritdoc />
    public async ValueTask<DocumentRecoveryEntry> SaveAsync(
        Guid documentId,
        string? sourceLocation,
        string? baselineStorageVersion,
        ReadOnlyMemory<byte> content,
        DateTimeOffset createdAtUtc,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var requiredBytes = ComputeTotalBytes() + content.Length;
        if (requiredBytes > _options.MaxTotalBytes)
        {
            throw new DocumentRecoveryCapacityExceededException(_options.MaxTotalBytes, requiredBytes);
        }

        var directory = GetDocumentDirectory(documentId);
        Directory.CreateDirectory(directory);

        var baseName = $"{createdAtUtc:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}";
        var snapshotPath = Path.Combine(directory, baseName + ".bin");
        var manifestPath = Path.Combine(directory, baseName + ".json");
        var tempSnapshotPath = snapshotPath + ".tmp";
        var tempManifestPath = manifestPath + ".tmp";

        try
        {
            // 内容先落盘并原子重命名，清单最后写；中途崩溃只会留下可忽略的孤立文件。
            await using (var stream = new FileStream(
                             tempSnapshotPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             64 * 1024,
                             useAsync: true))
            {
                await stream.WriteAsync(content, token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }

            File.Move(tempSnapshotPath, snapshotPath);

            var manifest = new DocumentRecoveryManifest(
                DocumentRecoveryManifest.CurrentFormatVersion,
                documentId,
                sourceLocation,
                baselineStorageVersion,
                createdAtUtc,
                content.Length,
                ComputeChecksum(content.Span));

            var json = JsonSerializer.Serialize(manifest, DocumentRecoveryJsonContext.Default.DocumentRecoveryManifest);
            await File.WriteAllTextAsync(tempManifestPath, json, token).ConfigureAwait(false);
            File.Move(tempManifestPath, manifestPath);

            await EnforceRetentionAsync(documentId, token).ConfigureAwait(false);
            return new DocumentRecoveryEntry
            {
                SnapshotPath = snapshotPath,
                ManifestPath = manifestPath,
                Manifest = manifest
            };
        }
        finally
        {
            TryDelete(tempSnapshotPath);
            TryDelete(tempManifestPath);
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<DocumentRecoveryEntry>> ListAsync(Guid documentId, CancellationToken token)
    {
        var directory = GetDocumentDirectory(documentId);
        if (!Directory.Exists(directory))
        {
            return Array.Empty<DocumentRecoveryEntry>();
        }

        var entries = new List<DocumentRecoveryEntry>();
        foreach (var manifestPath in Directory.EnumerateFiles(directory, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            var entry = await TryReadEntryAsync(manifestPath, documentId, token).ConfigureAwait(false);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        entries.Sort(static (left, right) => right.Manifest.CreatedAtUtc.CompareTo(left.Manifest.CreatedAtUtc));
        return entries;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<DocumentRecoveryEntry>> ListAllAsync(CancellationToken token)
    {
        if (!Directory.Exists(_rootDirectory))
        {
            return Array.Empty<DocumentRecoveryEntry>();
        }

        var entries = new List<DocumentRecoveryEntry>();
        foreach (var directory in Directory.EnumerateDirectories(_rootDirectory))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var documentId))
            {
                continue;
            }

            entries.AddRange(await ListAsync(documentId, token).ConfigureAwait(false));
        }

        entries.Sort(static (left, right) => right.Manifest.CreatedAtUtc.CompareTo(left.Manifest.CreatedAtUtc));
        return entries;
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> ReadContentAsync(DocumentRecoveryEntry entry, CancellationToken token)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(entry.SnapshotPath, token).ConfigureAwait(false);
            if (bytes.Length != entry.Manifest.ContentLength
                || !string.Equals(ComputeChecksum(bytes), entry.Manifest.Checksum, StringComparison.Ordinal))
            {
                Isolate(entry);
                return null;
            }

            return bytes;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask<DocumentRecoveryEntry?> FindLatestValidAsync(Guid documentId, CancellationToken token)
    {
        var entries = await ListAsync(documentId, token).ConfigureAwait(false);
        return await FindLatestValidAsync(entries, token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<DocumentRecoveryEntry?> FindLatestValidAsync(CancellationToken token)
    {
        var entries = await ListAllAsync(token).ConfigureAwait(false);
        return await FindLatestValidAsync(entries, token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask DiscardAsync(Guid documentId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = GetDocumentDirectory(documentId);
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return ValueTask.CompletedTask;
    }

    private async ValueTask<DocumentRecoveryEntry?> FindLatestValidAsync(
        IReadOnlyList<DocumentRecoveryEntry> entries,
        CancellationToken token)
    {
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var bytes = await ReadContentAsync(entry, token).ConfigureAwait(false);
            if (bytes is not null)
            {
                return entry;
            }
        }

        return null;
    }

    private async ValueTask<DocumentRecoveryEntry?> TryReadEntryAsync(
        string manifestPath,
        Guid documentId,
        CancellationToken token)
    {
        try
        {
            var json = await File.ReadAllTextAsync(manifestPath, token).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize(json, DocumentRecoveryJsonContext.Default.DocumentRecoveryManifest);
            if (manifest is null
                || manifest.FormatVersion != DocumentRecoveryManifest.CurrentFormatVersion
                || manifest.DocumentId != documentId)
            {
                IsolateFiles(manifestPath, Path.ChangeExtension(manifestPath, ".bin"));
                return null;
            }

            var snapshotPath = Path.ChangeExtension(manifestPath, ".bin");
            var file = new FileInfo(snapshotPath);
            if (!file.Exists || file.Length != manifest.ContentLength)
            {
                IsolateFiles(manifestPath, snapshotPath);
                return null;
            }

            return new DocumentRecoveryEntry
            {
                SnapshotPath = snapshotPath,
                ManifestPath = manifestPath,
                Manifest = manifest
            };
        }
        catch (JsonException)
        {
            IsolateFiles(manifestPath, Path.ChangeExtension(manifestPath, ".bin"));
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private async ValueTask EnforceRetentionAsync(Guid documentId, CancellationToken token)
    {
        var entries = await ListAsync(documentId, token).ConfigureAwait(false);
        if (entries.Count <= _options.MaxSnapshotsPerDocument)
        {
            return;
        }

        for (var index = _options.MaxSnapshotsPerDocument; index < entries.Count; index++)
        {
            var entry = entries[index];
            TryDelete(entry.SnapshotPath);
            TryDelete(entry.ManifestPath);
        }
    }

    private long ComputeTotalBytes()
    {
        if (!Directory.Exists(_rootDirectory))
        {
            return 0;
        }

        long total = 0;
        foreach (var file in Directory.EnumerateFiles(_rootDirectory, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch (IOException)
            {
            }
        }

        return total;
    }

    private string GetDocumentDirectory(Guid documentId)
    {
        return Path.Combine(_rootDirectory, documentId.ToString("N"));
    }

    private static string ComputeChecksum(ReadOnlySpan<byte> content)
    {
        return Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void Isolate(DocumentRecoveryEntry entry)
    {
        IsolateFiles(entry.ManifestPath, entry.SnapshotPath);
    }

    private static void IsolateFiles(string manifestPath, string snapshotPath)
    {
        var suffix = "." + Guid.NewGuid().ToString("N")[..8] + ".invalid";
        TryMove(manifestPath, manifestPath + suffix);
        TryMove(snapshotPath, snapshotPath + suffix);
    }

    private static void TryMove(string source, string destination)
    {
        try
        {
            if (File.Exists(source))
            {
                File.Move(source, destination);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
