using ProEdit.Documents;
using ProEdit.OpenXml;

namespace ProEdit.Word.Editor.Storage;

/// <summary>协调 DOCX 内容与存储版本，供宿主在后台执行读写。</summary>
public sealed class DocxDocumentFileService(IDocumentStorage storage)
{
    /// <summary>读取文档、导入诊断及与所读取内容对应的版本。</summary>
    public async ValueTask<(DocxImportResult Import, StorageVersion Version)> ReadAsync(
        string path, CancellationToken token)
    {
        if (!storage.TryGetVersion(path, out var before))
        {
            throw new FileNotFoundException("文档不存在。", path);
        }

        await using var stream = await storage.OpenReadAsync(new DocumentLocation(path), token);
        var import = new DocxImporter().LoadWithDiagnostics(stream);
        var after = storage.TryGetVersion(path, out var version) ? version : (StorageVersion?)null;
        if (after != before)
        {
            throw new DocumentStorageConflictException(path, before, after);
        }
        return (import, before);
    }

    /// <summary>写入编辑线程取得的快照，校验后提交并返回保存版本。</summary>
    public async ValueTask<StorageVersion> SaveAsync(
        string path, Document snapshot, StorageVersion? expectedVersion, CancellationToken token)
    {
        await using var session = await storage.BeginWriteAsync(new DocumentLocation(path), expectedVersion, token);
        new DocxExporter().Save(snapshot, session.Content);
        return await session.CommitAsync(token);
    }
}
