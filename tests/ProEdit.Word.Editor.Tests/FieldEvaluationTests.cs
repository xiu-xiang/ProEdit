using System.Globalization;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F20 首批域：已知域按缓存结果求值，未知/锁定/缺失引用保留原文并给出诊断，
/// 日期与时间使用注入时钟和文档语言。
/// </summary>
public sealed class FieldEvaluationTests
{
    [Fact]
    public void UnknownField_PreservesCachedResultAndReportsUnsupported()
    {
        var paragraph = CreateField("CUSTOMTHING 1", "cached");
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options: null);

        Assert.Equal(0, result.UpdatedCount);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(FieldUpdateDiagnosticKind.UnsupportedField, diagnostic.Kind);
        Assert.Equal("CUSTOMTHING 1", diagnostic.Instruction);
        Assert.Equal(0, diagnostic.ParagraphIndex);
        Assert.Equal("cached", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void LockedField_DoesNotUpdateAndReportsLocked()
    {
        var paragraph = CreateField("PAGE", "99", isLocked: true);
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options: null);

        Assert.Equal(0, result.UpdatedCount);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(FieldUpdateDiagnosticKind.LockedField, diagnostic.Kind);
        Assert.Equal("99", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void DateField_UsesInjectedClockAndCulture()
    {
        var paragraph = CreateField("DATE \\@ \"yyyy-MM-dd'T'HH:mm\"", "old");
        var (document, layout) = CreateDocument(paragraph);
        var now = new DateTimeOffset(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);
        var options = new FieldEvaluationOptions
        {
            Now = now,
            Culture = CultureInfo.InvariantCulture
        };

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options);

        Assert.Equal(1, result.UpdatedCount);
        Assert.Empty(result.Diagnostics);
        var expected = now.LocalDateTime.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(expected, DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void DateField_UsesDocumentLanguageWhenCultureNotProvided()
    {
        var paragraph = CreateField("DATE \\@ \"MMMM\"", "old");
        var (document, layout) = CreateDocument(paragraph);
        document.DefaultTextStyle.Language = "fr-FR";
        var now = new DateTimeOffset(2026, 7, 14, 8, 0, 0, TimeSpan.Zero);

        var result = DocumentFieldUpdater.UpdateFields(
            document,
            layout,
            null,
            pageNumbersOnly: false,
            new FieldEvaluationOptions { Now = now });

        Assert.Equal(1, result.UpdatedCount);
        var expected = now.LocalDateTime.ToString("MMMM", CultureInfo.GetCultureInfo("fr-FR"));
        Assert.Equal(expected, DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void MissingReference_PreservesCachedResultAndReportsMissingReference()
    {
        var paragraph = CreateField("REF MissingTarget", "old");
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options: null);

        Assert.Equal(0, result.UpdatedCount);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(FieldUpdateDiagnosticKind.MissingReference, diagnostic.Kind);
        Assert.Equal("old", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void HyperlinkField_AppliesUriAndKeepsDisplayText()
    {
        var paragraph = CreateField("HYPERLINK \"https://example.com\"", "site");
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options: null);

        Assert.Equal(1, result.UpdatedCount);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("site", DocumentEditHelpers.GetParagraphText(paragraph));
        var run = Assert.Single(paragraph.Inlines.OfType<RunInline>());
        Assert.Equal("https://example.com", run.Hyperlink?.Uri);
    }

    [Fact]
    public void PageAndNumPages_UpdateFromCurrentLayout()
    {
        var page = CreateField("PAGE", "9");
        var total = CreateField("NUMPAGES", "9");
        var (document, layout) = CreateDocument(page, total);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options: null);

        Assert.Equal(2, result.UpdatedCount);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("1", DocumentEditHelpers.GetParagraphText(page));
        Assert.Equal("1", DocumentEditHelpers.GetParagraphText(total));
    }

    [Fact]
    public void MergeField_ReportsUnsupportedAndPreservesResult()
    {
        var paragraph = CreateField("MERGEFIELD Name", "Alice");
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: false, options: null);

        Assert.Equal(0, result.UpdatedCount);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(FieldUpdateDiagnosticKind.UnsupportedField, diagnostic.Kind);
        Assert.Equal("Alice", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void PageNumbersOnly_SkipsOtherFieldsWithoutDiagnostics()
    {
        var paragraph = CreateField("DATE \\@ \"yyyy\"", "old");
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFields(document, layout, null, pageNumbersOnly: true, options: null);

        Assert.Equal(0, result.UpdatedCount);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("old", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    [Fact]
    public void UpdateFieldAtPosition_ReturnsLockedDiagnostic()
    {
        var paragraph = CreateField("PAGE", "99", isLocked: true);
        var (document, layout) = CreateDocument(paragraph);

        var result = DocumentFieldUpdater.UpdateFieldAtPosition(
            document,
            layout,
            new TextPosition(0, 1),
            pageNumbersOnly: false,
            options: null);

        Assert.Equal(0, result.UpdatedCount);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(FieldUpdateDiagnosticKind.LockedField, diagnostic.Kind);
        Assert.Equal("99", DocumentEditHelpers.GetParagraphText(paragraph));
    }

    private static ParagraphBlock CreateField(string instruction, string cachedResult, bool isLocked = false)
    {
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new FieldStartInline(instruction)
        {
            Definition = FieldInstructionParser.Parse(instruction),
            IsLocked = isLocked
        });
        paragraph.Inlines.Add(new RunInline(cachedResult));
        paragraph.Inlines.Add(new FieldEndInline());
        return paragraph;
    }

    private static (Document Document, DocumentLayout Layout) CreateDocument(params ParagraphBlock[] paragraphs)
    {
        var document = new Document();
        document.Blocks.Clear();
        foreach (var paragraph in paragraphs)
        {
            document.Blocks.Add(paragraph);
        }

        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        return (document, editor.Layout);
    }
}
