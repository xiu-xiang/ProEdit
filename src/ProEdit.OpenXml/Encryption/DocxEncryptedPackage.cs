using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using OpenMcdf;

namespace ProEdit.OpenXml.Encryption;

/// <summary>
/// OOXML Agile Encryption（MS-OFFCRYPTO / ECMA-376 Part 4）的密码加密与解密。
/// 输出为标准复合文档容器：EncryptionInfo + EncryptedPackage 两个流；
/// 加密算法固定为 AES-256-CBC、SHA-512、100000 次迭代（可通过选项降低迭代次数）。
/// </summary>
public static class DocxEncryptedPackage
{
    public const string EncryptionInfoEntryName = "EncryptionInfo";
    public const string EncryptedPackageEntryName = "EncryptedPackage";

    private const int SegmentSize = 4096;
    private const int BlockSize = 16;
    private const int KeyBits = 256;
    private const int SaltSize = 16;
    private const uint AgileVersionMajor = 4;
    private const uint AgileVersionMinor = 4;
    private const uint AgileFlags = 0x40;
    private const int MaximumPlainLength = 1024 * 1024 * 1024; // 1 GiB 安全上限，避免恶意长度导致异常分配

    private static readonly byte[] CfbSignature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
    private static readonly byte[] VerifierInputBlock = { 0xfe, 0xa7, 0xd2, 0x76, 0x3b, 0x4b, 0x9e, 0x79 };
    private static readonly byte[] HashedVerifierBlock = { 0xd7, 0xaa, 0x0f, 0x6d, 0x30, 0x61, 0x34, 0x4e };
    private static readonly byte[] CryptoKeyBlock = { 0x14, 0x6e, 0x0b, 0xe7, 0xab, 0xac, 0xd0, 0xd6 };
    private static readonly byte[] IntegrityKeyBlock = { 0x5f, 0xb2, 0xad, 0x01, 0x0c, 0xb9, 0xe1, 0xf6 };
    private static readonly byte[] IntegrityValueBlock = { 0xa0, 0x67, 0x7f, 0x02, 0xb2, 0x2c, 0x84, 0x33 };
    private static readonly HashAlgorithmName EncryptHashAlgorithm = HashAlgorithmName.SHA512;

    /// <summary>判断流是否为 OLE 复合文档（OOXML 加密容器）格式；不修改可定位流的当前位置。</summary>
    public static bool IsEncrypted(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("检测加密容器需要可读取且可定位的流。", nameof(stream));
        }

        var position = stream.Position;
        try
        {
            stream.Position = 0;
            Span<byte> header = stackalloc byte[CfbSignature.Length];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            return read == header.Length && header.SequenceEqual(CfbSignature);
        }
        finally
        {
            stream.Position = position;
        }
    }

    /// <summary>判断文件是否为 OOXML 加密容器（不验证密码）。</summary>
    public static bool IsEncryptedFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return IsEncrypted(stream);
    }

    /// <summary>
    /// 将明文 DOCX 包加密为 Agile 加密容器并写入 <paramref name="output"/>。
    /// 密码只在调用期间使用，不写入输出、日志或异常消息。
    /// </summary>
    public static void Encrypt(
        Stream plaintextPackage,
        Stream output,
        string password,
        DocxEncryptionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(plaintextPackage);
        ArgumentNullException.ThrowIfNull(output);
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException("加密密码不能为空。", nameof(password));
        }

        if (!output.CanWrite)
        {
            throw new ArgumentException("输出流不可写。", nameof(output));
        }

        if (!output.CanSeek)
        {
            throw new ArgumentException("加密容器写入需要可定位的输出流。", nameof(output));
        }

        var spinCount = (options ?? new DocxEncryptionOptions()).SpinCount;
        var plainBytes = ReadAllBytes(plaintextPackage);
        var hashSize = GetHashLength(EncryptHashAlgorithm);
        var keySalt = RandomNumberGenerator.GetBytes(SaltSize);
        var verifierSalt = RandomNumberGenerator.GetBytes(SaltSize);
        var verifierInput = RandomNumberGenerator.GetBytes(SaltSize);
        var verifierHash = Hash(EncryptHashAlgorithm, verifierInput);
        var secretKey = RandomNumberGenerator.GetBytes(KeyBits / 8);
        var integritySalt = RandomNumberGenerator.GetBytes(hashSize);

        var passwordHash = HashPassword(password, EncryptHashAlgorithm, verifierSalt, spinCount);
        var encryptedVerifierInput = EncryptPasswordBlock(
            passwordHash, EncryptHashAlgorithm, verifierSalt, VerifierInputBlock, verifierInput, BlockSize, KeyBits);
        var encryptedVerifierHash = EncryptPasswordBlock(
            passwordHash, EncryptHashAlgorithm, verifierSalt, HashedVerifierBlock, verifierHash, BlockSize, KeyBits);
        var encryptedKeyValue = EncryptPasswordBlock(
            passwordHash, EncryptHashAlgorithm, verifierSalt, CryptoKeyBlock, secretKey, BlockSize, KeyBits);

        var hmacKey = PadWithZeros(integritySalt, RoundUpToBlock(integritySalt.Length, BlockSize));
        var encryptedHmacKey = EncryptSecretBlock(
            secretKey, EncryptHashAlgorithm, keySalt, IntegrityKeyBlock, hmacKey, BlockSize);

        using var encryptedPackage = new MemoryStream();
        WriteUInt64LittleEndian(encryptedPackage, (ulong)plainBytes.Length);

        var segmentNumber = new byte[4];
        var offset = 0;
        long segmentIndex = 0;
        while (offset < plainBytes.Length)
        {
            var count = Math.Min(SegmentSize, plainBytes.Length - offset);
            var isLast = offset + count >= plainBytes.Length;
            var payload = isLast
                ? AddPkcs7Padding(plainBytes.AsSpan(offset, count), BlockSize)
                : plainBytes.AsSpan(offset, count);
            BinaryPrimitives.WriteUInt32LittleEndian(segmentNumber, checked((uint)segmentIndex));
            var iv = GenerateIv(EncryptHashAlgorithm, keySalt, segmentNumber, BlockSize);
            var cipher = EncryptCbc(secretKey, iv, payload);
            encryptedPackage.Write(cipher, 0, cipher.Length);
            offset += count;
            segmentIndex++;
        }

        var encryptedPackageBytes = encryptedPackage.ToArray();
        var hmacValue = ComputeHmac(EncryptHashAlgorithm, integritySalt, encryptedPackageBytes);
        var hmacValuePadded = PadWithZeros(hmacValue, RoundUpToBlock(hmacValue.Length, BlockSize));
        var encryptedHmacValue = EncryptSecretBlock(
            secretKey, EncryptHashAlgorithm, keySalt, IntegrityValueBlock, hmacValuePadded, BlockSize);

        var encryptionInfo = BuildEncryptionInfo(
            keySalt,
            verifierSalt,
            spinCount,
            encryptedVerifierInput,
            encryptedVerifierHash,
            encryptedKeyValue,
            encryptedHmacKey,
            encryptedHmacValue);

        try
        {
            using var root = RootStorage.CreateInMemory(OpenMcdf.Version.V3, StorageModeFlags.Transacted);
            using (var infoStream = root.CreateStream(EncryptionInfoEntryName))
            {
                infoStream.Write(encryptionInfo, 0, encryptionInfo.Length);
            }

            using (var packageStream = root.CreateStream(EncryptedPackageEntryName))
            {
                packageStream.Write(encryptedPackageBytes, 0, encryptedPackageBytes.Length);
            }

            root.Commit();
            var baseStream = root.BaseStream;
            if (baseStream.CanSeek)
            {
                baseStream.Position = 0;
            }

            baseStream.CopyTo(output);
        }
        catch (Exception ex) when (ex is not DocxEncryptionException and not IOException)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "写入加密容器失败：" + ex.Message,
                ex);
        }
    }

    /// <summary>
    /// 验证密码并解密 Agile 加密容器，把明文 DOCX 包写入 <paramref name="plaintextOutput"/>。
    /// 失败时不会向输出写入任何明文；异常携带明确失败分类。
    /// </summary>
    public static void Decrypt(Stream encryptedPackage, Stream plaintextOutput, string password)
    {
        ArgumentNullException.ThrowIfNull(encryptedPackage);
        ArgumentNullException.ThrowIfNull(plaintextOutput);
        ArgumentNullException.ThrowIfNull(password);

        MemoryStream? buffered = null;
        try
        {
            Stream source = encryptedPackage;
            if (!encryptedPackage.CanSeek)
            {
                buffered = new MemoryStream();
                encryptedPackage.CopyTo(buffered);
                buffered.Position = 0;
                source = buffered;
            }

            DecryptCore(source, plaintextOutput, password);
        }
        finally
        {
            buffered?.Dispose();
        }
    }

    /// <summary>
    /// 校验流是否为结构完整且受支持的 OOXML 加密容器（不验证密码）。
    /// 供原子写入提交前检查使用。
    /// </summary>
    public static void ValidateContainer(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("校验加密容器需要可读取且可定位的流。", nameof(stream));
        }

        var position = stream.Position;
        try
        {
            stream.Position = 0;
            if (!HasCfbSignature(stream))
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.NotEncrypted,
                    "文件不是受支持的 OOXML 加密容器（未检测到复合文档签名）。");
            }

            stream.Position = 0;
            using var root = OpenRoot(stream);
            var infoBytes = ReadEntry(root, EncryptionInfoEntryName, 1024 * 1024, required: true)!;
            _ = AgileEncryptionDescriptor.Parse(infoBytes);
            using var packageStream = TryOpenEntry(root, EncryptedPackageEntryName);
            if (packageStream is null)
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.CorruptedContainer,
                    "加密容器缺少 EncryptedPackage 流。");
            }

            if (packageStream.Length < 8)
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.Truncated,
                    "EncryptedPackage 流长度不足，容器可能被截断。");
            }
        }
        finally
        {
            stream.Position = position;
        }
    }

    private static void DecryptCore(Stream source, Stream plaintextOutput, string password)
    {
        source.Position = 0;
        if (!source.CanSeek)
        {
            throw new ArgumentException("解密输入流需要可定位。", nameof(source));
        }

        if (!HasCfbSignature(source))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.NotEncrypted,
                "文件不是 OOXML 加密文档（未检测到复合文档签名）。");
        }

        source.Position = 0;
        using var root = OpenRoot(source);
        var infoBytes = ReadEntry(root, EncryptionInfoEntryName, 1024 * 1024, required: true)!;
        var descriptor = AgileEncryptionDescriptor.Parse(infoBytes);

        using var packageStream = TryOpenEntry(root, EncryptedPackageEntryName);
        if (packageStream is null)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "加密容器缺少 EncryptedPackage 流。");
        }

        if (packageStream.Length < 8)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.Truncated,
                "EncryptedPackage 流长度不足，容器可能已被截断。");
        }

        var blockSize = descriptor.BlockSize;
        var hashSize = descriptor.HashSize;
        var passwordHash = HashPassword(password, descriptor.HashAlgorithm, descriptor.VerifierSalt, descriptor.SpinCount);

        var verifierPadded = PadWithZeros(
            descriptor.EncryptedVerifierHashInput,
            RoundUpToBlock(descriptor.EncryptedVerifierHashInput.Length, blockSize));
        var verifierInput = DecryptPasswordBlock(
            passwordHash, descriptor.HashAlgorithm, descriptor.VerifierSalt, VerifierInputBlock, verifierPadded, blockSize, descriptor.KeyBits);
        var expectedVerifierHash = Hash(descriptor.HashAlgorithm, verifierInput);
        var storedVerifierHashPadded = PadWithZeros(
            descriptor.EncryptedVerifierHashValue,
            RoundUpToBlock(descriptor.EncryptedVerifierHashValue.Length, blockSize));
        var storedVerifierHash = DecryptPasswordBlock(
            passwordHash, descriptor.HashAlgorithm, descriptor.VerifierSalt, HashedVerifierBlock, storedVerifierHashPadded, blockSize, descriptor.KeyBits);
        var truncatedStoredHash = TakePrefix(storedVerifierHash, hashSize);
        if (!CryptographicOperations.FixedTimeEquals(expectedVerifierHash, truncatedStoredHash))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.InvalidPassword,
                "文档密码不正确，无法打开该加密文档。");
        }

        var keyValuePadded = PadWithZeros(
            descriptor.EncryptedKeyValue,
            RoundUpToBlock(descriptor.EncryptedKeyValue.Length, blockSize));
        var secretKeyFull = DecryptPasswordBlock(
            passwordHash, descriptor.HashAlgorithm, descriptor.VerifierSalt, CryptoKeyBlock, keyValuePadded, blockSize, descriptor.KeyBits);
        var secretKey = TakePrefix(secretKeyFull, descriptor.KeyBits / 8);

        var hmacKeyCipher = PadWithZeros(
            descriptor.EncryptedHmacKey,
            RoundUpToBlock(descriptor.EncryptedHmacKey.Length, blockSize));
        var hmacKeyPlain = DecryptSecretBlock(
            secretKey, descriptor.HashAlgorithm, descriptor.KeyDataSalt, IntegrityKeyBlock, hmacKeyCipher, blockSize);
        var hmacKey = TakePrefix(hmacKeyPlain, hashSize);
        var hmacValueCipher = PadWithZeros(
            descriptor.EncryptedHmacValue,
            RoundUpToBlock(descriptor.EncryptedHmacValue.Length, blockSize));
        var hmacValuePlain = DecryptSecretBlock(
            secretKey, descriptor.HashAlgorithm, descriptor.KeyDataSalt, IntegrityValueBlock, hmacValueCipher, blockSize);
        var expectedHmac = TakePrefix(hmacValuePlain, hashSize);

        // 先对整条 EncryptedPackage 流（含 StreamSize）验证 HMAC，再解密任何数据。
        packageStream.Position = 0;
        var computedHmac = ComputeHmac(descriptor.HashAlgorithm, hmacKey, packageStream);
        if (!CryptographicOperations.FixedTimeEquals(computedHmac, expectedHmac))
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.IntegrityFailed,
                "加密文档完整性校验失败：文件可能已被篡改或损坏。");
        }

        packageStream.Position = 0;
        Span<byte> lengthBytes = stackalloc byte[8];
        ReadExactly(packageStream, lengthBytes, "EncryptedPackage 的长度字段被截断。");
        var plainLength = BinaryPrimitives.ReadUInt64LittleEndian(lengthBytes);
        if (plainLength > int.MaxValue || plainLength > (ulong)MaximumPlainLength)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                $"加密包的明文长度 {plainLength} 超出支持范围。");
        }

        var totalPlainLength = (long)plainLength;
        var nonLastSegments = totalPlainLength == 0 ? 0 : (totalPlainLength - 1) / SegmentSize;
        var nonLastBytes = nonLastSegments * SegmentSize;
        var lastPlainLength = totalPlainLength - nonLastBytes;
        var totalCipherLength = packageStream.Length - 8;
        if (totalCipherLength < nonLastBytes)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.Truncated,
                "加密数据长度不足，文件可能被截断。");
        }

        var lastCipherLength = totalCipherLength - nonLastBytes;
        if (totalPlainLength == 0)
        {
            if (lastCipherLength != 0)
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.CorruptedContainer,
                    "空加密包包含多余数据。");
            }

            return;
        }

        var minimumLastCipher = RoundUpToBlock(checked((int)lastPlainLength), blockSize);
        if (lastCipherLength < minimumLastCipher)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.Truncated,
                "最后一段加密数据不完整，文件可能被截断。");
        }

        if (lastCipherLength % blockSize != 0 || lastCipherLength > lastPlainLength + blockSize)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "最后一段加密数据的长度不符合 AES 分组规则。");
        }

        var segmentNumber = new byte[4];
        var cipherBuffer = new byte[SegmentSize + BlockSize];
        var totalSegments = nonLastSegments + 1;
        for (long index = 0; index < totalSegments; index++)
        {
            var isLast = index == nonLastSegments;
            var cipherLength = isLast ? checked((int)lastCipherLength) : SegmentSize;
            var plainCount = isLast ? checked((int)lastPlainLength) : SegmentSize;
            ReadExactly(packageStream, cipherBuffer.AsSpan(0, cipherLength), "加密数据在执行解密前被截断。");
            BinaryPrimitives.WriteUInt32LittleEndian(segmentNumber, checked((uint)index));
            var iv = GenerateIv(descriptor.HashAlgorithm, descriptor.KeyDataSalt, segmentNumber, blockSize);
            var plain = DecryptCbc(secretKey, iv, cipherBuffer.AsSpan(0, cipherLength));
            plaintextOutput.Write(plain, 0, plainCount);
        }
    }

    private static byte[] BuildEncryptionInfo(
        byte[] keySalt,
        byte[] verifierSalt,
        int spinCount,
        byte[] encryptedVerifierInput,
        byte[] encryptedVerifierHash,
        byte[] encryptedKeyValue,
        byte[] encryptedHmacKey,
        byte[] encryptedHmacValue)
    {
        XNamespace ns = AgileEncryptionDescriptor.EncryptionNamespace;
        XNamespace passwordNs = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";
        var hashSize = GetHashLength(EncryptHashAlgorithm);
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(
                ns + "encryption",
                new XAttribute(XNamespace.Xmlns + "p", passwordNs.NamespaceName),
                new XElement(
                    ns + "keyData",
                    new XAttribute("saltSize", SaltSize),
                    new XAttribute("blockSize", BlockSize),
                    new XAttribute("keyBits", KeyBits),
                    new XAttribute("hashSize", hashSize),
                    new XAttribute("cipherAlgorithm", "AES"),
                    new XAttribute("cipherChaining", "ChainingModeCBC"),
                    new XAttribute("hashAlgorithm", EncryptHashAlgorithm.Name!),
                    new XAttribute("saltValue", Convert.ToBase64String(keySalt))),
                new XElement(
                    ns + "dataIntegrity",
                    new XAttribute("encryptedHmacKey", Convert.ToBase64String(encryptedHmacKey)),
                    new XAttribute("encryptedHmacValue", Convert.ToBase64String(encryptedHmacValue))),
                new XElement(
                    ns + "keyEncryptors",
                    new XElement(
                        ns + "keyEncryptor",
                        new XAttribute("uri", AgileEncryptionDescriptor.PasswordKeyEncryptorUri),
                        new XElement(
                            passwordNs + "encryptedKey",
                            new XAttribute("spinCount", spinCount),
                            new XAttribute("saltSize", SaltSize),
                            new XAttribute("blockSize", BlockSize),
                            new XAttribute("keyBits", KeyBits),
                            new XAttribute("hashSize", hashSize),
                            new XAttribute("cipherAlgorithm", "AES"),
                            new XAttribute("cipherChaining", "ChainingModeCBC"),
                            new XAttribute("hashAlgorithm", EncryptHashAlgorithm.Name!),
                            new XAttribute("saltValue", Convert.ToBase64String(verifierSalt)),
                            new XAttribute("encryptedVerifierHashInput", Convert.ToBase64String(encryptedVerifierInput)),
                            new XAttribute("encryptedVerifierHashValue", Convert.ToBase64String(encryptedVerifierHash)),
                            new XAttribute("encryptedKeyValue", Convert.ToBase64String(encryptedKeyValue)))))));

        using var xml = new MemoryStream();
        using (var writer = XmlWriter.Create(xml, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            CloseOutput = false
        }))
        {
            document.Save(writer);
        }

        var xmlBytes = xml.ToArray();
        var result = new byte[8 + xmlBytes.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(0, 2), (ushort)AgileVersionMajor);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2, 2), (ushort)AgileVersionMinor);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), AgileFlags);
        Buffer.BlockCopy(xmlBytes, 0, result, 8, xmlBytes.Length);
        return result;
    }

    private static bool HasCfbSignature(Stream stream)
    {
        Span<byte> header = stackalloc byte[CfbSignature.Length];
        var read = stream.Read(header);
        if (read == 0)
        {
            return false;
        }

        if (read < header.Length)
        {
            // 前缀匹配但长度不足：视为被截断的复合文档，而不是普通 ZIP。
            if (header[..read].SequenceEqual(CfbSignature.AsSpan(0, read)))
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.Truncated,
                    "加密容器头部不完整，文件可能被截断。");
            }

            return false;
        }

        return header.SequenceEqual(CfbSignature);
    }

    private static RootStorage OpenRoot(Stream stream)
    {
        try
        {
            return RootStorage.Open(stream, StorageModeFlags.LeaveOpen);
        }
        catch (Exception ex)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                "无法读取复合文档容器，文件可能已损坏：" + ex.Message,
                ex);
        }
    }

    private static CfbStream? TryOpenEntry(RootStorage root, string name)
    {
        try
        {
            return root.TryOpenStream(name, out var stream) ? stream : null;
        }
        catch (Exception ex)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                $"无法读取加密容器中的 {name} 流：" + ex.Message,
                ex);
        }
    }

    private static byte[]? ReadEntry(RootStorage root, string name, int maximumLength, bool required)
    {
        using var stream = TryOpenEntry(root, name);
        if (stream is null)
        {
            if (required)
            {
                throw new DocxEncryptionException(
                    DocxEncryptionError.CorruptedContainer,
                    $"加密容器缺少 {name} 流，不是有效的 OOXML 加密文档。");
            }

            return null;
        }

        if (stream.Length > maximumLength)
        {
            throw new DocxEncryptionException(
                DocxEncryptionError.CorruptedContainer,
                $"加密容器中的 {name} 流超过允许大小。");
        }

        using var buffer = new MemoryStream(checked((int)stream.Length));
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        if (stream.CanSeek && stream.Position != 0)
        {
            stream.Position = 0;
        }

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer, string truncatedMessage)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0)
            {
                throw new DocxEncryptionException(DocxEncryptionError.Truncated, truncatedMessage);
            }

            total += read;
        }
    }

    /// <summary>
    /// MS-OFFCRYPTO 2.3.4.11 密码派生：H0 = H(salt || UTF16LE(password))，
    /// 随后 Hi = H(LE32(i) || H(i-1))，i 从 0 迭代到 spinCount - 1。
    /// </summary>
    internal static byte[] HashPassword(string password, HashAlgorithmName algorithm, byte[] salt, int spinCount)
    {
        var hashLength = GetHashLength(algorithm);
        var current = new byte[hashLength];
        var next = new byte[hashLength];
        var passwordBytes = Encoding.Unicode.GetBytes(password);
        var counter = new byte[4];
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(salt);
        hash.AppendData(passwordBytes);
        hash.TryGetHashAndReset(current, out _);
        for (var i = 0; i < spinCount; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(counter, unchecked((uint)i));
            hash.AppendData(counter);
            hash.AppendData(current);
            hash.TryGetHashAndReset(next, out _);
            (current, next) = (next, current);
        }

        return current;
    }

    /// <summary>MS-OFFCRYPTO 2.3.4.11：H_final = H(passwordHash || blockKey)，按 keySize 截断或补 0x36。</summary>
    internal static byte[] DeriveKey(byte[] passwordHash, HashAlgorithmName algorithm, byte[] blockKey, int keyBytes)
    {
        var hashLength = GetHashLength(algorithm);
        Span<byte> digest = stackalloc byte[hashLength];
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(passwordHash);
        hash.AppendData(blockKey);
        hash.TryGetHashAndReset(digest, out _);
        return PadWith36(digest, keyBytes);
    }

    /// <summary>MS-OFFCRYPTO 2.3.4.12：提供 blockKey 时 IV = H(salt || blockKey)，否则 IV = salt。</summary>
    internal static byte[] GenerateIv(HashAlgorithmName algorithm, byte[] salt, byte[]? blockKey, int blockLength)
    {
        if (blockKey is null)
        {
            return PadWith36(salt, blockLength);
        }

        var hashLength = GetHashLength(algorithm);
        Span<byte> digest = stackalloc byte[hashLength];
        using var hash = IncrementalHash.CreateHash(algorithm);
        hash.AppendData(salt);
        hash.AppendData(blockKey);
        hash.TryGetHashAndReset(digest, out _);
        return PadWith36(digest, blockLength);
    }

    private static byte[] EncryptPasswordBlock(
        byte[] passwordHash,
        HashAlgorithmName algorithm,
        byte[] salt,
        byte[] blockKey,
        byte[] plaintext,
        int blockLength,
        int keyBits)
    {
        var key = DeriveKey(passwordHash, algorithm, blockKey, keyBits / 8);
        var iv = GenerateIv(algorithm, salt, blockKey: null, blockLength);
        var padded = PadWithZeros(plaintext, RoundUpToBlock(plaintext.Length, blockLength));
        return EncryptCbc(key, iv, padded);
    }

    private static byte[] DecryptPasswordBlock(
        byte[] passwordHash,
        HashAlgorithmName algorithm,
        byte[] salt,
        byte[] blockKey,
        byte[] cipher,
        int blockLength,
        int keyBits)
    {
        var key = DeriveKey(passwordHash, algorithm, blockKey, keyBits / 8);
        var iv = GenerateIv(algorithm, salt, blockKey: null, blockLength);
        return DecryptCbc(key, iv, cipher);
    }

    private static byte[] EncryptSecretBlock(
        byte[] secretKey,
        HashAlgorithmName algorithm,
        byte[] keySalt,
        byte[] blockKey,
        byte[] plaintext,
        int blockLength)
    {
        var iv = GenerateIv(algorithm, keySalt, blockKey, blockLength);
        return EncryptCbc(secretKey, iv, plaintext);
    }

    private static byte[] DecryptSecretBlock(
        byte[] secretKey,
        HashAlgorithmName algorithm,
        byte[] keySalt,
        byte[] blockKey,
        byte[] cipher,
        int blockLength)
    {
        var iv = GenerateIv(algorithm, keySalt, blockKey, blockLength);
        return DecryptCbc(secretKey, iv, cipher);
    }

    internal static byte[] EncryptCbc(byte[] key, byte[] iv, ReadOnlySpan<byte> plaintext)
    {
        using var aes = CreateAes(key, iv);
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(plaintext.ToArray(), 0, plaintext.Length);
    }

    internal static byte[] DecryptCbc(byte[] key, byte[] iv, ReadOnlySpan<byte> cipher)
    {
        using var aes = CreateAes(key, iv);
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipher.ToArray(), 0, cipher.Length);
    }

    private static Aes CreateAes(byte[] key, byte[] iv)
    {
        var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        aes.IV = iv;
        return aes;
    }

    private static byte[] AddPkcs7Padding(ReadOnlySpan<byte> data, int blockLength)
    {
        var pad = blockLength - data.Length % blockLength;
        var result = new byte[data.Length + pad];
        data.CopyTo(result);
        result.AsSpan(data.Length).Fill((byte)pad);
        return result;
    }

    private static byte[] PadWithZeros(byte[] data, int size)
    {
        if (data.Length == size)
        {
            return data;
        }

        var result = new byte[size];
        Buffer.BlockCopy(data, 0, result, 0, Math.Min(size, data.Length));
        return result;
    }

    private static byte[] PadWith36(ReadOnlySpan<byte> data, int size)
    {
        if (data.Length == size)
        {
            return data.ToArray();
        }

        var result = new byte[size];
        result.AsSpan().Fill(0x36);
        data[..Math.Min(size, data.Length)].CopyTo(result);
        return result;
    }

    private static byte[] TakePrefix(byte[] data, int length)
    {
        if (data.Length == length)
        {
            return data;
        }

        var result = new byte[length];
        Buffer.BlockCopy(data, 0, result, 0, Math.Min(length, data.Length));
        return result;
    }

    private static byte[] Hash(HashAlgorithmName algorithm, ReadOnlySpan<byte> data)
    {
        return algorithm.Name switch
        {
            "SHA256" => SHA256.HashData(data),
            "SHA384" => SHA384.HashData(data),
            "SHA512" => SHA512.HashData(data),
            _ => throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的哈希算法 {algorithm.Name}。")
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

    private static int RoundUpToBlock(int length, int blockLength)
    {
        var remainder = length % blockLength;
        return remainder == 0 ? length : length + blockLength - remainder;
    }

    private static void WriteUInt64LittleEndian(Stream stream, ulong value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        stream.Write(bytes);
    }

    private static byte[] ComputeHmac(HashAlgorithmName algorithm, byte[] key, ReadOnlySpan<byte> data)
    {
        return algorithm.Name switch
        {
            "SHA256" => HMACSHA256.HashData(key, data),
            "SHA384" => HMACSHA384.HashData(key, data),
            "SHA512" => HMACSHA512.HashData(key, data),
            _ => throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的 HMAC 哈希算法 {algorithm.Name}。")
        };
    }

    private static byte[] ComputeHmac(HashAlgorithmName algorithm, byte[] key, Stream stream)
    {
        using HMAC hmac = algorithm.Name switch
        {
            "SHA256" => new HMACSHA256(key),
            "SHA384" => new HMACSHA384(key),
            "SHA512" => new HMACSHA512(key),
            _ => throw new DocxEncryptionException(
                DocxEncryptionError.UnsupportedAlgorithm,
                $"不支持的 HMAC 哈希算法 {algorithm.Name}。")
        };
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hmac.TransformBlock(buffer, 0, read, null, 0);
        }

        hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return hmac.Hash ?? Array.Empty<byte>();
    }
}
