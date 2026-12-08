using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>当前文档中一个活动故事的身份，按容器引用区分正文与各子故事。</summary>
public readonly record struct DocumentStoryId(object Container);

/// <summary>插入或替换恰好发生在锚点时，锚点应留在左边或右边。</summary>
public enum AnchorAffinity
{
    Left,
    Right
}

/// <summary>一个故事内从旧范围到新范围的坐标变换，起点保持不变。</summary>
public readonly record struct DocumentPositionMap(
    DocumentStoryId StoryId,
    TextPosition Start,
    TextPosition OldEnd,
    TextPosition NewEnd)
{
    /// <summary>映射旧坐标。其他故事的坐标原样返回。</summary>
    public TextPosition Map(DocumentStoryId storyId, TextPosition position, AnchorAffinity affinity)
    {
        if (!ReferenceEquals(storyId.Container, StoryId.Container) || position < Start)
        {
            return position;
        }

        // 插入边界与被替换的范围内部按锚点粘附方向落到新范围边缘。
        if (position.CompareTo(OldEnd) < 0 || (Start.CompareTo(OldEnd) == 0 && position.CompareTo(Start) == 0))
        {
            return affinity == AnchorAffinity.Left ? Start : NewEnd;
        }

        if (position.ParagraphIndex == OldEnd.ParagraphIndex)
        {
            return new TextPosition(NewEnd.ParagraphIndex, NewEnd.Offset + position.Offset - OldEnd.Offset);
        }

        return new TextPosition(position.ParagraphIndex + NewEnd.ParagraphIndex - OldEnd.ParagraphIndex, position.Offset);
    }
}

/// <summary>发布编辑会话中可精确表示的文本和段落变换。</summary>
public interface IEditorPositionMapSource
{
    /// <summary>本会话操作的故事。</summary>
    DocumentStoryId StoryId { get; }

    /// <summary>内容修改后按变换顺序发布。非文本结构操作可通过文档变化重新定位。</summary>
    event Action<DocumentPositionMap>? PositionsMapped;

    /// <summary>文档整体被替换或结构无法线性换算时发布，锚点需按稳定身份重新定位。</summary>
    event Action<DocumentStoryId>? PositionsInvalidated;
}

/// <summary>由编辑会话实现，供命令层在非文本结构修改后发布位置结果。</summary>
public interface IEditorPositionMapPublisher
{
    /// <summary>发布一次替换：旧范围变为起点到新终点，起点保持不变。</summary>
    void PublishPositionMap(TextPosition start, TextPosition oldEnd, TextPosition newEnd);

    /// <summary>声明原位置不能线性换算，例如撤销、重做、合并或拆分单元格。</summary>
    void InvalidatePositions();
}
