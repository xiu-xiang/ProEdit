namespace ProEdit.Editing;

/// <summary>统一编辑器可创建和交给宿主打开的外部链接协议。</summary>
public static class EditorHyperlinkPolicy
{
    /// <summary>接受站点和邮件地址。文件路径及应用程序协议不能从文档启动。</summary>
    public static bool TryGetExternalUri(string? address, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(address)
            || address.AsSpan().IndexOfAny(" \t\r\n") >= 0
            || !Uri.TryCreate(address, UriKind.Absolute, out var candidate))
        {
            return false;
        }

        if (candidate.Scheme is "http" or "https" && !string.IsNullOrEmpty(candidate.Host)
            || candidate.Scheme == "mailto" && !string.IsNullOrWhiteSpace(candidate.AbsolutePath))
        {
            uri = candidate;
            return true;
        }

        return false;
    }
}
