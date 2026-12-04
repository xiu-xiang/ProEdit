using System.Text;
using ProEdit.Word.Editor.Storage;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 原子保存测试：临时文件、版本冲突、未提交清理与无效 DOCX。
/// </summary>
public sealed class AtomicSaveTests : IDisposable
{
    private readonly string _directory;
    private readonly FileDocumentStorage _storage = new();

    public AtomicSaveTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "proedit-atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task WriteAndCommit_ProducesFileAndVersion()
    {
        var path = Path.Combine(_directory, "sample.txt");
        var version = await WriteAsync(path, "hello", expectedVersion: null);

        Assert.True(File.Exists(path));
        Assert.Equal("hello", await File.ReadAllTextAsync(path));
        Assert.False(string.IsNullOrEmpty(version.Value));
        Assert.True(_storage.TryGetVersion(path, out var current));
        Assert.Equal(version, current);
        Assert.Empty(GetTemporaryFiles());
    }

    [Fact]
    public async Task WriteAndCommit_SupportsChineseAndSpacesInPath()
    {
        var path = Path.Combine(_directory, "中文 文件名.txt");
        await WriteAsync(path, "内容", expectedVersion: null);

        Assert.Equal("内容", await File.ReadAllTextAsync(path));
        Assert.Empty(GetTemporaryFiles());
    }

    [Fact]
    public async Task DisposeWithoutCommit_LeavesTargetUntouched()
    {
        var path = Path.Combine(_directory, "target.txt");
        await File.WriteAllTextAsync(path, "original");
        var originalVersion = _storage.TryGetVersion(path, out var version) ? version : default;

        var session = await _storage.BeginWriteAsync(new DocumentLocation(path), originalVersion, CancellationToken.None);
        await session.Content.WriteAsync(Encoding.UTF8.GetBytes("replacement"));
        await session.DisposeAsync();

        Assert.Equal("original", await File.ReadAllTextAsync(path));
        Assert.Empty(GetTemporaryFiles());
    }

    [Fact]
    public async Task BeginWrite_WithStaleVersion_ThrowsAndKeepsFile()
    {
        var path = Path.Combine(_directory, "conflict.txt");
        var version = await WriteAsync(path, "v1", expectedVersion: null);

        // 模拟外部改写。
        await File.WriteAllTextAsync(path, "external");

        await Assert.ThrowsAsync<DocumentStorageConflictException>(async () =>
            await _storage.BeginWriteAsync(new DocumentLocation(path), version, CancellationToken.None));

        Assert.Equal("external", await File.ReadAllTextAsync(path));
        Assert.Empty(GetTemporaryFiles());
    }

    [Fact]
    public async Task BeginWrite_WithMatchingVersion_CommitsNewContent()
    {
        var path = Path.Combine(_directory, "versioned.txt");
        var version = await WriteAsync(path, "v1", expectedVersion: null);

        var newVersion = await WriteAsync(path, "v2", version);

        Assert.Equal("v2", await File.ReadAllTextAsync(path));
        Assert.NotEqual(version, newVersion);
    }

    [Fact]
    public async Task Commit_WhenTargetChangesAfterBegin_RejectsOverwrite()
    {
        var path = Path.Combine(_directory, "late-conflict.txt");
        var version = await WriteAsync(path, "original", null);
        // 模拟两个写入会话基于同一文件版本开始保存。
        await using (var pending = await _storage.BeginWriteAsync(new DocumentLocation(path), version, CancellationToken.None))
        {
            await pending.Content.WriteAsync(Encoding.UTF8.GetBytes("stale"));
            await WriteAsync(path, "newer", version);

            await Assert.ThrowsAsync<DocumentStorageConflictException>(async () => await pending.CommitAsync(CancellationToken.None));
        }
        Assert.Equal("newer", await File.ReadAllTextAsync(path));
        Assert.Empty(GetTemporaryFiles());
    }

    [Fact]
    public async Task Commit_InvalidDocx_ThrowsAndDoesNotCreateTarget()
    {
        var path = Path.Combine(_directory, "broken.docx");
        var session = await _storage.BeginWriteAsync(new DocumentLocation(path), null, CancellationToken.None);
        await session.Content.WriteAsync(Encoding.UTF8.GetBytes("not a zip"));

        await Assert.ThrowsAsync<InvalidDataException>(async () => await session.CommitAsync(CancellationToken.None));
        await session.DisposeAsync();

        Assert.False(File.Exists(path));
        Assert.Empty(GetTemporaryFiles());
    }

    private async Task<StorageVersion> WriteAsync(string path, string text, StorageVersion? expectedVersion)
    {
        var session = await _storage.BeginWriteAsync(new DocumentLocation(path), expectedVersion, CancellationToken.None);
        var bytes = Encoding.UTF8.GetBytes(text);
        await session.Content.WriteAsync(bytes);
        var version = await session.CommitAsync(CancellationToken.None);
        await session.DisposeAsync();
        return version;
    }

    private string[] GetTemporaryFiles()
    {
        return Directory.GetFiles(_directory, "*.tmp");
    }
}
