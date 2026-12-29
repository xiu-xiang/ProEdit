using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ProEdit.Documents;
using ProEdit.OpenXml;
using ProEdit.OpenXml.Signatures;
using Xunit;
using ProEditDocument = ProEdit.Documents.Document;

namespace ProEdit.OpenXml.Tests;

/// <summary>
/// F28 数字签名：OPC 签名写入/验证、RSA 与 ECDSA 证书、证书链可信与不可信、
/// 篡改、部件删除、部分覆盖、格式错误、无签名与包仍可被 DOCX 导入。
/// </summary>
public sealed class PackageSignatureTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 29, 8, 30, 0, TimeSpan.Zero);

    [Fact]
    public void SignAndVerify_RsaCertificate_ReportsUntrustedByDefaultAndValidWithCustomTrust()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("RSA 签名正文", signer);

        var untrusted = DocxPackageSignatures.Verify(new MemoryStream(signed));
        Assert.Equal(PackageSignatureStatus.UntrustedCertificate, untrusted.Status);
        Assert.True(untrusted.HasSignature);
        Assert.False(untrusted.IsCertificateChainTrusted);
        Assert.Contains("ProEdit Signer (RSA)", untrusted.SignerSubject);
        Assert.False(string.IsNullOrWhiteSpace(untrusted.SignerThumbprint));
        Assert.Equal(FixedTime, untrusted.SigningTime);
        Assert.Equal(PackageSignatureCoverage.Complete, untrusted.Coverage);
        Assert.True(untrusted.CoversAllParts);
        Assert.Contains("/word/document.xml", untrusted.CoveredParts);
        Assert.Empty(untrusted.UncoveredParts);
        Assert.False(string.IsNullOrWhiteSpace(untrusted.FailureReason));
        Assert.NotEqual(X509ChainStatusFlags.NoError, untrusted.ChainStatusFlags);
        Assert.Contains("rsa-sha256", untrusted.SignatureMethod);

        var trusted = DocxPackageSignatures.Verify(new MemoryStream(signed), Trusting(root));
        Assert.Equal(PackageSignatureStatus.Valid, trusted.Status);
        Assert.True(trusted.IsCertificateChainTrusted);
        Assert.Null(trusted.FailureReason);
    }

    [Fact]
    public void SignAndVerify_EcdsaCertificate_ReportsValidWithCustomTrust()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: true);
        var signed = SignDocument("ECDSA 签名正文", signer);

        var result = DocxPackageSignatures.Verify(new MemoryStream(signed), Trusting(root));

        Assert.Equal(PackageSignatureStatus.Valid, result.Status);
        Assert.Contains("ProEdit Signer (ECDSA)", result.SignerSubject);
        Assert.Contains("ecdsa-sha256", result.SignatureMethod);
        Assert.NotEqual(X509ChainStatusFlags.NoError, DocxPackageSignatures.Verify(new MemoryStream(signed)).ChainStatusFlags);
    }

    [Fact]
    public void Sign_WritesOpcSignatureInfrastructureAndResignReplacesPreviousSignature()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var first = SignDocument("第一次签名", signer, FixedTime);
        var entries = ReadZip(first);
        Assert.True(entries.ContainsKey("_xmlsignatures/origin.sigs"));
        Assert.True(entries.ContainsKey("_xmlsignatures/sig1.xml"));
        Assert.True(entries.ContainsKey("_xmlsignatures/_rels/origin.sigs.rels"));
        var contentTypes = Encoding.UTF8.GetString(entries["[Content_Types].xml"]);
        Assert.Contains("application/vnd.openxmlformats-package.digital-signature-origin", contentTypes);
        Assert.Contains("application/vnd.openxmlformats-package.digital-signature-xmlsignature+xml", contentTypes);
        var rootRelationships = Encoding.UTF8.GetString(entries["_rels/.rels"]);
        Assert.Contains("relationships/digital-signature/origin", rootRelationships);

        var secondTime = FixedTime.AddHours(1);
        var second = SignDocument(new MemoryStream(first), signer, secondTime);
        var secondEntries = ReadZip(second);
        Assert.Single(secondEntries.Keys, name => name.Equals("_xmlsignatures/sig1.xml", StringComparison.OrdinalIgnoreCase));
        var results = DocxPackageSignatures.VerifyAll(new MemoryStream(second), Trusting(root));
        Assert.Single(results);
        Assert.Equal(secondTime, results[0].SigningTime);
        Assert.Equal(1, CountOccurrences(Encoding.UTF8.GetString(secondEntries["_rels/.rels"]), "digital-signature/origin"));
    }

    [Fact]
    public void Verify_TamperedCoveredPart_ReportsInvalidWithPartName()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("原始正文", signer);
        var tampered = MutateEntry(signed, "word/document.xml", bytes =>
        {
            var text = Encoding.UTF8.GetString(bytes);
            return Encoding.UTF8.GetBytes(text.Replace("原始正文", "被篡改正文", StringComparison.Ordinal));
        });

        var result = DocxPackageSignatures.Verify(new MemoryStream(tampered), Trusting(root));

        Assert.Equal(PackageSignatureStatus.Invalid, result.Status);
        Assert.Contains("/word/document.xml", result.FailureReason);
        Assert.Contains("摘要不匹配", result.FailureReason);
    }

    [Fact]
    public void Verify_DeletedCoveredPart_ReportsInvalid()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("删除部件", signer);
        var entries = ReadZip(signed);
        var victim = entries.Keys.First(name => name.StartsWith("word/", StringComparison.Ordinal)
                                                && !name.Equals("word/document.xml", StringComparison.Ordinal));
        var withoutPart = RemoveEntry(signed, victim);

        var result = DocxPackageSignatures.Verify(new MemoryStream(withoutPart), Trusting(root));

        Assert.Equal(PackageSignatureStatus.Invalid, result.Status);
        Assert.Contains("/" + victim, result.FailureReason);
        Assert.Contains("不存在", result.FailureReason);
    }

    [Fact]
    public void Verify_TamperedSignatureValue_ReportsInvalid()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("签名值篡改", signer);
        var tampered = MutateEntry(signed, "_xmlsignatures/sig1.xml", bytes =>
        {
            var text = Encoding.UTF8.GetString(bytes);
            var start = text.IndexOf("<SignatureValue>", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var valueStart = start + "<SignatureValue>".Length;
            var valueEnd = text.IndexOf("</SignatureValue>", valueStart, StringComparison.Ordinal);
            var value = text.Substring(valueStart, valueEnd - valueStart);
            var replacement = (value[0] == 'A' ? 'B' : 'A') + value[1..];
            return Encoding.UTF8.GetBytes(text[..valueStart] + replacement + text[valueEnd..]);
        });

        var result = DocxPackageSignatures.Verify(new MemoryStream(tampered), Trusting(root));

        Assert.Equal(PackageSignatureStatus.Invalid, result.Status);
        Assert.Contains("签名值校验失败", result.FailureReason);
    }

    [Fact]
    public void Verify_TamperedSignedInfo_ReportsInvalid()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("摘要篡改", signer);
        var tampered = MutateEntry(signed, "_xmlsignatures/sig1.xml", bytes =>
        {
            var text = Encoding.UTF8.GetString(bytes);
            var start = text.IndexOf("<DigestValue>", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var valueStart = start + "<DigestValue>".Length;
            var replacement = text[valueStart] == 'A' ? 'B' : 'A';
            return Encoding.UTF8.GetBytes(text[..valueStart] + replacement + text[(valueStart + 1)..]);
        });

        var result = DocxPackageSignatures.Verify(new MemoryStream(tampered), Trusting(root));

        Assert.Equal(PackageSignatureStatus.Invalid, result.Status);
        Assert.Contains("签名值校验失败", result.FailureReason);
    }

    [Fact]
    public void Verify_UnsignedDocument_ReportsNotSigned()
    {
        var document = CreateDocxBytes("未签名");
        var result = DocxPackageSignatures.Verify(new MemoryStream(document));

        Assert.Equal(PackageSignatureStatus.NotSigned, result.Status);
        Assert.False(result.HasSignature);
        Assert.False(result.CoversAllParts);
        Assert.Empty(result.CoveredParts);
    }

    [Fact]
    public void Verify_MalformedSignatureXml_ReportsMalformed()
    {
        var document = CreateDocxBytes("损坏签名");
        var broken = AddOrReplaceEntry(document, "_xmlsignatures/sig1.xml", Encoding.UTF8.GetBytes("<Signature"));
        var result = DocxPackageSignatures.Verify(new MemoryStream(broken));

        Assert.Equal(PackageSignatureStatus.Malformed, result.Status);
        Assert.Contains("XML", result.FailureReason);
    }

    [Fact]
    public void Verify_UnsupportedSignatureMethod_ReportsUnsupported()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("未知算法", signer);
        var tampered = MutateEntry(signed, "_xmlsignatures/sig1.xml", bytes =>
        {
            var text = Encoding.UTF8.GetString(bytes)
                .Replace("http://www.w3.org/2001/04/xmldsig-more#rsa-sha256", "http://example.invalid/custom-signature", StringComparison.Ordinal);
            return Encoding.UTF8.GetBytes(text);
        });

        var result = DocxPackageSignatures.Verify(new MemoryStream(tampered), Trusting(root));

        Assert.Equal(PackageSignatureStatus.Unsupported, result.Status);
        Assert.Contains("签名算法", result.FailureReason);
    }

    [Fact]
    public void Sign_PartialCoverage_ReportsPartialAndLeavesUncoveredPartsUnsigned()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("部分覆盖", signer, FixedTime, new[] { "/word/document.xml" });

        var verified = DocxPackageSignatures.Verify(new MemoryStream(signed), Trusting(root));
        Assert.Equal(PackageSignatureStatus.Valid, verified.Status);
        Assert.Equal(PackageSignatureCoverage.Partial, verified.Coverage);
        Assert.False(verified.CoversAllParts);
        Assert.Equal(new[] { "/word/document.xml" }, verified.CoveredParts);
        Assert.NotEmpty(verified.UncoveredParts);
        Assert.DoesNotContain("/word/document.xml", verified.UncoveredParts);

        var uncovered = verified.UncoveredParts[0];
        var tamperedUncovered = MutateEntry(signed, uncovered.TrimStart('/'), AppendByte);
        var stillValid = DocxPackageSignatures.Verify(new MemoryStream(tamperedUncovered), Trusting(root));
        Assert.Equal(PackageSignatureStatus.Valid, stillValid.Status);
        Assert.Equal(PackageSignatureCoverage.Partial, stillValid.Coverage);
    }

    [Fact]
    public void Sign_MissingRequestedPart_ThrowsMissingPart()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var document = CreateDocxBytes("缺失部件");

        var error = Assert.Throws<DocxSignatureException>(() =>
            DocxPackageSignatures.Sign(
                new MemoryStream(document),
                new MemoryStream(),
                signer,
                new DocxPackageSigningOptions { PartsToSign = new[] { "/word/not-exists.xml" } }));

        Assert.Equal(DocxSignatureError.MissingPart, error.Error);
        Assert.Contains("/word/not-exists.xml", error.Message);
    }

    [Fact]
    public void Sign_CertificateWithoutPrivateKey_ThrowsCertificateHasNoPrivateKey()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        using var publicOnly = X509CertificateLoader.LoadCertificate(signer.RawData);
        var document = CreateDocxBytes("无私钥");

        var error = Assert.Throws<DocxSignatureException>(() =>
            DocxPackageSignatures.Sign(new MemoryStream(document), new MemoryStream(), publicOnly));

        Assert.Equal(DocxSignatureError.CertificateHasNoPrivateKey, error.Error);
        Assert.Contains("私钥", error.Message);
    }

    [Fact]
    public void Sign_OutputRemainsReadableByDocxImporter()
    {
        using var root = CreateRootCertificate();
        using var signer = CreateLeafCertificate(root, useEcdsa: false);
        var signed = SignDocument("签名后仍可打开", signer);

        using var stream = new MemoryStream(signed);
        var document = new DocxImporter().Load(stream);

        Assert.Contains("签名后仍可打开", string.Join("\n", document.Blocks.OfType<ParagraphBlock>().Select(block => block.Text)));
    }

    private static DocxSignatureVerificationOptions Trusting(X509Certificate2 root)
    {
        return new DocxSignatureVerificationOptions
        {
            CustomTrustStore = new X509Certificate2Collection(root)
        };
    }

    private static byte[] SignDocument(
        string text,
        X509Certificate2 signer,
        DateTimeOffset? signingTime = null,
        IReadOnlyCollection<string>? parts = null)
    {
        return SignDocument(new MemoryStream(CreateDocxBytes(text)), signer, signingTime, parts);
    }

    private static byte[] SignDocument(
        Stream package,
        X509Certificate2 signer,
        DateTimeOffset? signingTime = null,
        IReadOnlyCollection<string>? parts = null)
    {
        using var output = new MemoryStream();
        DocxPackageSignatures.Sign(
            package,
            output,
            signer,
            new DocxPackageSigningOptions
            {
                SigningTime = signingTime ?? FixedTime,
                PartsToSign = parts
            });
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

    private static X509Certificate2 CreateRootCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=ProEdit Test Root",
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

    private static X509Certificate2 CreateLeafCertificate(X509Certificate2 issuer, bool useEcdsa)
    {
        // 叶证书有效期必须落在根证书有效期内，避免测试运行跨秒导致 notAfter 越界。
        var notBefore = new DateTimeOffset(issuer.NotBefore.ToUniversalTime()).AddMinutes(1);
        var notAfter = new DateTimeOffset(issuer.NotAfter.ToUniversalTime()).AddMinutes(-1);
        var serial = new byte[16];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;

        if (useEcdsa)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=ProEdit Signer (ECDSA)", key, HashAlgorithmName.SHA256);
            AddLeafExtensions(request);
            using var issuerKey = issuer.GetRSAPrivateKey()
                ?? throw new InvalidOperationException("测试根证书缺少 RSA 私钥。");
            var generator = X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1);
            using var issued = request.Create(issuer.SubjectName, generator, notBefore, notAfter, serial);
            return issued.CopyWithPrivateKey(key);
        }
        else
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=ProEdit Signer (RSA)",
                key,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            AddLeafExtensions(request);
            using var issued = request.Create(issuer, notBefore, notAfter, serial);
            return issued.CopyWithPrivateKey(key);
        }
    }

    private static void AddLeafExtensions(CertificateRequest request)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.4.1.311.10.3.12", "Document Signing") },
            critical: false));
    }

    private static Dictionary<string, byte[]> ReadZip(byte[] package)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            entries[entry.FullName] = buffer.ToArray();
        }

        return entries;
    }

    private static byte[] WriteZip(IReadOnlyDictionary<string, byte[]> entries)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var pair in entries)
            {
                var entry = archive.CreateEntry(pair.Key, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(pair.Value, 0, pair.Value.Length);
            }
        }

        return output.ToArray();
    }

    private static byte[] MutateEntry(byte[] package, string name, Func<byte[], byte[]> mutate)
    {
        var entries = ReadZip(package);
        Assert.True(entries.ContainsKey(name), $"包中缺少部件 {name}");
        entries[name] = mutate(entries[name]);
        return WriteZip(entries);
    }

    private static byte[] RemoveEntry(byte[] package, string name)
    {
        var entries = ReadZip(package);
        Assert.True(entries.Remove(name), $"包中缺少部件 {name}");
        return WriteZip(entries);
    }

    private static byte[] AddOrReplaceEntry(byte[] package, string name, byte[] content)
    {
        var entries = ReadZip(package);
        entries[name] = content;
        return WriteZip(entries);
    }

    private static byte[] AppendByte(byte[] content)
    {
        var result = new byte[content.Length + 1];
        Buffer.BlockCopy(content, 0, result, 0, content.Length);
        result[^1] = (byte)' ';
        return result;
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
