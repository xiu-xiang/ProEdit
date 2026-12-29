using ProEdit.Documents;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>文档比较服务：基于段落/表格结构生成带修订标记的第三份文档。</summary>
public sealed class DocumentComparisonService
{
    /// <summary>
    /// 比较源文档与目标文档并生成结果文档；两个输入文档均不会被修改。
    /// </summary>
    /// <param name="source">源文档（拒绝全部修订后的语义）。</param>
    /// <param name="target">目标文档（接受全部修订后的语义）。</param>
    /// <param name="options">比较选项；为空时使用默认选项。</param>
    /// <returns>带修订标记的结果文档与诊断信息。</returns>
    public DocumentComparisonResult Compare(
        Document source,
        Document target,
        DocumentComparisonOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var session = new DocumentComparisonSession(source, target, options ?? new DocumentComparisonOptions());
        return session.Run();
    }
}
