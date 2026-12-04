using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// 样式链解析测试：段落/字符样式继承与直接格式的合并结果应进入格式快照，
/// 供字体与段落对话框显示并在预览中呈现。
/// </summary>
public sealed class StyleChainSnapshotTests
{
    [Fact]
    public void ParagraphAndFormattingSnapshots_ResolveHeadingStyleChain()
    {
        var document = CreateHeadingDocument();
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        var paragraphSnapshot = new EditorParagraphServiceAdapter(session).GetSnapshot();
        Assert.True(paragraphSnapshot.SpacingBefore.HasValue);
        Assert.Equal(10f, paragraphSnapshot.SpacingBefore.Value);
        Assert.True(paragraphSnapshot.IndentLeft.HasValue);
        Assert.Equal(20f, paragraphSnapshot.IndentLeft.Value);

        var formatting = new EditorFormattingStateAdapter(session).GetSnapshot();
        Assert.True(formatting.FontSize.HasValue);
        Assert.Equal(24f, formatting.FontSize.Value);
        Assert.True(formatting.Bold.HasValue);
        Assert.True(formatting.Bold.Value);
        Assert.True(formatting.Italic.HasValue);
        Assert.True(formatting.Italic.Value);
        Assert.True(formatting.FontFamily.HasValue);
        Assert.Equal("Calibri", formatting.FontFamily.Value);
    }

    [Fact]
    public void ParagraphStyleInheritsIndentFromBasedOnStyle()
    {
        var document = CreateHeadingDocument();
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        // 从 Heading1 中移除 IndentLeft，应回退到 Normal 的缩进。
        document.Styles.ParagraphStyles["Heading1"].ParagraphProperties.IndentLeft = null;
        document.Styles.ParagraphStyles["Normal"].ParagraphProperties.IndentLeft = 32f;

        var snapshot = new EditorParagraphServiceAdapter(session).GetSnapshot();
        Assert.True(snapshot.IndentLeft.HasValue);
        Assert.Equal(32f, snapshot.IndentLeft.Value);
    }

    private static Document CreateHeadingDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Styles.DefaultParagraphStyleId = "Normal";

        var normal = new ParagraphStyleDefinition("Normal") { Name = "Normal" };
        normal.RunProperties.FontFamily = "Calibri";
        normal.RunProperties.FontSize = 14f;

        var heading = new ParagraphStyleDefinition("Heading1")
        {
            Name = "Heading 1",
            BasedOnId = "Normal"
        };
        heading.RunProperties.FontSize = 24f;
        heading.RunProperties.FontWeight = DocFontWeight.Bold;
        heading.ParagraphProperties.SpacingBefore = 10f;
        heading.ParagraphProperties.IndentLeft = 20f;

        document.Styles.ParagraphStyles["Normal"] = normal;
        document.Styles.ParagraphStyles["Heading1"] = heading;

        var paragraph = new ParagraphBlock { StyleId = "Heading1" };
        // 直接格式只覆盖斜体，其余属性来自样式链。
        paragraph.Inlines.Add(new RunInline("标题段落") { Style = new TextStyleProperties { FontStyle = DocFontStyle.Italic } });
        document.Blocks.Add(paragraph);
        return document;
    }
}
