namespace ProEdit.OpenXml.Encryption;

/// <summary>
/// OOXML 文档加解密异常。带明确错误分类与中文提示，宿主不得把所有失败统一显示为成功。
/// </summary>
public sealed class DocxEncryptionException : Exception
{
    public DocxEncryptionException(DocxEncryptionError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    /// <summary>失败分类。</summary>
    public DocxEncryptionError Error { get; }
}
