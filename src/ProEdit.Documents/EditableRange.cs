namespace ProEdit.Documents;

/// <summary>
/// 可编辑范围，对应 OOXML w:permStart / w:permEnd。
/// 位置以正文段落索引与段内文本偏移记录。
/// </summary>
public sealed class EditableRange
{
    /// <summary>范围标识（w:permStart/@w:id）。</summary>
    public int Id { get; set; }

    /// <summary>允许编辑的组（w:edGrp，如 everyone、custom）。</summary>
    public string? EditorGroup { get; set; }

    /// <summary>允许编辑的具体用户（w:ed，用于 edGrp="custom"）。</summary>
    public string? Editor { get; set; }

    public int StartParagraphIndex { get; set; }

    public int StartOffset { get; set; }

    public int EndParagraphIndex { get; set; }

    public int EndOffset { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>判断给定宿主主体是否可编辑此范围；主体身份只由宿主提供。</summary>
    public bool AllowsPrincipal(string? principal)
    {
        if (!IsEnabled)
        {
            return false;
        }

        var group = EditorGroup ?? string.Empty;
        if (string.Equals(group, "everyone", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrEmpty(group) && string.IsNullOrEmpty(Editor)))
        {
            return true;
        }

        if (string.Equals(group, "custom", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(principal)
                   && string.Equals(Editor, principal, StringComparison.OrdinalIgnoreCase);
        }

        // administrators / contributors / owners 等组需要宿主组身份服务，
        // 当前仅凭用户名无法判定成员资格，保守拒绝。
        return false;
    }

    /// <summary>判断目标范围是否完整落在此可编辑范围内（跨越边界视为不允许）。</summary>
    public bool Contains(TextRange candidate)
    {
        var normalized = candidate.Normalize();
        var start = normalized.Start;
        var end = normalized.End;
        var rangeStart = new TextPosition(StartParagraphIndex, StartOffset);
        var rangeEnd = new TextPosition(EndParagraphIndex, EndOffset);
        return start >= rangeStart && end <= rangeEnd;
    }

    public EditableRange Clone() => new()
    {
        Id = Id,
        EditorGroup = EditorGroup,
        Editor = Editor,
        StartParagraphIndex = StartParagraphIndex,
        StartOffset = StartOffset,
        EndParagraphIndex = EndParagraphIndex,
        EndOffset = EndOffset,
        IsEnabled = IsEnabled
    };
}
