namespace ProEdit.Word.Editor.Comparison;

/// <summary>文档比较选项，控制修订作者、时间与可记录的格式/分节差异。</summary>
public sealed class DocumentComparisonOptions
{
    /// <summary>写入比较修订的作者名。</summary>
    public string Author { get; set; } = "ProEdit Compare";

    /// <summary>写入比较修订的时间；为空时使用当前 UTC 时间。</summary>
    public DateTimeOffset? Timestamp { get; set; }

    /// <summary>是否把字符格式差异记录为格式修订。</summary>
    public bool RecordFormatChanges { get; set; } = true;

    /// <summary>是否把段落级格式差异记录为段落格式修订。</summary>
    public bool RecordParagraphFormatChanges { get; set; } = true;

    /// <summary>是否把分节属性差异记录为分节修订。</summary>
    public bool RecordSectionChanges { get; set; } = true;
}
