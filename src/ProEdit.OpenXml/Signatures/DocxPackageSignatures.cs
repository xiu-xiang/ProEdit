using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ProEdit.OpenXml.Signatures;

/// <summary>
/// OOXML 包（OPC）数字签名的写入与验证。
/// 写入时在最终包上追加 OPC 签名基础设施（_xmlsignatures/origin.sigs、签名部件、
/// 关系与内容类型覆盖），并使用 XMLDSIG 的 SignedInfo/Reference 对包内部件逐个做 SHA-256 摘要。
/// 重新签名会替换已有签名；编辑后的文档由转换器重新导出，旧签名不会自动保留。
/// </summary>
public static class DocxPackageSignatures
{
    private const string DsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    private const string OpcSignatureNamespace = "http://schemas.openxmlformats.org/package/2006/digital-signature";
    private const string RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string OriginRelationshipType = "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/origin";
    private const string SignatureRelationshipType = "http://schemas.openxmlformats.org/package/2006/relationships/digital-signature/signature";
    private const string OriginPartName = "_xmlsignatures/origin.sigs";
    private const string SignaturePartName = "_xmlsignatures/sig1.xml";
    private const string OriginRelationshipsPartName = "_xmlsignatures/_rels/origin.sigs.rels";
    private const string OriginContentType = "application/vnd.openxmlformats-package.digital-signature-origin";
    private const string SignatureContentType = "application/vnd.openxmlformats-package.digital-signature-xmlsignature+xml";
    private const string ContentTypesPartName = "[Content_Types].xml";
    private const string RootRelationshipsPartName = "_rels/.rels";
    private const string CanonicalizationAlgorithm = "http://www.w3.org/2001/10/xml-exc-c14n#";
    private const string Sha256DigestAlgorithm = "http://www.w3.org/2001/04/xmlenc#sha256";
    private const string Sha512DigestAlgorithm = "http://www.w3.org/2001/04/xmlenc#sha512";
    private const string RsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
    private const string RsaSha384 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha384";
    private const string RsaSha512 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha512";
    private const string EcdsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256";
    private const string EcdsaSha384 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384";
    private const string EcdsaSha512 = "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512";
    private const string SignatureId = "idPackageSignature";
    private const int MaximumSignatureXmlLength = 4 * 1024 * 1024;

    /// <summary>
    /// 对 DOCX 包执行数字签名并写入 <paramref name="output"/>。
    /// 不会自动调用或持久化用户私钥；证书必须由宿主显式提供。
    /// </summary>
    public static void Sign(
        Stream package,
        Stream output,
        X509Certificate2 certificate,
        DocxPackageSigningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
        {
            throw new DocxSignatureException(
                DocxSignatureError.CertificateHasNoPrivateKey,
                "所选证书不包含私钥，无法用于数字签名。");
        }

        if (!output.CanWrite)
        {
            throw new ArgumentException("输出流不可写。", nameof(output));
        }

        var entries = ReadPackageEntries(ReadAllBytes(package));
        EnsureRequiredParts(entries);
        var keyKind = ResolveKeyKind(certificate);
        var signatureMethodUri = keyKind == SigningKeyKind.Ecdsa ? EcdsaSha256 : RsaSha256;

        var eligibleParts = entries.Keys
            .Where(IsSignablePart)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        var targetParts = ResolveTargetParts(options?.PartsToSign, eligibleParts);
        if (targetParts.Count == 0)
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "包内没有可签名的部件。");
        }

        var references = new List<SignatureReference>(targetParts.Count);
        foreach (var partName in targetParts)
        {
            var digest = SHA256.HashData(entries[partName]);
            references.Add(new SignatureReference(
                "/" + partName,
                Sha256DigestAlgorithm,
                Convert.ToBase64String(digest),
                digest,
                HashAlgorithmName.SHA256));
        }

        var canonicalSignedInfo = BuildCanonicalSignedInfo(signatureMethodUri, references);
        var signatureBytes = SignData(certificate, keyKind, Encoding.UTF8.GetBytes(canonicalSignedInfo));
        var signingTime = (options?.SigningTime ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var signatureXml = BuildSignatureDocument(certificate, signatureMethodUri, references, signatureBytes, signingTime);
        var originRelationships = BuildOriginRelationships();

        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var pair in entries)
            {
                if (IsSignatureInfrastructure(pair.Key))
                {
                    // 重新签名：移除旧签名部件及其关系/内容类型，再写入新签名。
                    continue;
                }

                var content = pair.Key switch
                {
                    RootRelationshipsPartName => UpdateRootRelationships(pair.Value),
                    ContentTypesPartName => UpdateContentTypes(pair.Value),
                    _ => pair.Value
                };
                WriteEntry(archive, pair.Key, content);
            }

            WriteEntry(archive, OriginPartName, Array.Empty<byte>());
            WriteEntry(archive, SignaturePartName, signatureXml);
            WriteEntry(archive, OriginRelationshipsPartName, originRelationships);
        }
    }

    /// <summary>验证包中的第一个数字签名；没有签名时返回 <see cref="PackageSignatureStatus.NotSigned"/>。</summary>
    public static PackageSignatureInfo Verify(Stream package, DocxSignatureVerificationOptions? options = null)
    {
        var all = VerifyAll(package, options);
        return all.Count == 0 ? PackageSignatureInfo.NotSigned() : all[0];
    }

    /// <summary>验证包内所有数字签名部件，按部件路径排序返回结果。</summary>
    public static IReadOnlyList<PackageSignatureInfo> VerifyAll(
        Stream package,
        DocxSignatureVerificationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(package);

        Dictionary<string, byte[]> entries;
        try
        {
            entries = ReadPackageEntries(ReadAllBytes(package));
        }
        catch (DocxSignatureException ex)
        {
            return new[]
            {
                PackageSignatureInfo.Failure(PackageSignatureStatus.Malformed, ex.Message)
            };
        }

        var signatureParts = entries.Keys
            .Where(IsSignaturePart)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        if (signatureParts.Count == 0)
        {
            return Array.Empty<PackageSignatureInfo>();
        }

        var results = new List<PackageSignatureInfo>(signatureParts.Count);
        foreach (var signaturePart in signatureParts)
        {
            results.Add(VerifySignaturePart(entries, signaturePart, options));
        }

        return results;
    }

    private static PackageSignatureInfo VerifySignaturePart(
        Dictionary<string, byte[]> entries,
        string signaturePartName,
        DocxSignatureVerificationOptions? options)
    {
        XDocument document;
        try
        {
            document = ParseXml(entries[signaturePartName], MaximumSignatureXmlLength);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Malformed,
                "签名部件 XML 解析失败：" + ex.Message,
                signaturePartName);
        }

        var root = document.Root;
        XNamespace dsig = DsigNamespace;
        if (root is null || root.Name != dsig + "Signature")
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Malformed,
                "签名部件根元素不是 XMLDSIG Signature。",
                signaturePartName);
        }

        var signedInfo = root.Element(dsig + "SignedInfo");
        var signatureValueText = root.Element(dsig + "SignatureValue")?.Value?.Trim();
        if (signedInfo is null || string.IsNullOrEmpty(signatureValueText))
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Malformed,
                "签名部件缺少 SignedInfo 或 SignatureValue。",
                signaturePartName);
        }

        var canonicalization = (string?)signedInfo.Element(dsig + "CanonicalizationMethod")?.Attribute("Algorithm");
        if (!string.Equals(canonicalization, CanonicalizationAlgorithm, StringComparison.Ordinal))
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Unsupported,
                $"不支持的签名规范化算法：{canonicalization ?? "(缺失)"}。",
                signaturePartName);
        }

        var signatureMethodUri = (string?)signedInfo.Element(dsig + "SignatureMethod")?.Attribute("Algorithm");
        if (!TryParseSignatureMethod(signatureMethodUri, out var signatureKind, out var signatureHash))
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Unsupported,
                $"不支持的签名算法：{signatureMethodUri ?? "(缺失)"}。",
                signaturePartName,
                signatureMethod: signatureMethodUri);
        }

        var references = new List<SignatureReference>();
        foreach (var referenceElement in signedInfo.Elements(dsig + "Reference"))
        {
            var uri = (string?)referenceElement.Attribute("URI");
            var digestMethod = (string?)referenceElement.Element(dsig + "DigestMethod")?.Attribute("Algorithm");
            var digestValue = referenceElement.Element(dsig + "DigestValue")?.Value?.Trim();
            if (string.IsNullOrEmpty(uri) || string.IsNullOrEmpty(digestValue))
            {
                return PackageSignatureInfo.Failure(
                    PackageSignatureStatus.Malformed,
                    "签名引用缺少 URI 或 DigestValue。",
                    signaturePartName,
                    signatureMethod: signatureMethodUri);
            }

            if (!TryParseDigestMethod(digestMethod, out var digestHash))
            {
                return PackageSignatureInfo.Failure(
                    PackageSignatureStatus.Unsupported,
                    $"不支持的摘要算法：{digestMethod ?? "(缺失)"}。",
                    signaturePartName,
                    signatureMethod: signatureMethodUri);
            }

            byte[] digestBytes;
            try
            {
                digestBytes = Convert.FromBase64String(digestValue);
            }
            catch (FormatException)
            {
                return PackageSignatureInfo.Failure(
                    PackageSignatureStatus.Malformed,
                    "签名引用中的 DigestValue 不是有效 Base64。",
                    signaturePartName,
                    signatureMethod: signatureMethodUri);
            }

            references.Add(new SignatureReference(uri, digestMethod!, digestValue, digestBytes, digestHash));
        }

        if (references.Count == 0)
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Malformed,
                "签名未覆盖任何部件。",
                signaturePartName,
                signatureMethod: signatureMethodUri);
        }

        var certificateElement = root.Descendants(dsig + "X509Certificate").FirstOrDefault();
        if (certificateElement is null)
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Malformed,
                "签名部件缺少 X509Certificate。",
                signaturePartName,
                signatureMethod: signatureMethodUri);
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificateElement.Value.Trim()));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return PackageSignatureInfo.Failure(
                PackageSignatureStatus.Malformed,
                "签名证书无法解析：" + ex.Message,
                signaturePartName,
                signatureMethod: signatureMethodUri);
        }

        using (certificate)
        {
            var coveredParts = references.Select(reference => NormalizePartUri(reference.Uri)).ToList();
            var uncoveredParts = ComputeUncoveredParts(entries, coveredParts);
            var coverage = coveredParts.Count == 0
                ? PackageSignatureCoverage.None
                : uncoveredParts.Count == 0
                    ? PackageSignatureCoverage.Complete
                    : PackageSignatureCoverage.Partial;
            var signingTime = ReadSigningTime(root);
            var signerSubject = certificate.Subject;
            var signerThumbprint = certificate.Thumbprint;

            byte[] signatureBytes;
            try
            {
                signatureBytes = Convert.FromBase64String(signatureValueText);
            }
            catch (FormatException)
            {
                return PackageSignatureInfo.Failure(
                    PackageSignatureStatus.Malformed,
                    "SignatureValue 不是有效 Base64。",
                    signaturePartName,
                    coveredParts,
                    uncoveredParts,
                    coverage,
                    signerSubject,
                    signerThumbprint,
                    signingTime,
                    signatureMethod: signatureMethodUri);
            }

            var canonicalSignedInfo = BuildCanonicalSignedInfo(signatureMethodUri!, references);
            if (!VerifySignatureData(certificate, signatureKind, signatureHash, Encoding.UTF8.GetBytes(canonicalSignedInfo), signatureBytes))
            {
                return PackageSignatureInfo.Failure(
                    PackageSignatureStatus.Invalid,
                    "签名值校验失败：SignedInfo 内容可能已被篡改。",
                    signaturePartName,
                    coveredParts,
                    uncoveredParts,
                    coverage,
                    signerSubject,
                    signerThumbprint,
                    signingTime,
                    signatureMethod: signatureMethodUri);
            }

            foreach (var reference in references)
            {
                var partName = NormalizePartName(reference.Uri);
                if (!entries.TryGetValue(partName, out var content))
                {
                    return PackageSignatureInfo.Failure(
                        PackageSignatureStatus.Invalid,
                        $"签名覆盖的部件 {NormalizePartUri(reference.Uri)} 不存在（可能已被删除）。",
                        signaturePartName,
                        coveredParts,
                        uncoveredParts,
                        coverage,
                        signerSubject,
                        signerThumbprint,
                        signingTime,
                        signatureMethod: signatureMethodUri);
                }

                var actualDigest = ComputeDigest(reference.HashAlgorithm, content);
                if (!CryptographicOperations.FixedTimeEquals(actualDigest, reference.DigestBytes))
                {
                    return PackageSignatureInfo.Failure(
                        PackageSignatureStatus.Invalid,
                        $"部件 {NormalizePartUri(reference.Uri)} 的内容已被修改（摘要不匹配）。",
                        signaturePartName,
                        coveredParts,
                        uncoveredParts,
                        coverage,
                        signerSubject,
                        signerThumbprint,
                        signingTime,
                        signatureMethod: signatureMethodUri);
                }
            }

            var chainResult = BuildCertificateChain(certificate, options);
            var status = chainResult.Trusted
                ? PackageSignatureStatus.Valid
                : PackageSignatureStatus.UntrustedCertificate;
            var failureReason = chainResult.Trusted
                ? null
                : "证书链不受当前系统/宿主信任：" + (chainResult.Text ?? "未知原因");
            return PackageSignatureInfo.Success(
                status,
                signerSubject,
                signerThumbprint,
                signingTime,
                coveredParts,
                uncoveredParts,
                coverage,
                chainResult.Trusted,
                chainResult.Flags,
                chainResult.Text,
                signatureMethodUri,
                signaturePartName,
                failureReason);
        }
    }

    private static byte[] BuildSignatureDocument(
        X509Certificate2 certificate,
        string signatureMethodUri,
        IReadOnlyList<SignatureReference> references,
        byte[] signatureBytes,
        DateTimeOffset signingTime)
    {
        XNamespace dsig = DsigNamespace;
        XNamespace opc = OpcSignatureNamespace;
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(
                dsig + "Signature",
                new XAttribute("Id", SignatureId),
                new XElement(
                    dsig + "SignedInfo",
                    new XElement(dsig + "CanonicalizationMethod", new XAttribute("Algorithm", CanonicalizationAlgorithm)),
                    new XElement(dsig + "SignatureMethod", new XAttribute("Algorithm", signatureMethodUri)),
                    references.Select(reference => new XElement(
                        dsig + "Reference",
                        new XAttribute("URI", reference.Uri),
                        new XElement(dsig + "DigestMethod", new XAttribute("Algorithm", reference.DigestMethod)),
                        new XElement(dsig + "DigestValue", reference.DigestValue)))),
                new XElement(dsig + "SignatureValue", Convert.ToBase64String(signatureBytes)),
                new XElement(
                    dsig + "KeyInfo",
                    new XElement(
                        dsig + "X509Data",
                        new XElement(dsig + "X509Certificate", Convert.ToBase64String(certificate.RawData)))),
                new XElement(
                    dsig + "Object",
                    new XAttribute("Id", "idSignatureProperties"),
                    new XElement(
                        dsig + "SignatureProperties",
                        new XElement(
                            dsig + "SignatureProperty",
                            new XAttribute("Id", "idSignatureTime"),
                            new XAttribute("Target", "#" + SignatureId),
                            new XElement(
                                opc + "SignatureTime",
                                new XElement(opc + "Format", "YYYY-MM-DDThh:mm:ssZ"),
                                new XElement(
                                    opc + "Value",
                                    signingTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))))))));
        return SerializeXml(document);
    }

    /// <summary>
    /// 按规范化形式生成 SignedInfo 字节：显式默认命名空间、空元素展开为开始/结束标签、
    /// 引用顺序与写入时一致。验证时依据解析出的值重建同一字节序列，避免依赖原始空白。
    /// </summary>
    private static string BuildCanonicalSignedInfo(
        string signatureMethodUri,
        IReadOnlyList<SignatureReference> references)
    {
        var builder = new StringBuilder();
        builder.Append("<SignedInfo xmlns=\"").Append(DsigNamespace).Append("\">");
        builder.Append("<CanonicalizationMethod Algorithm=\"").Append(CanonicalizationAlgorithm).Append("\"></CanonicalizationMethod>");
        builder.Append("<SignatureMethod Algorithm=\"").Append(EscapeAttribute(signatureMethodUri)).Append("\"></SignatureMethod>");
        foreach (var reference in references)
        {
            builder.Append("<Reference URI=\"").Append(EscapeAttribute(reference.Uri)).Append("\">");
            builder.Append("<DigestMethod Algorithm=\"").Append(EscapeAttribute(reference.DigestMethod)).Append("\"></DigestMethod>");
            builder.Append("<DigestValue>").Append(EscapeText(reference.DigestValue)).Append("</DigestValue>");
            builder.Append("</Reference>");
        }

        builder.Append("</SignedInfo>");
        return builder.ToString();
    }

    private static byte[] UpdateRootRelationships(byte[] content)
    {
        XDocument document;
        try
        {
            document = ParseXml(content, MaximumSignatureXmlLength);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "_rels/.rels 损坏，无法追加数字签名关系：" + ex.Message,
                ex);
        }

        var root = document.Root;
        XNamespace ns = RelationshipsNamespace;
        if (root is null || root.Name != ns + "Relationships")
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "_rels/.rels 根元素不是 Relationships，无法写入签名关系。");
        }

        foreach (var relationship in root.Elements(ns + "Relationship").ToList())
        {
            var type = (string?)relationship.Attribute("Type");
            var target = (string?)relationship.Attribute("Target");
            if (string.Equals(type, OriginRelationshipType, StringComparison.Ordinal)
                || string.Equals(target, OriginPartName, StringComparison.OrdinalIgnoreCase))
            {
                relationship.Remove();
            }
        }

        var usedIds = new HashSet<string>(
            root.Elements(ns + "Relationship").SelectMany(element =>
                element.Attribute("Id") is { } id ? new[] { id.Value } : Array.Empty<string>()),
            StringComparer.Ordinal);
        var relationshipId = CreateUniqueRelationshipId(usedIds, "rIdProEditSig");
        root.Add(new XElement(
            ns + "Relationship",
            new XAttribute("Id", relationshipId),
            new XAttribute("Type", OriginRelationshipType),
            new XAttribute("Target", OriginPartName)));
        return SerializeXml(document);
    }

    private static byte[] UpdateContentTypes(byte[] content)
    {
        XDocument document;
        try
        {
            document = ParseXml(content, MaximumSignatureXmlLength);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "[Content_Types].xml 损坏，无法追加签名内容类型：" + ex.Message,
                ex);
        }

        var root = document.Root;
        XNamespace ns = ContentTypesNamespace;
        if (root is null || root.Name != ns + "Types")
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "[Content_Types].xml 根元素不是 Types，无法写入签名内容类型。");
        }

        foreach (var overrideElement in root.Elements(ns + "Override").ToList())
        {
            var partName = (string?)overrideElement.Attribute("PartName");
            if (partName is not null
                && partName.StartsWith("/_xmlsignatures/", StringComparison.OrdinalIgnoreCase))
            {
                overrideElement.Remove();
            }
        }

        root.Add(
            new XElement(
                ns + "Override",
                new XAttribute("PartName", "/" + OriginPartName),
                new XAttribute("ContentType", OriginContentType)),
            new XElement(
                ns + "Override",
                new XAttribute("PartName", "/" + SignaturePartName),
                new XAttribute("ContentType", SignatureContentType)));
        return SerializeXml(document);
    }

    private static byte[] BuildOriginRelationships()
    {
        XNamespace ns = RelationshipsNamespace;
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(
                ns + "Relationships",
                new XElement(
                    ns + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", SignatureRelationshipType),
                    new XAttribute("Target", "sig1.xml"))));
        return SerializeXml(document);
    }

    private static string CreateUniqueRelationshipId(HashSet<string> usedIds, string prefix)
    {
        var index = 1;
        while (usedIds.Contains(prefix + index.ToString(CultureInfo.InvariantCulture)))
        {
            index++;
        }

        return prefix + index.ToString(CultureInfo.InvariantCulture);
    }

    private static void EnsureRequiredParts(Dictionary<string, byte[]> entries)
    {
        if (!entries.ContainsKey(ContentTypesPartName))
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "待签名文件缺少 [Content_Types].xml，不是有效的 OOXML 包。");
        }

        if (!entries.ContainsKey(RootRelationshipsPartName))
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "待签名文件缺少 _rels/.rels，不是有效的 OOXML 包。");
        }
    }

    private static List<string> ResolveTargetParts(
        IReadOnlyCollection<string>? requestedParts,
        List<string> eligibleParts)
    {
        if (requestedParts is null || requestedParts.Count == 0)
        {
            return eligibleParts;
        }

        var eligibleSet = new HashSet<string>(eligibleParts, StringComparer.Ordinal);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var requested in requestedParts)
        {
            var normalized = NormalizePartName(requested);
            if (!eligibleSet.Contains(normalized))
            {
                throw new DocxSignatureException(
                    DocxSignatureError.MissingPart,
                    $"指定的签名部件不存在或不可签名：{NormalizePartUri(requested)}。");
            }

            result.Add(normalized);
        }

        return result.OrderBy(name => name, StringComparer.Ordinal).ToList();
    }

    private static List<string> ComputeUncoveredParts(
        Dictionary<string, byte[]> entries,
        IReadOnlyList<string> coveredParts)
    {
        var coveredSet = new HashSet<string>(coveredParts, StringComparer.OrdinalIgnoreCase);
        var uncovered = new List<string>();
        foreach (var name in entries.Keys.Where(IsSignablePart).OrderBy(name => name, StringComparer.Ordinal))
        {
            var partUri = NormalizePartUri(name);
            if (!coveredSet.Contains(partUri))
            {
                uncovered.Add(partUri);
            }
        }

        return uncovered;
    }

    private static bool IsSignablePart(string name)
    {
        return !string.Equals(name, ContentTypesPartName, StringComparison.OrdinalIgnoreCase)
               && !string.Equals(name, RootRelationshipsPartName, StringComparison.OrdinalIgnoreCase)
               && !IsSignatureInfrastructure(name);
    }

    private static bool IsSignatureInfrastructure(string name)
    {
        return name.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSignaturePart(string name)
    {
        return IsSignatureInfrastructure(name)
               && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePartName(string partUri)
    {
        return partUri.Replace('\\', '/').TrimStart('/');
    }

    private static string NormalizePartUri(string partUri)
    {
        return "/" + NormalizePartName(partUri);
    }

    private static Dictionary<string, byte[]> ReadPackageEntries(byte[] packageBytes)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var archive = new ZipArchive(new MemoryStream(packageBytes, writable: false), ZipArchiveMode.Read);
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith("/", StringComparison.Ordinal))
                {
                    continue;
                }

                if (entries.ContainsKey(name))
                {
                    throw new DocxSignatureException(
                        DocxSignatureError.InvalidPackage,
                        $"OOXML 包包含重复部件：{name}。");
                }

                using var entryStream = entry.Open();
                using var buffer = new MemoryStream();
                entryStream.CopyTo(buffer);
                entries[name] = buffer.ToArray();
            }
        }
        catch (InvalidDataException ex)
        {
            throw new DocxSignatureException(
                DocxSignatureError.InvalidPackage,
                "文件不是有效的 ZIP/OOXML 包：" + ex.Message,
                ex);
        }

        return entries;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        if (content.Length > 0)
        {
            stream.Write(content, 0, content.Length);
        }
    }

    private static XDocument ParseXml(byte[] bytes, int maximumLength)
    {
        if (bytes.Length > maximumLength)
        {
            throw new InvalidDataException($"XML 内容超过允许大小 {maximumLength} 字节。");
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = maximumLength
        };
        using var reader = XmlReader.Create(new MemoryStream(bytes, writable: false), settings);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static byte[] SerializeXml(XDocument document)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            CloseOutput = false
        }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static SigningKeyKind ResolveKeyKind(X509Certificate2 certificate)
    {
        try
        {
            using var rsa = certificate.GetRSAPublicKey();
            if (rsa is not null)
            {
                return SigningKeyKind.Rsa;
            }

            using var ecdsa = certificate.GetECDsaPublicKey();
            if (ecdsa is not null)
            {
                return SigningKeyKind.Ecdsa;
            }
        }
        catch (CryptographicException ex)
        {
            throw new DocxSignatureException(
                DocxSignatureError.CryptoFailure,
                "无法读取证书公钥：" + ex.Message,
                ex);
        }

        throw new DocxSignatureException(
            DocxSignatureError.UnsupportedKeyAlgorithm,
            "不支持的证书密钥算法；仅支持 RSA 与 ECDSA 证书。");
    }

    private static byte[] SignData(X509Certificate2 certificate, SigningKeyKind kind, byte[] data)
    {
        try
        {
            if (kind == SigningKeyKind.Rsa)
            {
                using var rsa = certificate.GetRSAPrivateKey()
                    ?? throw new DocxSignatureException(
                        DocxSignatureError.CertificateHasNoPrivateKey,
                        "所选证书不包含 RSA 私钥，无法用于数字签名。");
                return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }

            using var ecdsa = certificate.GetECDsaPrivateKey()
                ?? throw new DocxSignatureException(
                    DocxSignatureError.CertificateHasNoPrivateKey,
                    "所选证书不包含 ECDSA 私钥，无法用于数字签名。");
            return ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException ex)
        {
            throw new DocxSignatureException(
                DocxSignatureError.CryptoFailure,
                "使用证书私钥签名失败：" + ex.Message,
                ex);
        }
    }

    private static bool VerifySignatureData(
        X509Certificate2 certificate,
        SigningKeyKind kind,
        HashAlgorithmName hashAlgorithm,
        byte[] data,
        byte[] signature)
    {
        try
        {
            if (kind == SigningKeyKind.Rsa)
            {
                using var rsa = certificate.GetRSAPublicKey();
                return rsa is not null && rsa.VerifyData(data, signature, hashAlgorithm, RSASignaturePadding.Pkcs1);
            }

            using var ecdsa = certificate.GetECDsaPublicKey();
            return ecdsa is not null
                   && ecdsa.VerifyData(data, signature, hashAlgorithm, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static bool TryParseSignatureMethod(
        string? uri,
        out SigningKeyKind kind,
        out HashAlgorithmName hashAlgorithm)
    {
        switch (uri)
        {
            case RsaSha256:
                kind = SigningKeyKind.Rsa;
                hashAlgorithm = HashAlgorithmName.SHA256;
                return true;
            case RsaSha384:
                kind = SigningKeyKind.Rsa;
                hashAlgorithm = HashAlgorithmName.SHA384;
                return true;
            case RsaSha512:
                kind = SigningKeyKind.Rsa;
                hashAlgorithm = HashAlgorithmName.SHA512;
                return true;
            case EcdsaSha256:
                kind = SigningKeyKind.Ecdsa;
                hashAlgorithm = HashAlgorithmName.SHA256;
                return true;
            case EcdsaSha384:
                kind = SigningKeyKind.Ecdsa;
                hashAlgorithm = HashAlgorithmName.SHA384;
                return true;
            case EcdsaSha512:
                kind = SigningKeyKind.Ecdsa;
                hashAlgorithm = HashAlgorithmName.SHA512;
                return true;
            default:
                kind = SigningKeyKind.Rsa;
                hashAlgorithm = HashAlgorithmName.SHA256;
                return false;
        }
    }

    private static bool TryParseDigestMethod(string? uri, out HashAlgorithmName hashAlgorithm)
    {
        switch (uri)
        {
            case Sha256DigestAlgorithm:
                hashAlgorithm = HashAlgorithmName.SHA256;
                return true;
            case Sha512DigestAlgorithm:
                hashAlgorithm = HashAlgorithmName.SHA512;
                return true;
            default:
                hashAlgorithm = HashAlgorithmName.SHA256;
                return false;
        }
    }

    private static byte[] ComputeDigest(HashAlgorithmName algorithm, byte[] content)
    {
        return algorithm.Name switch
        {
            "SHA256" => SHA256.HashData(content),
            "SHA512" => SHA512.HashData(content),
            _ => throw new DocxSignatureException(
                DocxSignatureError.CryptoFailure,
                $"不支持的摘要算法：{algorithm.Name}。")
        };
    }

    private static DateTimeOffset? ReadSigningTime(XElement root)
    {
        var signatureTime = root.Descendants().FirstOrDefault(element => element.Name.LocalName == "SignatureTime");
        var valueElement = signatureTime?.Elements().FirstOrDefault(element => element.Name.LocalName == "Value");
        if (valueElement is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            valueElement.Value.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static CertificateChainResult BuildCertificateChain(
        X509Certificate2 certificate,
        DocxSignatureVerificationOptions? options)
    {
        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = options?.RevocationMode ?? X509RevocationMode.NoCheck;
            if (options?.CustomTrustStore is { } trustStore && trustStore.Count > 0)
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.AddRange(trustStore);
            }

            if (options?.ExtraStore is { } extraStore && extraStore.Count > 0)
            {
                chain.ChainPolicy.ExtraStore.AddRange(extraStore);
            }

            var trusted = chain.Build(certificate);
            if (trusted)
            {
                return new CertificateChainResult(true, X509ChainStatusFlags.NoError, null);
            }

            var flags = X509ChainStatusFlags.NoError;
            var parts = new List<string>();
            foreach (var status in chain.ChainStatus)
            {
                flags |= status.Status;
                var info = string.IsNullOrWhiteSpace(status.StatusInformation)
                    ? status.Status.ToString()
                    : status.Status + ": " + status.StatusInformation.Trim();
                parts.Add(info);
            }

            return new CertificateChainResult(
                false,
                flags,
                parts.Count == 0 ? "证书链构建失败" : string.Join("；", parts));
        }
        catch (CryptographicException ex)
        {
            return new CertificateChainResult(false, X509ChainStatusFlags.NoError, "证书链构建异常：" + ex.Message);
        }
    }

    private static string EscapeAttribute(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
    }

    private static string EscapeText(string value)
    {
        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);
    }

    private enum SigningKeyKind
    {
        Rsa,
        Ecdsa
    }

    private sealed record SignatureReference(
        string Uri,
        string DigestMethod,
        string DigestValue,
        byte[] DigestBytes,
        HashAlgorithmName HashAlgorithm);

    private readonly record struct CertificateChainResult(bool Trusted, X509ChainStatusFlags Flags, string? Text);
}
