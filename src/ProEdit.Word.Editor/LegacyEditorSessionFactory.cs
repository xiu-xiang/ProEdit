using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;

namespace ProEdit.Word.Editor;

/// <summary>
/// 兼容旧宿主的会话工厂，实际创建逻辑委托给 <see cref="WordEditorSessionFactory"/>。
/// </summary>
public sealed class LegacyEditorSessionFactory : IEditorSessionFactory
{
    private readonly WordEditorSessionFactory _inner = new();

    public IEditorMutableSession Create(ITextMeasurer measurer, Document? document = null)
    {
        return _inner.Create(measurer, document);
    }
}
