using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Accessibility;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F30 无障碍规则检查：缺失替代文本、标题跳级、表头缺失的定位/修复与 DOCX 往返；
/// 通过编辑器命令导航到问题，修复可通过撤销恢复。
/// </summary>
public sealed class AccessibilityRuleTests
{
    [Fact]
    public void Analyze_DetectsMissingAltTextHeadingSkipAndMissingTableHeader()
    {
        var document = CreateAccessibilityDocument();

        var report = new AccessibilityRuleService().Analyze(document);

        Assert.Equal(5, report.Issues.Count);
        Assert.Equal(3, report.Issues.Count(issue => issue.Rule == AccessibilityRuleKind.MissingAlternativeText));
        Assert.Equal(
            new[] { AccessibilityElementKind.Image, AccessibilityElementKind.Chart, AccessibilityElementKind.Shape },
            report.Issues.Where(issue => issue.Rule == AccessibilityRuleKind.MissingAlternativeText)
                .Select(issue => issue.ElementKind)
                .OrderBy(kind => kind)
                .ToArray());
        var heading = Assert.Single(report.Issues, issue => issue.Rule == AccessibilityRuleKind.HeadingLevelSkip);
        Assert.Equal(1, heading.ParagraphIndex);
        Assert.Contains("跳到 2", heading.Message);
        var table = Assert.Single(report.Issues, issue => issue.Rule == AccessibilityRuleKind.MissingTableHeader);
        Assert.Equal(0, table.TableIndex);
        Assert.Contains("标题行", table.Message);
        Assert.All(report.Issues, issue => Assert.True(issue.CanFix));
    }

    [Fact]
    public void ApplyFix_WritesAltTextAdjustsHeadingAndTableHeader_AndRoundTripsDocx()
    {
        var document = CreateAccessibilityDocument();
        var service = new AccessibilityRuleService();
        var report = service.Analyze(document);

        var altIssues = report.Issues.Where(issue => issue.Rule == AccessibilityRuleKind.MissingAlternativeText).ToList();
        var imageIssue = altIssues.Single(issue => issue.ElementKind == AccessibilityElementKind.Image);
        var chartIssue = altIssues.Single(issue => issue.ElementKind == AccessibilityElementKind.Chart);
        var shapeIssue = altIssues.Single(issue => issue.ElementKind == AccessibilityElementKind.Shape);
        Assert.True(service.ApplyFix(document, imageIssue, "产品示意图").Succeeded);
        Assert.True(service.ApplyFix(document, chartIssue, "季度销售柱状图").Succeeded);
        Assert.True(service.ApplyFix(document, shapeIssue, "流程说明形状").Succeeded);
        var headingIssue = report.Issues.Single(issue => issue.Rule == AccessibilityRuleKind.HeadingLevelSkip);
        Assert.True(service.ApplyFix(document, headingIssue).Succeeded);
        var tableIssue = report.Issues.Single(issue => issue.Rule == AccessibilityRuleKind.MissingTableHeader);
        Assert.True(service.ApplyFix(document, tableIssue).Succeeded);

        var image = document.Blocks.OfType<ParagraphBlock>()
            .SelectMany(paragraph => paragraph.Inlines)
            .OfType<ImageInline>()
            .Single();
        Assert.Equal("产品示意图", image.AlternativeText);
        var heading = document.Blocks.OfType<ParagraphBlock>().Single(paragraph => paragraph.StyleId == "Heading1");
        Assert.Equal("跳级标题", DocumentEditHelpers.GetParagraphText(heading));
        var table = Assert.Single(document.Blocks.OfType<TableBlock>());
        Assert.True(table.Rows[0].Properties.RepeatOnEachPage);
        Assert.False(service.Analyze(document).HasIssues);

        byte[] exported;
        using (var stream = new MemoryStream())
        {
            new DocxExporter().Save(document, stream);
            exported = stream.ToArray();
        }

        var imported = new DocxImporter().Load(new MemoryStream(exported));
        var importedInlines = imported.Blocks.OfType<ParagraphBlock>().SelectMany(paragraph => paragraph.Inlines).ToList();
        Assert.Equal("产品示意图", importedInlines.OfType<ImageInline>().Single().AlternativeText);
        Assert.Equal("季度销售柱状图", importedInlines.OfType<ChartInline>().Single().AlternativeText);
        Assert.Equal("流程说明形状", importedInlines.OfType<ShapeInline>().Single().AlternativeText);
        Assert.Contains(imported.Blocks.OfType<ParagraphBlock>(), paragraph => paragraph.StyleId == "Heading1");
        var importedTable = Assert.Single(imported.Blocks.OfType<TableBlock>());
        Assert.True(importedTable.Rows[0].Properties.RepeatOnEachPage);
        Assert.False(new AccessibilityRuleService().Analyze(imported).HasIssues);
    }

    [Fact]
    public async Task AccessibilityCommands_NavigateToIssueAndUndoFix()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        var image = new ImageInline(new byte[] { 1, 2, 3 }, 80f, 60f, "image/png");
        paragraph.Inlines.Add(image);
        document.Blocks.Add(paragraph);

        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var services = new EditorServices();
        var dispatcher = new EditorCommandDispatcher();
        var router = EditorHomeServiceRegistry.Register(services, dispatcher, editor);
        Assert.True(services.TryGet<AccessibilityRuleService>(out var ruleService));
        var issue = Assert.Single(ruleService.Analyze(document).Issues);

        Assert.True(await router.ExecuteAsync(EditorReviewCommandIds.Accessibility.NavigateIssue, issue));
        var navigation = editor.Selection.Normalize();
        Assert.Equal(0, navigation.Start.ParagraphIndex);
        Assert.Equal(0, navigation.Start.Offset);
        Assert.Equal(1, navigation.End.Offset);

        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Accessibility.ApplyFix,
            new AccessibilityFixRequest(issue, "可撤销的替代文本")));
        Assert.Equal("可撤销的替代文本", image.AlternativeText);

        Assert.True(services.TryGet<IUndoRedoService>(out var undo));
        Assert.True(undo.CanUndo);
        await undo.UndoAsync();
        var restoredImage = editor.Document.Blocks.OfType<ParagraphBlock>()
            .SelectMany(paragraph => paragraph.Inlines)
            .OfType<ImageInline>()
            .Single();
        Assert.Null(restoredImage.AlternativeText);
    }

    private static Document CreateAccessibilityDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("Intro"));
        document.Blocks.Add(new ParagraphBlock("跳级标题") { StyleId = "Heading2" });
        var mediaParagraph = new ParagraphBlock();
        mediaParagraph.Inlines.Add(new ImageInline(new byte[] { 1, 2, 3 }, 80f, 60f, "image/png"));
        mediaParagraph.Inlines.Add(new ChartInline(120f, 90f, new ChartModel { Type = ChartType.Bar }, null));
        mediaParagraph.Inlines.Add(new ShapeInline(60f, 40f));
        document.Blocks.Add(mediaParagraph);

        var table = new TableBlock();
        var row = new TableRow();
        var cell = new TableCell();
        cell.Blocks.Add(new ParagraphBlock("表头"));
        row.Cells.Add(cell);
        table.Rows.Add(row);
        var secondRow = new TableRow();
        var secondCell = new TableCell();
        secondCell.Blocks.Add(new ParagraphBlock("内容"));
        secondRow.Cells.Add(secondCell);
        table.Rows.Add(secondRow);
        document.Blocks.Add(table);
        return document;
    }
}
