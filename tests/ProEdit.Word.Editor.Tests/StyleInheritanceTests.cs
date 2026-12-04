using System.IO;
using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F18 样式继承：继承环拒绝与诊断、基样式传播、同名不同 ID 与格式刷状态。
/// </summary>
public sealed class StyleInheritanceTests
{
    [Fact]
    public void SetStyleBasedOn_RejectsDirectAndIndirectCycles()
    {
        var document = CreateStyleDocument();
        // 清空预置的 B→A 继承，先验证一次合法继承再构造环。
        document.Styles.ParagraphStyles["StyleB"].BasedOnId = null;
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var styles = new EditorStyleServiceAdapter(session);

        // B 继承 A 合法。
        Assert.True(styles.SetStyleBasedOn(EditorStyleType.Paragraph, "StyleB", "StyleA"));
        Assert.Equal("StyleA", document.Styles.ParagraphStyles["StyleB"].BasedOnId);

        // A→B 会形成 A→B→A 的间接环，必须拒绝且不改动 A。
        Assert.False(styles.SetStyleBasedOn(EditorStyleType.Paragraph, "StyleA", "StyleB"));
        Assert.Null(document.Styles.ParagraphStyles["StyleA"].BasedOnId);

        // 直接自继承也必须拒绝。
        Assert.False(styles.SetStyleBasedOn(EditorStyleType.Paragraph, "StyleA", "StyleA"));
    }

    [Fact]
    public void Resolver_ReportsInheritanceCycleWithoutHanging()
    {
        var document = CreateStyleDocument();
        document.Styles.ParagraphStyles["StyleA"].BasedOnId = "StyleB";
        document.Styles.ParagraphStyles["StyleB"].BasedOnId = "StyleA";
        var paragraph = new ParagraphBlock { StyleId = "StyleA" };

        var resolver = new DocumentStyleResolver(document);
        var properties = resolver.ResolveParagraphProperties(paragraph);

        Assert.NotNull(properties);
        Assert.Contains(resolver.InheritanceIssues, issue => issue.Scope == "Paragraph");
        Assert.Contains(
            resolver.InheritanceIssues,
            issue => issue.StyleId is "StyleA" or "StyleB");
    }

    [Fact]
    public void BaseStyleChange_PropagatesToDerivedStyle()
    {
        var document = CreateStyleDocument();
        // 移除派生样式自身字号，确保观察到的是基样式传播。
        document.Styles.ParagraphStyles["StyleB"].RunProperties.FontSize = null;
        var paragraph = new ParagraphBlock { StyleId = "StyleB" };

        var first = new DocumentStyleResolver(document)
            .ResolveParagraphTextStyle(paragraph, new TextStyle());
        Assert.Equal(10f, first.FontSize);

        document.Styles.ParagraphStyles["StyleA"].RunProperties.FontSize = 22f;
        var second = new DocumentStyleResolver(document)
            .ResolveParagraphTextStyle(paragraph, new TextStyle());
        Assert.Equal(22f, second.FontSize);
    }

    [Fact]
    public void SameNameDifferentIds_ApplyUsesStableStyleId()
    {
        var document = CreateStyleDocument();
        document.Styles.ParagraphStyles["StyleB"].Name = "StyleA";
        // 段落先使用另一 ID 的样式，应用 StyleB 才会产生变更。
        document.GetParagraph(0).StyleId = "StyleA";
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var styles = new EditorStyleServiceAdapter(session);

        Assert.True(styles.ApplyParagraphStyle("StyleB"));

        var paragraph = document.GetParagraph(0);
        Assert.Equal("StyleB", paragraph.StyleId);
        var resolved = new DocumentStyleResolver(document).ResolveParagraphTextStyle(paragraph, new TextStyle());
        Assert.Equal(20f, resolved.FontSize);
        Assert.Equal(2, styles.GetParagraphStyles().Count(item => item.Name == "StyleA"));
    }

    [Fact]
    public void FormatPainter_ToggleActivatesAndCancels()
    {
        var document = CreateStyleDocument();
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var painter = new EditorFormatPainter(
            session,
            new EditorTextFormattingApplier(session),
            new EditorFormattingStateAdapter(session));

        painter.Toggle();
        Assert.True(painter.IsActive);

        painter.Toggle();
        Assert.False(painter.IsActive);
    }

    [Fact]
    public async Task ApplyParagraphStyle_IsUndoableThroughHistory()
    {
        var document = CreateStyleDocument();
        document.GetParagraph(0).StyleId = "StyleA";
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        var styles = new EditorStyleServiceAdapter(session);
        var history = new EditorCommandHistory(session);

        // 通过历史事务应用样式，撤销后段落应回到原样式。
        history.ExecuteWithHistory(
            session,
            new ParagraphStyleCommand(styles, "StyleB"),
            () => styles.ApplyParagraphStyle("StyleB"));
        Assert.Equal("StyleB", document.GetParagraph(0).StyleId);

        await history.UndoAsync();
        Assert.Equal("StyleA", document.GetParagraph(0).StyleId);
    }

    [Fact]
    public void PastingFromAnotherDocument_DoesNotOverwriteSameIdStyle()
    {
        var document = CreateStyleDocument();
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));

        var source = new Document();
        source.Blocks.Clear();
        var sourceStyleA = new ParagraphStyleDefinition("StyleA") { Name = "StyleA" };
        sourceStyleA.RunProperties.FontSize = 32f;
        var sourceStyleC = new ParagraphStyleDefinition("StyleC") { Name = "StyleC" };
        sourceStyleC.RunProperties.FontSize = 40f;
        source.Styles.ParagraphStyles["StyleA"] = sourceStyleA;
        source.Styles.ParagraphStyles["StyleC"] = sourceStyleC;
        source.Blocks.Add(new ParagraphBlock("跨文档") { StyleId = "StyleA" });

        var clipboard = new StoredClipboard(ClipboardDocumentConverter.FromDocument(source));
        var controller = new EditorClipboardController(session, clipboard);

        Assert.True(controller.Paste(ClipboardPasteMode.KeepSource));

        // 目标已存在的同名同 ID 样式不被覆盖。
        Assert.Equal(10f, document.Styles.ParagraphStyles["StyleA"].RunProperties.FontSize);
        // 目标缺失的样式正常并入。
        Assert.True(document.Styles.ParagraphStyles.ContainsKey("StyleC"));
        Assert.Equal(40f, document.Styles.ParagraphStyles["StyleC"].RunProperties.FontSize);

        var pasted = FindParagraphContaining(document, "跨文档");
        Assert.NotNull(pasted);
        Assert.Equal("StyleA", pasted!.StyleId);
        // 粘贴段落仍引用 StyleA，且按目标定义解析为目标字号。
        var resolved = new DocumentStyleResolver(document).ResolveParagraphTextStyle(pasted, new TextStyle());
        Assert.Equal(10f, resolved.FontSize);
    }

    [Fact]
    public void FormatPainter_ApplyThenDocxRoundTrip_PreservesFormatting()
    {
        var document = new Document();
        document.Blocks.Clear();
        var source = new ParagraphBlock();
        source.Inlines.Add(new RunInline("源格式", new TextStyleProperties
        {
            FontWeight = DocFontWeight.Bold,
            FontSize = 28f
        }));
        document.Blocks.Add(source);
        var target = new ParagraphBlock("目标文字");
        document.Blocks.Add(target);

        var session = new EditorController(new EditorTestTextMeasurer(), document);
        session.UpdateLayout(800, 600);
        session.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 3)));

        var painter = new EditorFormatPainter(
            session,
            new EditorTextFormattingApplier(session),
            new EditorFormattingStateAdapter(session));
        painter.Toggle();
        Assert.True(painter.IsActive);

        // 选择目标文字后格式刷应用一次并自动退出。
        session.SetSelection(new TextRange(new TextPosition(1, 0), new TextPosition(1, 4)));
        Assert.False(painter.IsActive);

        var applied = document.GetParagraph(1).Inlines.OfType<RunInline>().First();
        Assert.Equal(DocFontWeight.Bold, applied.Style?.FontWeight);
        Assert.Equal(28f, applied.Style?.FontSize);

        // 保存重开后直接格式保持一致。
        byte[] bytes;
        using (var stream = new MemoryStream())
        {
            new DocxExporter().Save(document, stream);
            bytes = stream.ToArray();
        }

        var reopened = new DocxImporter().Load(new MemoryStream(bytes));
        var reopenedRun = reopened.GetParagraph(1).Inlines.OfType<RunInline>().First();
        Assert.Equal(DocFontWeight.Bold, reopenedRun.Style?.FontWeight);
        Assert.Equal(28f, reopenedRun.Style?.FontSize);
    }

    private static ParagraphBlock? FindParagraphContaining(Document document, string text)
    {
        for (var i = 0; i < document.ParagraphCount; i++)
        {
            var paragraph = document.GetParagraph(i);
            if (DocumentEditHelpers.GetParagraphText(paragraph).Contains(text, StringComparison.Ordinal))
            {
                return paragraph;
            }
        }

        return null;
    }

    private sealed class ParagraphStyleCommand : IEditorUndoableCommand
    {
        private readonly EditorStyleServiceAdapter _styles;
        private readonly string _styleId;

        public ParagraphStyleCommand(EditorStyleServiceAdapter styles, string styleId)
        {
            _styles = styles;
            _styleId = styleId;
        }

        public bool IsUndoable => true;

        public void Execute(IEditorMutableSession session)
        {
            _styles.ApplyParagraphStyle(_styleId);
        }
    }

    private sealed class StoredClipboard : IClipboardService
    {
        private ClipboardContent _content;

        public StoredClipboard(ClipboardContent content)
        {
            _content = content;
        }

        public bool CanCopy => true;
        public bool CanCut => true;
        public bool CanPaste => _content.Kind != ClipboardContentKind.None;
        public IReadOnlyList<string> SupportedFormats => Array.Empty<string>();

        public bool TryGetText(out string text)
        {
            text = string.Empty;
            return false;
        }

        public void SetText(string text)
        {
        }

        public bool TryGetContent(out ClipboardContent content)
        {
            content = _content;
            return content.Kind != ClipboardContentKind.None;
        }

        public void SetContent(ClipboardContent content)
        {
            _content = content;
        }
    }

    private static Document CreateStyleDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Styles.DefaultParagraphStyleId = "StyleA";
        var baseStyle = new ParagraphStyleDefinition("StyleA") { Name = "StyleA" };
        baseStyle.RunProperties.FontSize = 10f;
        var derived = new ParagraphStyleDefinition("StyleB")
        {
            Name = "StyleB",
            BasedOnId = "StyleA"
        };
        derived.RunProperties.FontSize = 20f;
        document.Styles.ParagraphStyles["StyleA"] = baseStyle;
        document.Styles.ParagraphStyles["StyleB"] = derived;
        document.Blocks.Add(new ParagraphBlock { StyleId = "StyleB" });
        return document;
    }
}
