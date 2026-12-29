namespace ProEdit.OpenXml.Signatures;

/// <summary>数字签名写入异常，携带明确失败分类与中文提示。</summary>
public sealed class DocxSignatureException : Exception
{
    public DocxSignatureException(DocxSignatureError error, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
    }

    /// <summary>失败分类。</summary>
    public DocxSignatureError Error { get; }
}
