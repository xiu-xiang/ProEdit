using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;

namespace ProEdit.Word.Editor;

/// <summary>
/// 正式 Word 编辑器的会话工厂。正文、页眉页脚、脚注等子会话统一经由该工厂创建，
/// 避免各处直接 new <see cref="EditorController"/> 造成装配路径分裂。
/// </summary>
public sealed class WordEditorSessionFactory : IEditorSessionFactory
{
    /// <summary>创建具体的编辑器会话。</summary>
    public EditorController CreateController(ITextMeasurer measurer, Document? document = null, DocumentStoryId? storyId = null)
    {
        ArgumentNullException.ThrowIfNull(measurer);
        return new EditorController(measurer, document, storyId);
    }

    /// <inheritdoc />
    public IEditorMutableSession Create(ITextMeasurer measurer, Document? document = null)
    {
        return CreateController(measurer, document);
    }
}
