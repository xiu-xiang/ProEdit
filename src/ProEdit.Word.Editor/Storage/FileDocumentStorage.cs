using System.IO.Compression;
using System.Security.Cryptography;
using ProEdit.OpenXml.Encryption;

namespace ProEdit.Word.Editor.Storage;

/// <summary>
/// 本地文件存储实现：写入同目录临时文件，校验通过后替换正式文件。
/// 同一卷内的替换使用 <see cref="File.Move(string, string, bool)"/>；
/// 跨卷或远程存储不宣称原子性。
/// </summary>
public sealed class FileDocumentStorage : IDocumentStorage
{
    private readonly int _bufferSize;
    // 不同窗口可能各有一个存储实例，提交检查必须在进程内共用同一同步点。
    private static readonly object CommitGate = new();

    public FileDocumentStorage(int bufferSize = 64 * 1024)
    {
        _bufferSize = bufferSize > 0 ? bufferSize : throw new ArgumentOutOfRangeException(nameof(bufferSize));
    }

    /// <inheritdoc />
    public ValueTask<Stream> OpenReadAsync(DocumentLocation location, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(location.Id);
        return ValueTask.FromResult<Stream>(new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            _bufferSize,
            useAsync: true));
    }

    /// <inheritdoc />
    public ValueTask<IWriteSession> BeginWriteAsync(
        DocumentLocation location,
        StorageVersion? expectedVersion,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var targetPath = Path.GetFullPath(location.Id);

        // 冲突检查：目标不存在或版本不一致都视为冲突，交由宿主选择另存为或覆盖。
        EnsureExpectedVersion(targetPath, expectedVersion);

        var directory = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }
        else
        {
            Directory.CreateDirectory(directory);
        }

        // 临时文件与目标同目录，保证替换语义尽可能为原子操作。
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            _bufferSize,
            useAsync: true);
        return ValueTask.FromResult<IWriteSession>(new FileWriteSession(targetPath, tempPath, stream, expectedVersion));
    }

    /// <summary>同步读取文件版本；文件不存在时返回 false。</summary>
    public bool TryGetVersion(string path, out StorageVersion version)
    {
        var actual = TryComputeVersion(Path.GetFullPath(path));
        if (actual is null)
        {
            version = default;
            return false;
        }

        version = actual.Value;
        return true;
    }

    private static StorageVersion? TryComputeVersion(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var hash = SHA256.HashData(stream);
        return new StorageVersion(Convert.ToHexString(hash).ToLowerInvariant());
    }

    private static void EnsureExpectedVersion(string path, StorageVersion? expectedVersion)
    {
        if (expectedVersion is not { } expected)
        {
            return;
        }

        var actual = TryComputeVersion(path);
        if (actual != expected)
        {
            throw new DocumentStorageConflictException(path, expected, actual);
        }
    }

    private sealed class FileWriteSession : IWriteSession
    {
        private readonly string _targetPath;
        private readonly string _tempPath;
        private readonly StorageVersion? _expectedVersion;
        private FileStream? _content;
        private bool _committed;

        public FileWriteSession(string targetPath, string tempPath, FileStream content, StorageVersion? expectedVersion)
        {
            _targetPath = targetPath;
            _tempPath = tempPath;
            _content = content;
            _expectedVersion = expectedVersion;
        }

        public Stream Content => _content ?? throw new ObjectDisposedException(nameof(IWriteSession));

        public async ValueTask<StorageVersion> CommitAsync(CancellationToken token)
        {
            if (_committed)
            {
                throw new InvalidOperationException("写入会话已经提交。");
            }

            // DOCX 导出器可能自行关闭传入流，因此提交必须只依赖临时文件本身。
            var stream = Interlocked.Exchange(ref _content, null);
            if (stream is not null)
            {
                try
                {
                    await stream.FlushAsync(token).ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    // 导出器已关闭流，内容已落盘。
                }
                finally
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
            }

            var info = new FileInfo(_tempPath);
            if (!info.Exists || info.Length == 0)
            {
                throw new InvalidDataException("写入会话没有产生有效内容。");
            }

            ValidateDocxPackageIfNeeded(_targetPath, _tempPath);
            var writtenVersion = TryComputeVersion(_tempPath)
                ?? throw new InvalidDataException("临时文件不存在。");
            lock (CommitGate)
            {
                // 串行提交并在替换前复核目标；返回实际写入的内容版本。
                token.ThrowIfCancellationRequested();
                EnsureExpectedVersion(_targetPath, _expectedVersion);
                File.Move(_tempPath, _targetPath, overwrite: true);
                _committed = true;
            }
            return writtenVersion;
        }

        public ValueTask DisposeAsync()
        {
            var stream = Interlocked.Exchange(ref _content, null);
            if (stream is not null)
            {
                try
                {
                    stream.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            if (!_committed)
            {
                TryDeleteTempFile();
            }

            return ValueTask.CompletedTask;
        }

        private void TryDeleteTempFile()
        {
            try
            {
                if (File.Exists(_tempPath))
                {
                    File.Delete(_tempPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static void ValidateDocxPackageIfNeeded(string targetPath, string tempPath)
        {
            var extension = Path.GetExtension(targetPath);
            if (!extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".docm", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            try
            {
                using var file = File.OpenRead(tempPath);
                // 加密 DOCX 是 OLE 复合容器而非 ZIP；提交前校验其 EncryptionInfo/EncryptedPackage 结构。
                if (DocxEncryptedPackage.IsEncrypted(file))
                {
                    file.Position = 0;
                    try
                    {
                        DocxEncryptedPackage.ValidateContainer(file);
                        return;
                    }
                    catch (DocxEncryptionException ex)
                    {
                        throw new InvalidDataException("加密 DOCX 容器无效：" + ex.Message, ex);
                    }
                }

                file.Position = 0;
                using var archive = new ZipArchive(file, ZipArchiveMode.Read);
                if (archive.GetEntry("word/document.xml") is null)
                {
                    throw new InvalidDataException("DOCX 包缺少 word/document.xml。");
                }
            }
            catch (InvalidDataException)
            {
                throw;
            }
        }
    }
}
