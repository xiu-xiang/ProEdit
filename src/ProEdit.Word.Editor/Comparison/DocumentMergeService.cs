using ProEdit.Documents;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>以同一基线为前提的三方合并服务。</summary>
public sealed class DocumentMergeService
{
    /// <summary>计算基线文档的内容指纹，供宿主展示并确认基线身份。</summary>
    public static string ComputeBaselineFingerprint(Document document)
    {
        return DocumentMergeFingerprint.Compute(document);
    }

    /// <summary>
    /// 执行三方合并。基线需提供预期指纹或人工确认；冲突按请求中的映射或回调解析，
    /// 存在未解决冲突时不生成合并文档。
    /// </summary>
    public DocumentMergeResult Merge(DocumentMergeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fingerprint = DocumentMergeFingerprint.Compute(request.Baseline);
        var diagnostics = new List<DocumentMergeDiagnostic>();
        var emptyConflicts = Array.Empty<DocumentMergeConflict>();
        var statistics = new DocumentMergeStatistics();
        var expected = request.ExpectedBaselineFingerprint;
        var hasExpected = !string.IsNullOrWhiteSpace(expected);
        if (hasExpected
            && !string.Equals(expected!.Trim(), fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.BaselineFingerprintMismatch,
                "The expected baseline fingerprint does not match the supplied baseline document."));
            return new DocumentMergeResult(null, fingerprint, emptyConflicts, diagnostics, false, statistics);
        }

        if (!hasExpected && !request.BaselineConfirmed)
        {
            diagnostics.Add(new DocumentMergeDiagnostic(
                DocumentMergeDiagnosticKind.BaselineNotConfirmed,
                "Baseline identity is not confirmed. Provide ExpectedBaselineFingerprint or set BaselineConfirmed."));
            return new DocumentMergeResult(null, fingerprint, emptyConflicts, diagnostics, false, statistics);
        }

        var session = new DocumentMergeSession(request, fingerprint, diagnostics);
        return session.Run();
    }
}
