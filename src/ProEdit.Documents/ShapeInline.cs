namespace ProEdit.Documents;

public sealed class ShapeInline : Inline
{
    public Guid Id { get; } = Guid.NewGuid();
    public float Width { get; set; }
    public float Height { get; set; }
    public ShapeProperties Properties { get; } = new ShapeProperties();
    public ShapeTextBox? TextBox { get; set; }
    public string? Name { get; set; }

    /// <summary>替代文本（DOCX 中对应 wp:docPr@descr），用于无障碍朗读。</summary>
    public string? AlternativeText { get; set; }

    public ShapeInline(float width, float height)
    {
        Width = width;
        Height = height;
    }

    public ShapeInline(float width, float height, ShapeProperties properties, ShapeTextBox? textBox = null, string? name = null)
    {
        Width = width;
        Height = height;
        Properties = properties ?? throw new ArgumentNullException(nameof(properties));
        TextBox = textBox;
        Name = name;
    }
}
