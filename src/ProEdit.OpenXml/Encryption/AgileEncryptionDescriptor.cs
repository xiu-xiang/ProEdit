using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace ProEdit.OpenXml.Encryption;

/// <summary>
/// 解析并校验 MS-OFFCRYPTO / ECMA-376 Part 4 Agile Encryption 的 EncryptionInfo 流。
/// 只接受 AES-CBC、SHA-256/384/512 与版本 4.4；其余情况返回明确的失败分类。
/// </summary>
internal sealed class AgileEncryptionDescriptor
{
    internal const string EncryptionNamespace = "http://schemas.microsoft.com/office/2006/encryption";
    internal const string PasswordKeyEncryptorUri = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";
    private const int MaximumEncryptionInfoLength = 1024 * 1024;

    public byte[] KeyDataSalt { get; private init; } = Array.Empty<byte>();
    public HashAlgorithmName HashAlgorithm { get; private init; }
    public int HashSize { get; private init; }
    public int KeyBits { get; private init; }
    public int BlockSize { get; private init; }
    public byte[] VerifierSalt { get; private init; } = Array.Empty<byte>();
    public int SpinCount { get; private init; }
    public byte[] EncryptedVerifierHashInput { get; private init; } = Array.Empty<byte>();
    public byte[] EncryptedVerifierHashValue { get; private init; } = Array.Empty<byte>();
    public byte[] EncryptedKeyValue { get; private init; } = Array.Empty<byte>();
    public byte[] EncryptedHmacKey { get; private init; } = Array.Empty<byte>();
    public byte[] EncryptedHmacValue { get; private init; } = Array.Empty<byte>();

    /// <summary>解析 EncryptionInfo 流内容（前 8 字节为版本头，其后为 XML）。</summary>
    public static AgileEncryptionDescriptor Parse(byte[] encryptionInfo)
    {
        if (encryptionInfo.Length < 8)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.Truncated,
                "EncryptionInfo 流长度不足，加密容器可能被截断。");
        }

        var major = BinaryPrimitives.ReadUInt16LittleEndian(encryptionInfo.AsSpan(0, 2));
        var minor = BinaryPrimitives.ReadUInt16LittleEndian(encryptionInfo.AsSpan(2, 2));
        if (major != 4 || minor != 4)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedVersion,
                $"不支持的加密版本 {major}.{minor}；仅支持 Agile Encryption 4.4。");
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(encryptionInfo.AsSpan(4, 4));
        if (flags != 0x40)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedVersion,
                $"不支持的加密标志 0x{flags:X8}；仅支持 Agile Encryption 4.4（0x00000040）。");
        }

        if (encryptionInfo.Length - 8 > MaximumEncryptionInfoLength)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "EncryptionInfo 描述超过允许的大小上限。");
        }

        XDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersInDocument = MaximumEncryptionInfoLength
            };
            using var reader = XmlReader.Create(new MemoryStream(encryptionInfo, 8, encryptionInfo.Length - 8, writable: false), settings);
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "EncryptionInfo XML 描述损坏，无法解析。",
                ex);
        }

        var root = document.Root;
        if (root is null || root.Name != XName.Get("encryption", EncryptionNamespace))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "EncryptionInfo 根元素或命名空间不受支持。");
        }

        var keyData = root.Element(XName.Get("keyData", EncryptionNamespace))
            ?? throw Corrupted("EncryptionInfo 缺少 keyData 元素。");
        var cipherAlgorithm = ReadRequiredAttribute(keyData, "cipherAlgorithm");
        var cipherChaining = ReadRequiredAttribute(keyData, "cipherChaining");
        var hashAlgorithmName = ReadRequiredAttribute(keyData, "hashAlgorithm");
        var hashAlgorithm = ParseHashAlgorithm(hashAlgorithmName);
        var hashSize = ReadRequiredInt(keyData, "hashSize");
        var expectedHashSize = GetHashLength(hashAlgorithm);
        if (hashSize != expectedHashSize)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                $"keyData.hashSize={hashSize} 与哈希算法 {hashAlgorithmName} 的输出长度 {expectedHashSize} 不一致。");
        }

        ValidateCipher(cipherAlgorithm, cipherChaining);
        var keyBits = ReadRequiredInt(keyData, "keyBits");
        ValidateKeyBits(keyBits);
        var blockSize = ReadRequiredInt(keyData, "blockSize");
        if (blockSize != 16)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的 AES 分组大小 {blockSize}；仅支持 16 字节。");
        }

        var keySalt = ReadSalt(keyData, blockSize, "keyData");

        var dataIntegrity = root.Element(XName.Get("dataIntegrity", EncryptionNamespace))
            ?? throw Corrupted("EncryptionInfo 缺少 dataIntegrity 元素。");
        var encryptedHmacKey = ReadBase64Attribute(dataIntegrity, "encryptedHmacKey");
        var encryptedHmacValue = ReadBase64Attribute(dataIntegrity, "encryptedHmacValue");

        var keyEncryptors = root.Element(XName.Get("keyEncryptors", EncryptionNamespace))
            ?? throw Corrupted("EncryptionInfo 缺少 keyEncryptors 元素。");
        var passwordEncryptor = keyEncryptors
            .Elements(XName.Get("keyEncryptor", EncryptionNamespace))
            .FirstOrDefault(element => string.Equals(
                (string?)element.Attribute("uri"),
                PasswordKeyEncryptorUri,
                StringComparison.Ordinal));
        var encryptedKey = passwordEncryptor?
            .Elements()
            .FirstOrDefault(element => element.Name.LocalName == "encryptedKey");
        if (encryptedKey is null)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                "文档未提供受支持的密码密钥加密器（需要 Agile password key encryptor）。");
        }

        var verifierCipher = ReadRequiredAttribute(encryptedKey, "cipherAlgorithm");
        var verifierChaining = ReadRequiredAttribute(encryptedKey, "cipherChaining");
        var verifierHashName = ReadRequiredAttribute(encryptedKey, "hashAlgorithm");
        var verifierHash = ParseHashAlgorithm(verifierHashName);
        var verifierHashSize = ReadRequiredInt(encryptedKey, "hashSize");
        if (verifierHashSize != GetHashLength(verifierHash))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                $"encryptedKey.hashSize={verifierHashSize} 与哈希算法 {verifierHashName} 的输出长度不一致。");
        }

        ValidateCipher(verifierCipher, verifierChaining);
        var verifierKeyBits = ReadRequiredInt(encryptedKey, "keyBits");
        ValidateKeyBits(verifierKeyBits);
        var verifierBlockSize = ReadRequiredInt(encryptedKey, "blockSize");
        if (verifierBlockSize != 16)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的 AES 分组大小 {verifierBlockSize}；仅支持 16 字节。");
        }

        if (verifierKeyBits != keyBits || verifierHash != hashAlgorithm)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "keyData 与密码密钥加密器的算法参数不一致。");
        }

        var spinCount = ReadRequiredInt(encryptedKey, "spinCount");
        if (spinCount < 0 || spinCount > DocxEncryptionOptions.MaximumSpinCount)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"加密迭代次数 {spinCount} 超出支持上限 {DocxEncryptionOptions.MaximumSpinCount}。");
        }

        var verifierSalt = ReadSalt(encryptedKey, verifierBlockSize, "encryptedKey");
        var encryptedVerifierHashInput = ReadBase64Attribute(encryptedKey, "encryptedVerifierHashInput");
        var encryptedVerifierHashValue = ReadBase64Attribute(encryptedKey, "encryptedVerifierHashValue");
        var encryptedKeyValue = ReadBase64Attribute(encryptedKey, "encryptedKeyValue");

        return new AgileEncryptionDescriptor
        {
            KeyDataSalt = keySalt,
            HashAlgorithm = hashAlgorithm,
            HashSize = hashSize,
            KeyBits = keyBits,
            BlockSize = blockSize,
            VerifierSalt = verifierSalt,
            SpinCount = spinCount,
            EncryptedVerifierHashInput = encryptedVerifierHashInput,
            EncryptedVerifierHashValue = encryptedVerifierHashValue,
            EncryptedKeyValue = encryptedKeyValue,
            EncryptedHmacKey = encryptedHmacKey,
            EncryptedHmacValue = encryptedHmacValue
        };
    }

    internal static void ValidateCipher(string cipherAlgorithm, string cipherChaining)
    {
        if (!string.Equals(cipherAlgorithm, "AES", StringComparison.Ordinal)
            || !string.Equals(cipherChaining, "ChainingModeCBC", StringComparison.Ordinal))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的加密算法 {cipherAlgorithm}/{cipherChaining}；仅支持 AES/CBC。");
        }
    }

    internal static void ValidateKeyBits(int keyBits)
    {
        if (keyBits is not (128 or 192 or 256))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的密钥长度 {keyBits}；仅支持 128/192/256 位 AES 密钥。");
        }
    }

    internal static HashAlgorithmName ParseHashAlgorithm(string name)
    {
        return name switch
        {
            "SHA256" => HashAlgorithmName.SHA256,
            "SHA384" => HashAlgorithmName.SHA384,
            "SHA512" => HashAlgorithmName.SHA512,
            _ => throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的哈希算法 {name}；仅支持 SHA256、SHA384、SHA512。")
        };
    }

    private static int GetHashLength(HashAlgorithmName algorithm)
    {
        return algorithm.Name switch
        {
            "SHA256" => 32,
            "SHA384" => 48,
            "SHA512" => 64,
            _ => throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的哈希算法 {algorithm.Name}。")
        };
    }

    private static string ReadRequiredAttribute(XElement element, string name)
    {
        var value = (string?)element.Attribute(name);
        if (string.IsNullOrEmpty(value))
        {
            throw Corrupted($"EncryptionInfo 的 {element.Name.LocalName} 缺少属性 {name}。");
        }

        return value;
    }

    private static int ReadRequiredInt(XElement element, string name)
    {
        var raw = ReadRequiredAttribute(element, name);
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw Corrupted($"EncryptionInfo 的 {element.Name.LocalName}.{name} 不是有效整数：{raw}。");
        }

        return value;
    }

    private static byte[] ReadBase64Attribute(XElement element, string name)
    {
        var raw = ReadRequiredAttribute(element, name);
        try
        {
            return Convert.FromBase64String(raw);
        }
        catch (FormatException ex)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                $"EncryptionInfo 的 {element.Name.LocalName}.{name} 不是有效 Base64。",
                ex);
        }
    }

    private static byte[] ReadSalt(XElement element, int expectedBlockSize, string owner)
    {
        var saltSize = ReadRequiredInt(element, "saltSize");
        if (saltSize <= 0 || saltSize > 1024)
        {
            throw Corrupted($"EncryptionInfo 的 {owner}.saltSize={saltSize} 不合法。");
        }

        var salt = ReadBase64Attribute(element, "saltValue");
        if (salt.Length != saltSize)
        {
            throw Corrupted($"EncryptionInfo 的 {owner}.saltValue 长度 {salt.Length} 与 saltSize={saltSize} 不一致。");
        }

        // 盐需要作为 AES IV 或摘要输入；允许非分组整数倍，派生 IV 时按规范补 0x36。
        if (salt.Length == 0 || expectedBlockSize <= 0)
        {
            throw Corrupted($"EncryptionInfo 的 {owner}.saltValue 为空。");
        }

        return salt;
    }

    private static DocxEncryptionException Corrupted(string message)
    {
        return new DocxEncryptionException(DocxEncryptionError.CorruptedContainer, message);
    }
}
