using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// F06 收尾：列表继续/重新开始编号的命令与 UI 状态，以及样式链解析结果
/// 在字体/段落对话框预览中的呈现。
/// </summary>
public sealed class WordStyleChainPreviewTests
{
    [AvaloniaFact]
    public void FontDialogPreview_ShowsResolvedHeadingStyleChain()
    {
        var (window, view) = CreateView(CreateHeadingDocument());
        try
        {
            Assert.True(view.TryGetService<IFormattingState>(out var formattingState));
            var snapshot = formattingState!.GetSnapshot();
            Assert.True(snapshot.FontSize.HasValue);
            Assert.True(snapshot.Bold.HasValue);
            Assert.True(snapshot.Italic.HasValue);

            var dialog = new FontDialog(
                new[] { "Calibri" },
                new FontDialogState(
                    snapshot.FontFamily.HasValue ? snapshot.FontFamily.Value : "Calibri",
                    snapshot.FontSize.Value,
                    snapshot.Bold.Value ? DocFontWeight.Bold : DocFontWeight.Normal,
                    snapshot.Italic.Value ? DocFontStyle.Italic : DocFontStyle.Normal,
                    DocUnderlineStyle.None,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null));

            var preview = dialog.FindControl<TextBlock>("PreviewText");
            Assert.NotNull(preview);
            Assert.InRange(preview!.FontSize, snapshot.FontSize.Value - 0.1f, snapshot.FontSize.Value + 0.1f);
            Assert.Equal(FontWeight.Bold, preview.FontWeight);
            Assert.Equal(FontStyle.Italic, preview.FontStyle);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ParagraphDialogPreview_ShowsResolvedStyleIndentAndSpacing()
    {
        var (window, view) = CreateView(CreateHeadingDocument());
        try
        {
            Assert.True(view.TryGetService<IParagraphService>(out var paragraphService));
            var snapshot = paragraphService!.GetSnapshot();
            Assert.True(snapshot.IndentLeft.HasValue);
            Assert.True(snapshot.SpacingBefore.HasValue);

            var dialog = new ParagraphDialog(new ParagraphDialogState(
                snapshot.Alignment.HasValue ? snapshot.Alignment.Value : ParagraphAlignment.Left,
                null,
                DipsToPoints(snapshot.IndentLeft.Value),
                null,
                ParagraphSpecialIndentKind.None,
                0f,
                DipsToPoints(snapshot.SpacingBefore.Value),
                snapshot.SpacingAfter.HasValue ? DipsToPoints(snapshot.SpacingAfter.Value) : 0f,
                LineSpacingOptionKind.Single,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null));

            var previewBorder = dialog.FindControl<Border>("PreviewBorder");
            var spacingBefore = dialog.FindControl<Border>("PreviewSpacingBefore");
            Assert.NotNull(previewBorder);
            Assert.NotNull(spacingBefore);
            Assert.InRange(previewBorder!.Padding.Left, snapshot.IndentLeft.Value - 0.5f, snapshot.IndentLeft.Value + 0.5f);
            Assert.InRange(spacingBefore!.Height, snapshot.SpacingBefore.Value - 0.5f, snapshot.SpacingBefore.Value + 0.5f);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ContinueAndRestartNumbering_RewireListInstancesAndExposeCommandState()
    {
        var (window, view) = CreateView(CreateEmptyDocument());
        try
        {
            window.KeyTextInput("第一");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyTextInput("第二");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyTextInput("第三");
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            window.KeyPress(Key.A, PrimaryModifier, PhysicalKey.A, "");
            Dispatcher.UIThread.RunJobs();
            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Paragraph.ListNumbering));

            var firstListId = view.Document.GetParagraph(0).ListInfo?.ListId;
            Assert.NotNull(firstListId);
            Assert.Equal(firstListId, view.Document.GetParagraph(1).ListInfo?.ListId);
            Assert.Equal(firstListId, view.Document.GetParagraph(2).ListInfo?.ListId);

            // 仅选中第三段并重新开始编号。
            var thirdLength = DocumentEditHelpers.GetParagraphText(view.Document.GetParagraph(2)).Length;
            view.SelectRange(new TextRange(new TextPosition(2, 0), new TextPosition(2, thirdLength)));
            Dispatcher.UIThread.RunJobs();
            Assert.True(router.CanExecute(EditorHomeCommandIds.Paragraph.ListRestartNumbering));

            Assert.True(await router.ExecuteAsync(EditorHomeCommandIds.Paragraph.ListRestartNumbering, payload: 5));
            var restarted = view.Document.GetParagraph(2).ListInfo;
            Assert.NotNull(restarted);
            Assert.NotEqual(firstListId, restarted!.ListId);
            Assert.Equal(5, restarted.StartAt);

            // 继续编号把第三段接回第一段所在实例。
            Assert.True(router.CanExecute(EditorHomeCommandIds.Paragraph.ListContinueNumbering));
            Assert.True(await router.ExecuteAsync(EditorHomeCommandIds.Paragraph.ListContinueNumbering));
            var continued = view.Document.GetParagraph(2).ListInfo;
            Assert.NotNull(continued);
            Assert.Equal(firstListId, continued!.ListId);
            Assert.Null(continued.StartAt);
        }
        finally
        {
            window.Close();
        }
    }

    private static Document CreateHeadingDocument()
    {
        var document = CreateEmptyDocument();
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
        heading.ParagraphProperties.SpacingAfter = 6f;
        heading.ParagraphProperties.IndentLeft = 20f;

        document.Styles.ParagraphStyles["Normal"] = normal;
        document.Styles.ParagraphStyles["Heading1"] = heading;

        document.Blocks.Clear();
        var paragraph = new ParagraphBlock { StyleId = "Heading1" };
        paragraph.Inlines.Add(new RunInline("标题段落") { Style = new TextStyleProperties { FontStyle = DocFontStyle.Italic } });
        document.Blocks.Add(paragraph);
        return document;
    }

    private static Document CreateEmptyDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock());
        return document;
    }

    private static float DipsToPoints(float dips) => dips * 72f / 96f;

    private static RawInputModifiers PrimaryModifier =>
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static (Window Window, DocumentView View) CreateView(Document document)
    {
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        view.LoadDocument(document);
        view.Focus();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }
}
