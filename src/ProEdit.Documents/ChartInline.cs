namespace ProEdit.Documents;

public sealed class ChartInline : Inline
{
    public Guid Id { get; } = Guid.NewGuid();
    public float Width { get; set; }
    public float Height { get; set; }
    public ChartModel? Model { get; }
    public byte[]? PartData { get; }
    public string? Name { get; set; }

    /// <summary>替代文本（DOCX 中对应 wp:docPr@descr），用于无障碍朗读。</summary>
    public string? AlternativeText { get; set; }

    /// <summary>图表部件引用的原始关联资源，随文档克隆与导出保留。</summary>
    public List<ChartRelatedPart> RelatedParts { get; } = new();

    /// <summary>
    /// 当前只读保留版本中，仅柱形、折线、饼图允许进入后续内容编辑；
    /// 未知或其他图表类型只做静态预览与原始部件保留，不使用模型重写。
    /// </summary>
    public bool CanEditContent => Model is not null
        && Model.Type is ChartType.Bar or ChartType.Line or ChartType.Pie;

    public ChartInline(float width, float height, ChartModel? model, byte[]? partData)
    {
        Width = width;
        Height = height;
        Model = model;
        PartData = partData;
    }
}
