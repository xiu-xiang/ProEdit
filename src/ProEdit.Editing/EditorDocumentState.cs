namespace ProEdit.Editing;

/// <summary>
/// 文档内容状态。内容状态标识（ContentStateId）用于判断是否回到已保存点，
/// 修订号（Revision）只递增、永不复用，两者不能混用。
/// </summary>
public interface IEditorDocumentState
{
    /// <summary>当前内容状态的稳定标识；撤销/重做回到同一状态时值相同。</summary>
    int ContentStateId { get; }

    /// <summary>内容修订号，每次状态变化递增。</summary>
    long Revision { get; }

    /// <summary>当前内容是否与最近一次保存点不同。</summary>
    bool IsDirty { get; }

    /// <summary>将当前内容状态标记为已保存。</summary>
    void MarkSaved();

    /// <summary>将已经写入文件的内容状态标为保存点。</summary>
    void MarkSaved(int contentStateId);

    /// <summary>把当前内容视为未保存（例如打开恢复副本时）。</summary>
    void MarkDirty();
}
