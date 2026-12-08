using ProEdit.Documents;

namespace ProEdit.Editing;

/// <summary>命中正文脚注或尾注引用时返回的注释目标和引用位置。</summary>
public readonly record struct NoteReferenceHit(bool IsFootnote, int Id, TextPosition Position);
