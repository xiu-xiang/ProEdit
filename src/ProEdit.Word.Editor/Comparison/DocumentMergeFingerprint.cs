using System.Security.Cryptography;
using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Comparison;

/// <summary>计算基线文档的内容指纹，用于合并前的基线身份确认。</summary>
internal static class DocumentMergeFingerprint
{
    public static string Compute(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var builder = new StringBuilder();
        builder.Append("S").Append(document.Sections.Count).Append('\n');
        for (var i = 0; i < document.Sections.Count; i++)
        {
            AppendSectionProperties(builder, document.GetSection(i).Properties);
        }

        AppendBlocks(builder, document.Blocks);
        AppendStory(builder, "H", document.Header.Blocks);
        AppendStory(builder, "F", document.Footer.Blocks);
        AppendStory(builder, "FH", document.FirstHeader.Blocks);
        AppendStory(builder, "FF", document.FirstFooter.Blocks);
        AppendStory(builder, "EH", document.EvenHeader.Blocks);
        AppendStory(builder, "EF", document.EvenFooter.Blocks);
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static void AppendStory(StringBuilder builder, string tag, IReadOnlyList<Block> blocks)
    {
        builder.Append(tag).Append('|');
        AppendBlocks(builder, blocks);
    }

    private static void AppendSectionProperties(StringBuilder builder, SectionProperties properties)
    {
        builder.Append("SP|")
            .Append(properties.PageWidth).Append('|')
            .Append(properties.PageHeight).Append('|')
            .Append(properties.Orientation).Append('|')
            .Append(properties.MarginLeft).Append('|')
            .Append(properties.MarginTop).Append('|')
            .Append(properties.MarginRight).Append('|')
            .Append(properties.MarginBottom).Append('|')
            .Append(properties.ColumnCount).Append('|')
            .Append(properties.ColumnGap).Append('|')
            .Append(properties.PageBackgroundColor).Append('|')
            .Append(properties.ColumnWidths.Count).Append('\n');
        foreach (var width in properties.ColumnWidths)
        {
            builder.Append(width).Append(',');
        }

        builder.Append('\n');
    }

    private static void AppendBlocks(StringBuilder builder, IReadOnlyList<Block> blocks)
    {
        builder.Append("B").Append(blocks.Count).Append('\n');
        foreach (var block in blocks)
        {
            AppendBlock(builder, block);
        }
    }

    private static void AppendBlock(StringBuilder builder, Block block)
    {
        switch (block)
        {
            case ParagraphBlock paragraph:
                builder.Append("P|").Append(paragraph.StyleId).Append('|')
                    .Append(DocumentEditHelpers.GetParagraphText(paragraph)).Append('|')
                    .Append(paragraph.Properties.Alignment).Append('|')
                    .Append(paragraph.Properties.IndentLeft).Append('|')
                    .Append(paragraph.ListInfo?.Kind).Append('|')
                    .Append(paragraph.ListInfo?.Level).Append('|')
                    .Append(paragraph.ListInfo?.ListId).Append('|')
                    .Append(paragraph.Inlines.Count).Append('\n');
                foreach (var inline in paragraph.Inlines)
                {
                    AppendInline(builder, inline);
                }

                break;
            case TableBlock table:
                builder.Append("T|").Append(table.StyleId).Append('|')
                    .Append(table.Rows.Count).Append('|')
                    .Append(table.Properties.Width).Append('|')
                    .Append(table.Properties.Alignment).Append('\n');
                foreach (var row in table.Rows)
                {
                    builder.Append("R").Append(row.Cells.Count).Append('|')
                        .Append(row.Properties.Height).Append('\n');
                    foreach (var cell in row.Cells)
                    {
                        builder.Append("C").Append(cell.ColumnSpan).Append('|')
                            .Append(cell.VerticalMerge).Append('|')
                            .Append(cell.Properties.ShadingColor).Append('\n');
                        AppendBlocks(builder, cell.Blocks);
                    }
                }

                break;
            case SectionBreakBlock sectionBreak:
                builder.Append("SB|").Append(sectionBreak.BreakType).Append('|')
                    .Append(sectionBreak.SectionIndex).Append('\n');
                break;
            case PageBreakBlock:
                builder.Append("PB\n");
                break;
            case ColumnBreakBlock:
                builder.Append("CB\n");
                break;
            default:
                builder.Append("X|").Append(block.GetType().Name).Append('\n');
                break;
        }
    }

    private static void AppendInline(StringBuilder builder, Inline inline)
    {
        switch (inline)
        {
            case RunInline run:
                builder.Append("R|").Append(run.StyleId).Append('|')
                    .Append(run.Text.GetText()).Append('|');
                AppendTextStyle(builder, run.Style);
                builder.Append('|')
                    .Append(run.Hyperlink?.Uri).Append('|')
                    .Append(run.Hyperlink?.Anchor).Append('\n');
                break;
            case ImageInline image:
                builder.Append("I|").Append(image.ContentType).Append('|')
                    .Append(image.Width).Append('|').Append(image.Height).Append('|')
                    .Append(Convert.ToHexString(SHA256.HashData(image.Data))).Append('\n');
                break;
            default:
                builder.Append("O|").Append(inline.GetType().Name).Append('\n');
                break;
        }
    }

    private static void AppendTextStyle(StringBuilder builder, TextStyleProperties? style)
    {
        if (style is null)
        {
            builder.Append('-');
            return;
        }

        builder.Append(style.FontFamily).Append(',')
            .Append(style.FontSize).Append(',')
            .Append(style.FontWeight).Append(',')
            .Append(style.FontStyle).Append(',')
            .Append(style.Color).Append(',')
            .Append(style.Underline).Append(',')
            .Append(style.UnderlineStyle).Append(',')
            .Append(style.Strikethrough).Append(',')
            .Append(style.HighlightColor).Append(',')
            .Append(style.Caps).Append(',')
            .Append(style.SmallCaps);
    }
}
