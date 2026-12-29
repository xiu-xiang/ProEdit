namespace ProEdit.OpenXml.Encryption;

/// <summary>
/// Agile 加密写入选项。默认值对齐 Word 默认设置（AES-256-CBC / SHA-512 / 100000 次迭代）。
/// </summary>
public sealed class DocxEncryptionOptions
{
    public const int DefaultSpinCount = 100_000;

    /// <summary>包加密使用的迭代次数上限，避免恶意文件让宿主长时间自旋。</summary>
    public const int MaximumSpinCount = 10_000_000;

    public DocxEncryptionOptions(int spinCount = DefaultSpinCount)
    {
        if (spinCount < 0 || spinCount > MaximumSpinCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(spinCount),
                spinCount,
                $"迭代次数必须在 0 到 {MaximumSpinCount} 之间。");
        }

        SpinCount = spinCount;
    }

    /// <summary>密码哈希迭代次数。</summary>
    public int SpinCount { get; }
}
