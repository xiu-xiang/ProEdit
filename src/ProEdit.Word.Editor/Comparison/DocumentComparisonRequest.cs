using ProEdit.Documents;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>“比较文档”命令载荷：指定不可变的源文档与目标文档。</summary>
public sealed class DocumentComparisonRequest
{
    /// <summary>源文档（拒绝全部修订后的语义）。</summary>
    public Document Source { get; }

    /// <summary>目标文档（接受全部修订后的语义）。</summary>
    public Document Target { get; }

    /// <summary>比较选项（可选）。</summary>
    public DocumentComparisonOptions? Options { get; }

    /// <summary>创建比较请求。</summary>
    public DocumentComparisonRequest(Document source, Document target, DocumentComparisonOptions? options = null)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Options = options;
    }
}
