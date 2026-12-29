using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>
/// 随正文文本与段落变换迁移可编辑范围锚点，使范围在插入/删除后保持与内容对齐。
/// </summary>
public sealed class EditableRangeAnchorUpdater : IDisposable
{
    private readonly Document _document;
    private readonly IEditorPositionMapSource _source;

    public EditableRangeAnchorUpdater(Document document, IEditorPositionMapSource source)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _source.PositionsMapped += OnPositionsMapped;
    }

    private void OnPositionsMapped(DocumentPositionMap map)
    {
        if (_document.EditableRanges.Count == 0)
        {
            return;
        }

        foreach (var range in _document.EditableRanges.Values)
        {
            var start = new TextPosition(range.StartParagraphIndex, range.StartOffset);
            var end = new TextPosition(range.EndParagraphIndex, range.EndOffset);
            // 起点左粘附、终点右粘附：边界处插入的新内容纳入可编辑范围。
            var mappedStart = map.Map(_source.StoryId, start, AnchorAffinity.Left);
            var mappedEnd = map.Map(_source.StoryId, end, AnchorAffinity.Right);
            range.StartParagraphIndex = mappedStart.ParagraphIndex;
            range.StartOffset = mappedStart.Offset;
            range.EndParagraphIndex = mappedEnd.ParagraphIndex;
            range.EndOffset = mappedEnd.Offset;
        }
    }

    public void Dispose()
    {
        _source.PositionsMapped -= OnPositionsMapped;
    }
}

/// <summary>宿主未指定主体时的默认实现：使用操作系统提供的当前用户名，不采信文档内用户名。</summary>
public sealed class EnvironmentEditPrincipalProvider : IEditPrincipalProvider
{
    public string? CurrentPrincipal => Environment.UserName;
}
