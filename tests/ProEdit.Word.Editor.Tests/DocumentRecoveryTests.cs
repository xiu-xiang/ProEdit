using System.Text;
using ProEdit.Word.Editor.Diagnostics;
using ProEdit.Word.Editor.Recovery;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 恢复快照测试：原子写入、保留数量、容量限制、损坏隔离与节流。
/// </summary>
public sealed class DocumentRecoveryTests : IDisposable
{
    private readonly string _root;
    private readonly FileDocumentRecoveryStore _store;

    public DocumentRecoveryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "proedit-recovery-" + Guid.NewGuid().ToString("N"));
        _store = new FileDocumentRecoveryStore(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task SaveAndRead_RoundTripsContentAndManifest()
    {
        var documentId = Guid.NewGuid();
        var content = Encoding.UTF8.GetBytes("recovery-content");
        var createdAt = new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

        var entry = await _store.SaveAsync(documentId, @"C:\docs\a.docx", "v1", content, createdAt, CancellationToken.None);

        Assert.Equal(documentId, entry.Manifest.DocumentId);
        Assert.Equal(@"C:\docs\a.docx", entry.Manifest.SourceLocation);
        Assert.Equal("v1", entry.Manifest.BaselineStorageVersion);
        Assert.Equal(content.Length, entry.Manifest.ContentLength);
        Assert.Equal(createdAt, entry.Manifest.CreatedAtUtc);

        var list = await _store.ListAsync(documentId, CancellationToken.None);
        Assert.Single(list);

        var read = await _store.ReadContentAsync(list[0], CancellationToken.None);
        Assert.NotNull(read);
        Assert.Equal(content, read);

        var latest = await _store.FindLatestValidAsync(documentId, CancellationToken.None);
        Assert.NotNull(latest);
    }

    [Fact]
    public async Task Retention_KeepsOnlyConfiguredSnapshotCount()
    {
        var store = new FileDocumentRecoveryStore(_root, new DocumentRecoveryOptions { MaxSnapshotsPerDocument = 3 });
        var documentId = Guid.NewGuid();
        var baseTime = new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

        for (var index = 0; index < 4; index++)
        {
            var content = Encoding.UTF8.GetBytes("snapshot-" + index);
            await store.SaveAsync(documentId, null, null, content, baseTime.AddMinutes(index), CancellationToken.None);
        }

        var list = await store.ListAsync(documentId, CancellationToken.None);
        Assert.Equal(3, list.Count);

        var latest = await store.FindLatestValidAsync(documentId, CancellationToken.None);
        Assert.NotNull(latest);
        var latestContent = await store.ReadContentAsync(latest!, CancellationToken.None);
        Assert.NotNull(latestContent);
        Assert.Equal("snapshot-3", Encoding.UTF8.GetString(latestContent!));
    }

    [Fact]
    public async Task CapacityExceeded_Throws_AndWritesNothing()
    {
        var store = new FileDocumentRecoveryStore(_root, new DocumentRecoveryOptions { MaxTotalBytes = 8 });
        var documentId = Guid.NewGuid();

        await Assert.ThrowsAsync<DocumentRecoveryCapacityExceededException>(async () =>
            await store.SaveAsync(
                documentId,
                null,
                null,
                new byte[100],
                DateTimeOffset.UtcNow,
                CancellationToken.None));

        Assert.Empty(await store.ListAsync(documentId, CancellationToken.None));
    }

    [Fact]
    public async Task CorruptManifest_IsIsolatedAndOtherSnapshotsRemainUsable()
    {
        var documentId = Guid.NewGuid();
        var first = await _store.SaveAsync(
            documentId,
            null,
            null,
            Encoding.UTF8.GetBytes("first"),
            DateTimeOffset.UtcNow.AddMinutes(-2),
            CancellationToken.None);

        await File.WriteAllTextAsync(first.ManifestPath, "not-json");

        await _store.SaveAsync(
            documentId,
            null,
            null,
            Encoding.UTF8.GetBytes("second"),
            DateTimeOffset.UtcNow,
            CancellationToken.None);

        var list = await _store.ListAsync(documentId, CancellationToken.None);
        Assert.Single(list);
        Assert.Contains("second", await File.ReadAllTextAsync(list[0].SnapshotPath));

        var directory = Path.GetDirectoryName(first.ManifestPath)!;
        Assert.NotEmpty(Directory.GetFiles(directory, "*.invalid"));
    }

    [Fact]
    public async Task TruncatedSnapshot_IsRejectedAndIsolated()
    {
        var documentId = Guid.NewGuid();
        var entry = await _store.SaveAsync(
            documentId,
            null,
            null,
            Encoding.UTF8.GetBytes("content"),
            DateTimeOffset.UtcNow,
            CancellationToken.None);

        await File.WriteAllBytesAsync(entry.SnapshotPath, new byte[] { 1 });

        Assert.Null(await _store.ReadContentAsync(entry, CancellationToken.None));
        Assert.Null(await _store.FindLatestValidAsync(documentId, CancellationToken.None));
    }

    [Fact]
    public async Task InterruptedWrite_LeavesNoVisibleEntry()
    {
        var documentId = Guid.NewGuid();
        var directory = Path.Combine(_root, documentId.ToString("N"));
        Directory.CreateDirectory(directory);

        // 模拟崩溃：只留下内容临时文件与孤立内容，没有清单。
        await File.WriteAllTextAsync(Path.Combine(directory, "orphan.bin.tmp"), "tmp");
        await File.WriteAllBytesAsync(Path.Combine(directory, "orphan.bin"), new byte[] { 1, 2, 3 });

        Assert.Empty(await _store.ListAsync(documentId, CancellationToken.None));
        Assert.Null(await _store.FindLatestValidAsync(documentId, CancellationToken.None));
    }

    [Fact]
    public async Task Discard_RemovesAllSnapshotsForDocument()
    {
        var documentId = Guid.NewGuid();
        await _store.SaveAsync(documentId, null, null, new byte[] { 1 }, DateTimeOffset.UtcNow, CancellationToken.None);

        await _store.DiscardAsync(documentId, CancellationToken.None);

        Assert.Empty(await _store.ListAsync(documentId, CancellationToken.None));
        Assert.False(Directory.Exists(Path.Combine(_root, documentId.ToString("N"))));
    }

    [Fact]
    public async Task Coordinator_ThrottlesBetweenSnapshots()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero));
        var coordinator = new DocumentRecoveryCoordinator(
            _store,
            Guid.NewGuid(),
            null,
            null,
            _ => ValueTask.FromResult(new byte[] { 1, 2, 3 }),
            new DocumentRecoveryOptions { MinimumInterval = TimeSpan.FromSeconds(30) },
            time);

        Assert.True(await coordinator.TryCaptureAsync());
        Assert.False(await coordinator.TryCaptureAsync());

        time.Advance(TimeSpan.FromSeconds(31));
        Assert.True(await coordinator.TryCaptureAsync());
    }

    [Fact]
    public async Task Coordinator_ReportsResourceLimitDiagnostic()
    {
        var diagnostics = new List<EditorDiagnostic>();
        var coordinator = new DocumentRecoveryCoordinator(
            new FileDocumentRecoveryStore(_root, new DocumentRecoveryOptions { MaxTotalBytes = 4 }),
            Guid.NewGuid(),
            null,
            null,
            _ => ValueTask.FromResult(new byte[32]),
            new DocumentRecoveryOptions { MaxTotalBytes = 4 },
            diagnosticSink: diagnostics.Add);

        Assert.False(await coordinator.TryCaptureAsync());
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(EditorDiagnosticCategory.ResourceLimit, diagnostic.Category);
        Assert.NotNull(diagnostic.DocumentId);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public ManualTimeProvider(DateTimeOffset now)
        {
            _now = now;
        }

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
