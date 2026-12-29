using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ProEdit.Documents;
using ProEdit.OpenXml.Encryption;
using ProEdit.OpenXml.Signatures;
using ProEdit.Word.Editor.Storage;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F28 存储层集成：加密保存/打开/再次保存、失败不破坏原文件、
/// 文件级签名写入与验证、编辑后签名不保留、加密文件签名边界与版本冲突。
/// </summary>
public sealed class DocumentProtectionStorageTests : IDisposable
{
    private readonly string _directory;
    private readonly FileDocumentStorage _storage = new();
    private readonly DocxDocumentFileService _fileService;
    private readonly DocumentSignatureService _signatureService;

    public DocumentProtectionStorageTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "proedit-protection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _fileService = new DocxDocumentFileService(_storage);
        _signatureService = new DocumentSignatureService(_storage);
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
    public async Task SaveEncrypted_RoundTripsThroughStorageWithPassword()
    {
        var path = Path.Combine(_directory, "encrypted.docx");
        var document = CreateDocument("加密保存内容");

        var version = await _fileService.SaveAsync(path, document, null, "P@ss-中文", CancellationToken.None);
        Assert.True(DocxEncryptedPackage.IsEncryptedFile(path));

        var requiresPassword = await Assert.ThrowsAsync<DocxEncryptionException>(async () =>
            await _fileService.ReadAsync(path, CancellationToken.None));
        Assert.Equal(DocxEncryptionError.PasswordRequired, requiresPassword.Error);

        var wrong = await Assert.ThrowsAsync<DocxEncryptionException>(async () =>
            await _fileService.ReadAsync(path, "wrong", CancellationToken.None));
        Assert.Equal(DocxEncryptionError.InvalidPassword, wrong.Error);

        var (import, loadedVersion) = await _fileService.ReadAsync(path, "P@ss-中文", CancellationToken.None);
        Assert.NotNull(import.Document);
        Assert.Equal("加密保存内容", import.Document!.GetParagraph(0).Text);
        Assert.Equal(version, loadedVersion);

        var updated = CreateDocument("再次保存仍加密");
        var updatedVersion = await _fileService.SaveAsync(path, updated, version, "P@ss-中文", CancellationToken.None);
        Assert.NotEqual(version, updatedVersion);
        var (reopened, _) = await _fileService.ReadAsync(path, "P@ss-中文", CancellationToken.None);
        Assert.Equal("再次保存仍加密", reopened.Document!.GetParagraph(0).Text);
    }

    [Fact]
    public async Task SaveEncrypted_WithEmptyPassword_RejectsAndKeepsExistingFile()
    {
        var path = Path.Combine(_directory, "keep-original.docx");
        var originalVersion = await _fileService.SaveAsync(
            path, CreateDocument("原始明文"), null, CancellationToken.None);
        var originalBytes = await File.ReadAllBytesAsync(path);

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _fileService.SaveAsync(path, CreateDocument("不会写入"), originalVersion, string.Empty, CancellationToken.None));

        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(path));
        Assert.True(_storage.TryGetVersion(path, out var currentVersion));
        Assert.Equal(originalVersion, currentVersion);
    }

    [Fact]
    public async Task Commit_InvalidEncryptedContainer_ThrowsAndDoesNotCreateTarget()
    {
        var path = Path.Combine(_directory, "broken-encrypted.docx");
        await using var session = await _storage.BeginWriteAsync(new DocumentLocation(path), null, CancellationToken.None);
        // 复合文档签名 + 全零内容：不是可用的 OOXML 加密容器。
        await session.Content.WriteAsync(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0 });

        var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await session.CommitAsync(CancellationToken.None));
        await session.DisposeAsync();

        Assert.Contains("加密", error.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SignAndVerify_ThroughStorage_RemovesSignatureAfterEditedSave()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root);
        var path = Path.Combine(_directory, "signed.docx");
        var version = await _fileService.SaveAsync(path, CreateDocument("待签名内容"), null, CancellationToken.None);
        Assert.True(_storage.TryGetVersion(path, out var storedVersion));

        var verificationOptions = new DocxSignatureVerificationOptions
        {
            CustomTrustStore = new X509Certificate2Collection(root)
        };
        var unsigned = await _signatureService.VerifyAsync(path, verificationOptions, CancellationToken.None);
        Assert.Equal(PackageSignatureStatus.NotSigned, unsigned.Status);

        var signedVersion = await _signatureService.SignAsync(
            path, signer, storedVersion, new DocxPackageSigningOptions(), CancellationToken.None);
        Assert.NotEqual(storedVersion, signedVersion);

        var verified = await _signatureService.VerifyAsync(path, verificationOptions, CancellationToken.None);
        Assert.Equal(PackageSignatureStatus.Valid, verified.Status);
        Assert.Contains("/word/document.xml", verified.CoveredParts);
        Assert.True(verified.CoversAllParts);

        // 模拟编辑后保存：导出器重建包，旧签名不会保留，需要用户显式重新签名。
        await _fileService.SaveAsync(path, CreateDocument("编辑后的内容"), signedVersion, CancellationToken.None);
        var afterEdit = await _signatureService.VerifyAsync(path, verificationOptions, CancellationToken.None);
        Assert.Equal(PackageSignatureStatus.NotSigned, afterEdit.Status);

        var (reopened, _) = await _fileService.ReadAsync(path, CancellationToken.None);
        Assert.Equal("编辑后的内容", reopened.Document!.GetParagraph(0).Text);
    }

    [Fact]
    public async Task SignAndVerify_EncryptedDocument_ReportsExplicitUnsupported()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root);
        var path = Path.Combine(_directory, "encrypted-for-sign.docx");
        await _fileService.SaveAsync(path, CreateDocument("加密且签名"), null, "secret", CancellationToken.None);
        Assert.True(_storage.TryGetVersion(path, out var version));

        var verify = await _signatureService.VerifyAsync(path, null, CancellationToken.None);
        Assert.Equal(PackageSignatureStatus.Unsupported, verify.Status);
        Assert.Contains("解密", verify.FailureReason);

        var signError = await Assert.ThrowsAsync<DocxSignatureException>(async () =>
            await _signatureService.SignAsync(path, signer, version, CancellationToken.None));
        Assert.Equal(DocxSignatureError.EncryptedPackageUnsupported, signError.Error);
        Assert.Contains("密码", signError.Message);
    }

    [Fact]
    public async Task Sign_WithStaleVersion_ThrowsConflictAndKeepsExternalContent()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root);
        var path = Path.Combine(_directory, "conflict-sign.docx");
        await _fileService.SaveAsync(path, CreateDocument("外部修改前"), null, CancellationToken.None);
        Assert.True(_storage.TryGetVersion(path, out var staleVersion));
        await _fileService.SaveAsync(path, CreateDocument("外部修改后"), staleVersion, CancellationToken.None);

        await Assert.ThrowsAsync<DocumentStorageConflictException>(async () =>
            await _signatureService.SignAsync(path, signer, staleVersion, CancellationToken.None));

        var (reopened, _) = await _fileService.ReadAsync(path, CancellationToken.None);
        Assert.Equal("外部修改后", reopened.Document!.GetParagraph(0).Text);
    }

    [Fact]
    public async Task Verify_MissingFile_ThrowsFileNotFound()
    {
        var path = Path.Combine(_directory, "missing.docx");

        await Assert.ThrowsAsync<FileNotFoundException>(async () =>
            await _signatureService.VerifyAsync(path, null, CancellationToken.None));
    }

    private static Document CreateDocument(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        return document;
    }

    private static X509Certificate2 CreateRootCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=ProEdit Storage Test Root",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
            critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1));
    }

    private static X509Certificate2 CreateLeafCertificate(X509Certificate2 issuer)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=ProEdit Storage Signer",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;
        // 叶证书有效期必须落在根证书有效期内，避免测试运行跨秒导致 notAfter 越界。
        var notBefore = new DateTimeOffset(issuer.NotBefore.ToUniversalTime()).AddMinutes(1);
        var notAfter = new DateTimeOffset(issuer.NotAfter.ToUniversalTime()).AddMinutes(-1);
        using var issued = request.Create(issuer, notBefore, notAfter, serial);
        return issued.CopyWithPrivateKey(key);
    }
}
