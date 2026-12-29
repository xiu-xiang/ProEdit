using System.Security.Cryptography;
using System.Text;
using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>
/// Word 限制编辑密码凭据服务：按 MS-OFFCRYPTO / ECMA-376 传统预处理 + 迭代哈希实现，
/// 与 Word 及 Apache POI 的 w:documentProtection 哈希兼容。仅用于编辑策略，不是文件加密。
/// </summary>
public sealed class WordDocumentProtectionCredentialService : IEditProtectionCredentialService
{
    private const int MaxSpinCount = 10_000_000;
    private const int DefaultSpinCount = 100_000;
    private const int DefaultAlgorithmSid = 14;
    private const int SaltLength = 16;
    private const int MaxLegacyPasswordLength = 15;

    private static readonly int[] InitialCodeArray =
    {
        0xE1F0, 0x1D0F, 0xCC9C, 0x84C0, 0x110C, 0x0E10, 0xF1CE,
        0x313E, 0x1872, 0xE139, 0xD40F, 0x84F9, 0x280C, 0xA96A,
        0x4EC3
    };

    private static readonly int[][] EncryptionMatrix =
    {
        new[] { 0xAEFC, 0x4DD9, 0x9BB2, 0x2745, 0x4E8A, 0x9D14, 0x2A09 },
        new[] { 0x7B61, 0xF6C2, 0xFDA5, 0xEB6B, 0xC6F7, 0x9DCF, 0x2BBF },
        new[] { 0x4563, 0x8AC6, 0x05AD, 0x0B5A, 0x16B4, 0x2D68, 0x5AD0 },
        new[] { 0x0375, 0x06EA, 0x0DD4, 0x1BA8, 0x3750, 0x6EA0, 0xDD40 },
        new[] { 0xD849, 0xA0B3, 0x5147, 0xA28E, 0x553D, 0xAA7A, 0x44D5 },
        new[] { 0x6F45, 0xDE8A, 0xAD35, 0x4A4B, 0x9496, 0x390D, 0x721A },
        new[] { 0xEB23, 0xC667, 0x9CEF, 0x29FF, 0x53FE, 0xA7FC, 0x5FD9 },
        new[] { 0x47D3, 0x8FA6, 0x0F6D, 0x1EDA, 0x3DB4, 0x7B68, 0xF6D0 },
        new[] { 0xB861, 0x60E3, 0xC1C6, 0x93AD, 0x377B, 0x6EF6, 0xDDEC },
        new[] { 0x45A0, 0x8B40, 0x06A1, 0x0D42, 0x1A84, 0x3508, 0x6A10 },
        new[] { 0xAA51, 0x4483, 0x8906, 0x022D, 0x045A, 0x08B4, 0x1168 },
        new[] { 0x76B4, 0xED68, 0xCAF1, 0x85C3, 0x1BA7, 0x374E, 0x6E9C },
        new[] { 0x3730, 0x6E60, 0xDCC0, 0xA9A1, 0x4363, 0x86C6, 0x1DAD },
        new[] { 0x3331, 0x6662, 0xCCC4, 0x89A9, 0x0373, 0x06E6, 0x0DCC },
        new[] { 0x1021, 0x2042, 0x4084, 0x8108, 0x1231, 0x2462, 0x48C4 }
    };

    /// <inheritdoc />
    public bool VerifyPassword(string password, DocumentProtectionSettings protection)
    {
        ArgumentNullException.ThrowIfNull(protection);
        if (string.IsNullOrEmpty(password)
            || string.IsNullOrWhiteSpace(protection.Hash)
            || string.IsNullOrWhiteSpace(protection.Salt)
            || !protection.CryptAlgorithmSid.HasValue
            || !protection.CryptSpinCount.HasValue)
        {
            return false;
        }

        var spinCount = protection.CryptSpinCount.Value;
        if (spinCount < 0 || spinCount > MaxSpinCount)
        {
            return false;
        }

        if (!TryCreateAlgorithm(protection.CryptAlgorithmSid.Value, out var algorithm))
        {
            return false;
        }

        byte[] storedHash;
        byte[] salt;
        try
        {
            storedHash = Convert.FromBase64String(protection.Hash);
            salt = Convert.FromBase64String(protection.Salt);
        }
        catch (FormatException)
        {
            return false;
        }

        var computed = ComputeHash(password, algorithm, salt, spinCount);
        return CryptographicOperations.FixedTimeEquals(storedHash, computed);
    }

    /// <inheritdoc />
    public void ApplyPassword(string password, DocumentProtectionSettings protection)
    {
        ArgumentNullException.ThrowIfNull(protection);
        if (string.IsNullOrEmpty(password))
        {
            protection.Hash = null;
            protection.Salt = null;
            protection.CryptAlgorithmSid = null;
            protection.CryptSpinCount = null;
            protection.CryptProviderType = null;
            protection.CryptAlgorithmClass = null;
            protection.CryptAlgorithmType = null;
            return;
        }

        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var hash = ComputeHash(password, HashAlgorithmName.SHA512, salt, DefaultSpinCount);
        protection.CryptProviderType = "rsaAES";
        protection.CryptAlgorithmClass = "hash";
        protection.CryptAlgorithmType = "typeAny";
        protection.CryptAlgorithmSid = DefaultAlgorithmSid;
        protection.CryptSpinCount = DefaultSpinCount;
        protection.Salt = Convert.ToBase64String(salt);
        protection.Hash = Convert.ToBase64String(hash);
    }

    /// <summary>Word 遗留 XOR 预处理结果（大写 8 位十六进制），供标准哈希迭代使用。</summary>
    public static string ComputeLegacyHex(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var bytes = ToAnsiBytes(password, MaxLegacyPasswordLength);
        var length = bytes.Length;
        if (length == 0)
        {
            return "00000000";
        }

        var high = InitialCodeArray[length - 1];
        var row = MaxLegacyPasswordLength - length;
        foreach (var value in bytes)
        {
            var bitMask = 1;
            foreach (var matrixValue in EncryptionMatrix[row++])
            {
                if ((value & bitMask) != 0)
                {
                    high ^= matrixValue;
                }

                bitMask <<= 1;
            }
        }

        ushort low = 0;
        for (var i = length - 1; i >= 0; i--)
        {
            low = (ushort)(RotateLeft15(low) ^ bytes[i]);
        }

        low = (ushort)(RotateLeft15(low) ^ length ^ 0xCE4B);
        var highByte0 = (byte)(high & 0xFF);
        var highByte1 = (byte)((high >> 8) & 0xFF);
        var lowByte0 = (byte)(low & 0xFF);
        var lowByte1 = (byte)((low >> 8) & 0xFF);
        return string.Concat(
            lowByte0.ToString("X2"),
            lowByte1.ToString("X2"),
            highByte0.ToString("X2"),
            highByte1.ToString("X2"));
    }

    /// <summary>计算 Word documentProtection 的迭代哈希（原始字节）。</summary>
    public static byte[] ComputeHash(string password, HashAlgorithmName algorithm, byte[] salt, int spinCount)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        if (spinCount < 0 || spinCount > MaxSpinCount)
        {
            throw new ArgumentOutOfRangeException(nameof(spinCount));
        }

        var legacyHex = ComputeLegacyHex(password);
        var material = Encoding.Unicode.GetBytes(legacyHex);
        using var digest = CreateHashAlgorithm(algorithm);
        var hash = new byte[digest.HashSize / 8];
        digest.TransformBlock(salt, 0, salt.Length, null, 0);
        digest.TransformFinalBlock(material, 0, material.Length);
        Buffer.BlockCopy(digest.Hash!, 0, hash, 0, hash.Length);

        var counter = new byte[4];
        for (var i = 0; i < spinCount; i++)
        {
            counter[0] = (byte)(i & 0xFF);
            counter[1] = (byte)((i >> 8) & 0xFF);
            counter[2] = (byte)((i >> 16) & 0xFF);
            counter[3] = (byte)((i >> 24) & 0xFF);
            digest.Initialize();
            digest.TransformBlock(hash, 0, hash.Length, null, 0);
            digest.TransformFinalBlock(counter, 0, counter.Length);
            Buffer.BlockCopy(digest.Hash!, 0, hash, 0, hash.Length);
        }

        return hash;
    }

    private static bool TryCreateAlgorithm(int sid, out HashAlgorithmName algorithm)
    {
        switch (sid)
        {
            case 3: algorithm = HashAlgorithmName.MD5; return true;
            case 4: algorithm = HashAlgorithmName.SHA1; return true;
            case 12: algorithm = HashAlgorithmName.SHA256; return true;
            case 13: algorithm = HashAlgorithmName.SHA384; return true;
            case 14: algorithm = HashAlgorithmName.SHA512; return true;
            default: algorithm = default; return false;
        }
    }

    private static HashAlgorithm CreateHashAlgorithm(HashAlgorithmName algorithm)
    {
        if (algorithm == HashAlgorithmName.SHA512) return SHA512.Create();
        if (algorithm == HashAlgorithmName.SHA384) return SHA384.Create();
        if (algorithm == HashAlgorithmName.SHA256) return SHA256.Create();
        if (algorithm == HashAlgorithmName.SHA1) return SHA1.Create();
        if (algorithm == HashAlgorithmName.MD5) return MD5.Create();
        throw new NotSupportedException($"Unsupported protection hash algorithm: {algorithm.Name}");
    }

    private static ushort RotateLeft15(ushort value) => (ushort)(((value >> 14) & 1) | ((value << 1) & 0x7FFF));

    private static byte[] ToAnsiBytes(string password, int maxLength)
    {
        var count = Math.Min(password.Length, maxLength);
        var bytes = new byte[count];
        for (var i = 0; i < count; i++)
        {
            var character = password[i];
            var low = (byte)(character & 0xFF);
            var high = (byte)((character >> 8) & 0xFF);
            bytes[i] = low != 0 ? low : high;
        }

        return bytes;
    }
}
