using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using OpenMcdf;
using ProEdit.OpenXml.Encryption;
using Xunit;
using ProEditDocument = ProEdit.Documents.Document;
using ProEdit.Documents;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// F28 密码加密：Agile 密钥派生向量、DOCX 加解密往返、错误密码、篡改、截断、
/// 非加密输入与不支持版本的明确失败分类。
/// </summary>
public sealed class EncryptedDocxInteropTests
{
    [Fact]
    public void AgileKeyDerivation_MatchesIndependentVectors()
    {
        var salt = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        var blockKey = new byte[] { 0x14, 0x6e, 0x0b, 0xe7, 0xab, 0xac, 0xd0, 0xd6 };

        var hash = DocxEncryptedPackage.HashPassword("secret", HashAlgorithmName.SHA512, salt, 3);
        Assert.Equal("TTvxGHBoC9+HbCKkMMBhpJEjENKk1GA/lYb/QWXRjOE5Zw0zVN3wiMiczMrcpJWVXSc9sTjXGInbHPGn0/cHxQ==",
            Convert.ToBase64String(hash));

        var key = DocxEncryptedPackage.DeriveKey(hash, HashAlgorithmName.SHA512, blockKey, 32);
        Assert.Equal("jLjPr2/eSSX6Nyr1cJWlzOeOlX8CNmbIjKXAFn04m5o=", Convert.ToBase64String(key));

        var iv0 = DocxEncryptedPackage.GenerateIv(HashAlgorithmName.SHA512, salt, new byte[] { 0, 0, 0, 0 }, 16);
        Assert.Equal("SQcDjAY2NJe81j3DlxRDdg==", Convert.ToBase64String(iv0));
        var iv1 = DocxEncryptedPackage.GenerateIv(HashAlgorithmName.SHA512, salt, new byte[] { 1, 0, 0, 0 }, 16);
        Assert.Equal("lzttOIcncKUQE52O6rlxqg==", Convert.ToBase64String(iv1));
    }

    [Fact]
    public void EncryptThenDecrypt_RoundTripsDocxAndUsesWordAgileDefaults()
    {
        var plaintext = CreateDocxBytes("加密文档正文");

        using var encrypted = new MemoryStream();
        DocxEncryptedPackage.Encrypt(new MemoryStream(plaintext), encrypted, "P@ssw0rd-中文");
        var encryptedBytes = encrypted.ToArray();

        Assert.Equal(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }, encryptedBytes.Take(8).ToArray());
        using (var detect = new MemoryStream(encryptedBytes))
        {
            Assert.True(DocxEncryptedPackage.IsEncrypted(detect));
            DocxEncryptedPackage.ValidateContainer(detect);
        }

        var (infoBytes, packageBytes) = ReadEntries(encryptedBytes);
        Assert.True(packageBytes.Length > 8);
        Assert.Equal(4, BitConverter.ToUInt16(infoBytes, 0));
        Assert.Equal(4, BitConverter.ToUInt16(infoBytes, 2));
        var xml = XDocument.Parse(Encoding.UTF8.GetString(infoBytes, 8, infoBytes.Length - 8));
        XNamespace ns = "http://schemas.microsoft.com/office/2006/encryption";
        var keyData = xml.Root!.Element(ns + "keyData")!;
        Assert.Equal("AES", (string?)keyData.Attribute("cipherAlgorithm"));
        Assert.Equal("ChainingModeCBC", (string?)keyData.Attribute("cipherChaining"));
        Assert.Equal("SHA512", (string?)keyData.Attribute("hashAlgorithm"));
        Assert.Equal("256", (string?)keyData.Attribute("keyBits"));
        var encryptedKey = xml.Descendants().Single(element => element.Name.LocalName == "encryptedKey");
        Assert.Equal("100000", (string?)encryptedKey.Attribute("spinCount"));

        using var decrypted = new MemoryStream();
        DocxEncryptedPackage.Decrypt(new MemoryStream(encryptedBytes), decrypted, "P@ssw0rd-中文");
        var decryptedBytes = decrypted.ToArray();
        Assert.Equal(plaintext, decryptedBytes);

        using var importStream = new MemoryStream(decryptedBytes);
        var document = new DocxImporter().Load(importStream);
        Assert.Contains("加密文档正文", ReadText(document));
    }

    [Fact]
    public void Decrypt_WrongPassword_ThrowsInvalidPasswordAndWritesNoPlaintext()
    {
        var encryptedBytes = Encrypt(CreateDocxBytes("secret"), "correct", spinCount: 5);
        using var output = new MemoryStream();

        var error = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(encryptedBytes), output, "wrong"));

        Assert.Equal(DocxEncryptionError.InvalidPassword, error.Error);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Decrypt_EmptyPassword_ThrowsInvalidPassword()
    {
        var encryptedBytes = Encrypt(CreateDocxBytes("secret"), "correct", spinCount: 5);
        using var output = new MemoryStream();

        var error = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(encryptedBytes), output, string.Empty));

        Assert.Equal(DocxEncryptionError.InvalidPassword, error.Error);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Decrypt_TamperedCiphertext_ThrowsIntegrityFailed()
    {
        var encryptedBytes = Encrypt(CreateDocxBytes("tamper"), "correct", spinCount: 5);
        var (info, package) = ReadEntries(encryptedBytes);
        package[^1] ^= 0x5A;
        var tampered = CreateContainer(info, package);
        using var output = new MemoryStream();

        var error = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(tampered), output, "correct"));

        Assert.Equal(DocxEncryptionError.IntegrityFailed, error.Error);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Decrypt_TruncatedContainer_ThrowsExplicitEncryptionError()
    {
        var encryptedBytes = Encrypt(CreateDocxBytes("truncate"), "correct", spinCount: 5);

        var prefixError = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(encryptedBytes.Take(4).ToArray()), new MemoryStream(), "correct"));
        Assert.Equal(DocxEncryptionError.Truncated, prefixError.Error);

        var (info, _) = ReadEntries(encryptedBytes);
        var truncatedPackage = CreateContainer(info, new byte[] { 1, 0, 0 });
        var packageError = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(truncatedPackage), new MemoryStream(), "correct"));
        Assert.Equal(DocxEncryptionError.Truncated, packageError.Error);
    }

    [Fact]
    public void Decrypt_PlainZipInput_ThrowsNotEncrypted()
    {
        var plain = CreateDocxBytes("plain");

        var error = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(plain), new MemoryStream(), "any"));

        Assert.Equal(DocxEncryptionError.NotEncrypted, error.Error);
    }

    [Fact]
    public void Decrypt_UnsupportedVersion_ThrowsUnsupportedVersion()
    {
        var info = new byte[8 + 4];
        info[0] = 4;
        info[2] = 2;
        info[4] = 0x40;
        var container = CreateContainer(info, new byte[8]);
        using var output = new MemoryStream();

        var error = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(container), output, "any"));

        Assert.Equal(DocxEncryptionError.UnsupportedVersion, error.Error);
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void Decrypt_UnsupportedCipherAlgorithm_ThrowsUnsupportedAlgorithm()
    {
        var infoBytes = BuildUnsupportedAlgorithmInfo();
        var container = CreateContainer(infoBytes, new byte[8]);
        using var output = new MemoryStream();

        var error = Assert.Throws<DocxEncryptionException>(() =>
            DocxEncryptedPackage.Decrypt(new MemoryStream(container), output, "any"));

        Assert.Equal(DocxEncryptionError.UnsupportedAlgorithm, error.Error);
    }

    [Fact]
    public void Encrypt_RejectsEmptyPassword()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            DocxEncryptedPackage.Encrypt(new MemoryStream(CreateDocxBytes("x")), new MemoryStream(), string.Empty));

        Assert.Contains("密码", exception.Message);
    }

    private static byte[] Encrypt(byte[] plaintext, string password, int spinCount)
    {
        using var output = new MemoryStream();
        DocxEncryptedPackage.Encrypt(new MemoryStream(plaintext), output, password, new DocxEncryptionOptions(spinCount));
        return output.ToArray();
    }

    private static byte[] CreateDocxBytes(string text)
    {
        var document = new ProEditDocument();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        return stream.ToArray();
    }

    private static string ReadText(ProEditDocument document)
    {
        return string.Join("\n", document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text));
    }

    private static (byte[] Info, byte[] Package) ReadEntries(byte[] container)
    {
        using var root = RootStorage.Open(new MemoryStream(container), StorageModeFlags.LeaveOpen);
        return (ReadStream(root, "EncryptionInfo"), ReadStream(root, "EncryptedPackage"));
    }

    private static byte[] ReadStream(RootStorage root, string name)
    {
        using var stream = root.OpenStream(name);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] CreateContainer(byte[] info, byte[] package)
    {
        using var root = RootStorage.CreateInMemory(OpenMcdf.Version.V3, StorageModeFlags.Transacted);
        using (var infoStream = root.CreateStream("EncryptionInfo"))
        {
            infoStream.Write(info, 0, info.Length);
        }

        using (var packageStream = root.CreateStream("EncryptedPackage"))
        {
            packageStream.Write(package, 0, package.Length);
        }

        root.Commit();
        var baseStream = root.BaseStream;
        baseStream.Position = 0;
        using var output = new MemoryStream();
        baseStream.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] BuildUnsupportedAlgorithmInfo()
    {
        XNamespace ns = "http://schemas.microsoft.com/office/2006/encryption";
        XNamespace pns = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";
        var salt = Convert.ToBase64String(new byte[16]);
        var document = new XDocument(
            new XElement(ns + "encryption",
                new XElement(ns + "keyData",
                    new XAttribute("saltSize", 16),
                    new XAttribute("blockSize", 16),
                    new XAttribute("keyBits", 256),
                    new XAttribute("hashSize", 64),
                    new XAttribute("cipherAlgorithm", "RC4"),
                    new XAttribute("cipherChaining", "ChainingModeCBC"),
                    new XAttribute("hashAlgorithm", "SHA512"),
                    new XAttribute("saltValue", salt)),
                new XElement(ns + "dataIntegrity",
                    new XAttribute("encryptedHmacKey", salt),
                    new XAttribute("encryptedHmacValue", salt)),
                new XElement(ns + "keyEncryptors",
                    new XElement(ns + "keyEncryptor",
                        new XAttribute("uri", "http://schemas.microsoft.com/office/2006/keyEncryptor/password"),
                        new XElement(pns + "encryptedKey",
                            new XAttribute("spinCount", 10),
                            new XAttribute("saltSize", 16),
                            new XAttribute("blockSize", 16),
                            new XAttribute("keyBits", 256),
                            new XAttribute("hashSize", 64),
                            new XAttribute("cipherAlgorithm", "RC4"),
                            new XAttribute("cipherChaining", "ChainingModeCBC"),
                            new XAttribute("hashAlgorithm", "SHA512"),
                            new XAttribute("saltValue", salt),
                            new XAttribute("encryptedVerifierHashInput", salt),
                            new XAttribute("encryptedVerifierHashValue", salt),
                            new XAttribute("encryptedKeyValue", salt))))));
        var xmlBytes = Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting));
        var result = new byte[8 + xmlBytes.Length];
        result[0] = 4;
        result[2] = 4;
        result[4] = 0x40;
        Buffer.BlockCopy(xmlBytes, 0, result, 8, xmlBytes.Length);
        return result;
    }
}
