using ProEdit.Documents;
using ProEdit.OpenXml;
using ProEdit.OpenXml.Encryption;

namespace ProEdit.Word.Editor.Storage;

/// <summary>协调 DOCX 内容与存储版本，供宿主在后台执行读写。</summary>
public sealed class DocxDocumentFileService(IDocumentStorage storage)
{
    /// <summary>
    /// 读取未加密文档、导入诊断及与所读取内容对应的版本。
    /// 若文件为密码加密容器，抛出 <see cref="DocxEncryptionException"/>（错误为 PasswordRequired）。
    /// </summary>
    public ValueTask<(DocxImportResult Import, StorageVersion Version)> ReadAsync(string path, CancellationToken token)
    {
        return ReadAsync(path, password: null, token);
    }

    /// <summary>
    /// 读取文档并支持密码加密容器：未提供密码且文件已加密时抛出明确错误（PasswordRequired），
    /// 提供密码时先验证密码与完整性，再解密后导入。
    /// </summary>
    public async ValueTask<(DocxImportResult Import, StorageVersion Version)> ReadAsync(
        string path, string? password, CancellationToken token)
    {
        if (!storage.TryGetVersion(path, out var before))
        {
            throw new FileNotFoundException("文档不存在。", path);
        }

        await using var rawStream = await storage.OpenReadAsync(new DocumentLocation(path), token);
        MemoryStream? buffered = null;
        try
        {
            Stream stream = rawStream;
            if (!rawStream.CanSeek)
            {
                buffered = new MemoryStream();
                await rawStream.CopyToAsync(buffered, token);
                buffered.Position = 0;
                stream = buffered;
            }

            DocxImportResult import;
            if (DocxEncryptedPackage.IsEncrypted(stream))
            {
                if (password is null)
                {
                    throw new DocxEncryptionException(
                        DocxEncryptionError.PasswordRequired,
                        "该文档已使用密码加密，必须输入密码后才能打开。");
                }

                stream.Position = 0;
                using var decrypted = new MemoryStream();
                DocxEncryptedPackage.Decrypt(stream, decrypted, password);
                decrypted.Position = 0;
                import = new DocxImporter().LoadWithDiagnostics(decrypted);
            }
            else
            {
                stream.Position = 0;
                import = new DocxImporter().LoadWithDiagnostics(stream);
            }

            var after = storage.TryGetVersion(path, out var version) ? version : (StorageVersion?)null;
            if (after != before)
            {
                throw new DocumentStorageConflictException(path, before, after);
            }

            return (import, before);
        }
        finally
        {
            buffered?.Dispose();
        }
    }

    /// <summary>写入未加密的编辑快照，校验后提交并返回保存版本。</summary>
    public ValueTask<StorageVersion> SaveAsync(
        string path, Document snapshot, StorageVersion? expectedVersion, CancellationToken token)
    {
        return SaveAsync(path, snapshot, expectedVersion, password: null, token);
    }

    /// <summary>
    /// 写入编辑快照；<paramref name="password"/> 非 null 时导出明文包后按 Agile 加密写入同一目标，
    /// 失败不会替换原文件（由写入会话丢弃临时文件）。密码只用于本次调用，不写入日志。
    /// </summary>
    public async ValueTask<StorageVersion> SaveAsync(
        string path, Document snapshot, StorageVersion? expectedVersion, string? password, CancellationToken token)
    {
        if (password is { Length: 0 })
        {
            throw new ArgumentException("加密密码不能为空。", nameof(password));
        }

        await using var session = await storage.BeginWriteAsync(new DocumentLocation(path), expectedVersion, token);
        if (password is null)
        {
            new DocxExporter().Save(snapshot, session.Content);
        }
        else
        {
            using var plaintext = new MemoryStream();
            new DocxExporter().Save(snapshot, plaintext);
            plaintext.Position = 0;
            DocxEncryptedPackage.Encrypt(plaintext, session.Content, password);
        }

        return await session.CommitAsync(token);
    }
}
