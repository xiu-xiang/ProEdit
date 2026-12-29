using System.Security.Cryptography.X509Certificates;
using ProEdit.OpenXml.Encryption;
using ProEdit.OpenXml.Signatures;

namespace ProEdit.Word.Editor.Storage;

/// <summary>
/// 文件级数字签名服务：读取当前存储内容验证 OPC 签名，或在最终包写入后原子替换目标文件。
/// 不自动调用或保存用户私钥；证书由宿主/用户显式提供。
/// </summary>
public sealed class DocumentSignatureService(IDocumentStorage storage)
{
    /// <summary>验证目标文件的数字签名；文件不存在时抛出 <see cref="FileNotFoundException"/>。</summary>
    public async ValueTask<PackageSignatureInfo> VerifyAsync(
        string path,
        DocxSignatureVerificationOptions? options,
        CancellationToken token)
    {
        if (!storage.TryGetVersion(path, out _))
        {
            throw new FileNotFoundException("文档不存在。", path);
        }

        await using var stream = await storage.OpenReadAsync(new DocumentLocation(path), token);
        MemoryStream? buffered = null;
        try
        {
            Stream content = stream;
            if (!stream.CanSeek)
            {
                buffered = new MemoryStream();
                await stream.CopyToAsync(buffered, token);
                buffered.Position = 0;
                content = buffered;
            }

            if (DocxEncryptedPackage.IsEncrypted(content))
            {
                return PackageSignatureInfo.Unsupported(
                    "加密文档的数字签名无法在未解密状态下验证；请先输入密码打开文档。");
            }

            content.Position = 0;
            return DocxPackageSignatures.Verify(content, options);
        }
        finally
        {
            buffered?.Dispose();
        }
    }

    /// <summary>
    /// 对目标文件写入数字签名并原子提交；期望版本不一致时抛出
    /// <see cref="DocumentStorageConflictException"/> 且不覆盖外部修改。
    /// 受密码加密的文档需要先移除密码，避免在未覆盖加密策略的情况下改写文件。
    /// </summary>
    public async ValueTask<StorageVersion> SignAsync(
        string path,
        X509Certificate2 certificate,
        StorageVersion? expectedVersion,
        CancellationToken token)
    {
        return await SignAsync(path, certificate, expectedVersion, options: null, token);
    }

    /// <summary>按指定签名选项写入数字签名并原子提交。</summary>
    public async ValueTask<StorageVersion> SignAsync(
        string path,
        X509Certificate2 certificate,
        StorageVersion? expectedVersion,
        DocxPackageSigningOptions? options,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!storage.TryGetVersion(path, out _))
        {
            throw new FileNotFoundException("文档不存在。", path);
        }

        using var input = new MemoryStream();
        // 先读完源内容并关闭读取流：Windows 下替换目标文件要求没有未关闭的句柄。
        await using (var readStream = await storage.OpenReadAsync(new DocumentLocation(path), token))
        {
            await readStream.CopyToAsync(input, token);
        }

        input.Position = 0;
        if (DocxEncryptedPackage.IsEncrypted(input))
        {
            throw new DocxSignatureException(
                DocxSignatureError.EncryptedPackageUnsupported,
                "该文档受密码加密，暂不支持直接写入数字签名；请先移除文档密码并保存后再签名。");
        }

        using var signed = new MemoryStream();
        DocxPackageSignatures.Sign(input, signed, certificate, options);
        signed.Position = 0;

        await using var session = await storage.BeginWriteAsync(new DocumentLocation(path), expectedVersion, token);
        await signed.CopyToAsync(session.Content, token);
        return await session.CommitAsync(token);
    }
}
