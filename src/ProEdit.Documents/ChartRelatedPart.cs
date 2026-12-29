namespace ProEdit.Documents;

/// <summary>
/// 图表部件的关联资源（例如嵌入工作簿、图表样式、颜色样式或用户形状）。
/// 保留原始关系标识、关系类型、内容类型与字节，用于静态预览与无损只读保留。
/// </summary>
public sealed class ChartRelatedPart
{
    /// <summary>原始关系 ID（图表 XML 中的 r:id 引用值）。</summary>
    public string RelationshipId { get; set; } = string.Empty;

    /// <summary>OPC 关系类型。</summary>
    public string RelationshipType { get; set; } = string.Empty;

    /// <summary>内部部件的内容类型；外部关系时为 null。</summary>
    public string? ContentType { get; set; }

    /// <summary>内部部件目标扩展名（不含点），用于重建部件路径；未知时为 bin。</summary>
    public string? TargetExtension { get; set; }

    /// <summary>内部部件原始字节内容。</summary>
    public byte[]? Data { get; set; }

    /// <summary>是否为外部关系（例如链接的外部工作簿）。</summary>
    public bool IsExternal { get; set; }

    /// <summary>外部关系的目标 URI。</summary>
    public string? TargetUri { get; set; }

    /// <summary>该关联资源进一步引用的子部件（例如用户形状引用的图片）。</summary>
    public List<ChartRelatedPart> Children { get; } = new();

    /// <summary>创建当前关联资源的深拷贝，供编辑历史与文档克隆使用。</summary>
    public ChartRelatedPart Clone()
    {
        var clone = new ChartRelatedPart
        {
            RelationshipId = RelationshipId,
            RelationshipType = RelationshipType,
            ContentType = ContentType,
            TargetExtension = TargetExtension,
            Data = Data is null ? null : (byte[])Data.Clone(),
            IsExternal = IsExternal,
            TargetUri = TargetUri
        };
        foreach (var child in Children)
        {
            clone.Children.Add(child.Clone());
        }

        return clone;
    }
}
