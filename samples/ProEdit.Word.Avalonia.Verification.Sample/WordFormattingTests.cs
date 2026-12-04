using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// F06 正式入口格式测试：经真实命令路由验证三态加粗、撤销与空选区待定属性。
/// </summary>
public sealed class WordFormattingTests
{
    [AvaloniaFact]
    public async Task BoldToggleViaRouter_AppliesToSelection_AndUndoRestores()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("abc");
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<IFormattingState>(out var state));

            view.SelectRange(new TextRange(new TextPosition(0, 0), new TextPosition(0, 3)));
            Dispatcher.UIThread.RunJobs();

            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle));
            var bold = state!.GetSnapshot().Bold;
            Assert.True(bold.HasValue);
            Assert.True(bold.Value);

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();

            var restored = state.GetSnapshot().Bold;
            Assert.False(restored.HasValue && restored.Value);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CollapsedBold_DoesNotChangeExistingText_ButAppliesToNextTyping()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("abc");
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<IFormattingState>(out var state));

            view.GoToPosition(new TextPosition(0, 3));
            Dispatcher.UIThread.RunJobs();

            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Font.BoldToggle));
            Assert.Equal("abc", GetText(view.Document));

            var pending = state!.GetSnapshot().Bold;
            Assert.True(pending.HasValue);
            Assert.True(pending.Value);

            window.KeyTextInput("d");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("abcd", GetText(view.Document));
            Assert.Equal(DocFontWeight.Bold, StyleAt(view.Document.GetParagraph(0), 3)?.FontWeight);
            Assert.NotEqual(DocFontWeight.Bold, StyleAt(view.Document.GetParagraph(0), 0)?.FontWeight);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FontDialog_Ok_AppliesSizeAndBoldThroughFormalCommand()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("abc");
            Dispatcher.UIThread.RunJobs();
            view.SelectRange(new TextRange(new TextPosition(0, 0), new TextPosition(0, 3)));
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<IFormattingState>(out var state));

            var dialog = new FontDialog(
                new[] { "Calibri" },
                new FontDialogState(
                    "Calibri",
                    32f,
                    DocFontWeight.Bold,
                    DocFontStyle.Normal,
                    DocUnderlineStyle.None,
                    null,
                    DocColor.Black,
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

            var result = await ClickOkAsync<EditorFontDialogOptions?>(window, dialog);
            Assert.NotNull(result);

            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Font.DialogApply, result));

            var snapshot = state!.GetSnapshot();
            Assert.True(snapshot.Bold.HasValue);
            Assert.True(snapshot.Bold.Value);
            Assert.True(snapshot.FontSize.HasValue);
            Assert.InRange(snapshot.FontSize.Value, 31.5f, 32.5f);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ParagraphDialog_Ok_AppliesIndentSpacingAndAlignment()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("中文段落");
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));

            var dialog = new ParagraphDialog(new ParagraphDialogState(
                ParagraphAlignment.Center,
                null,
                18f,
                null,
                ParagraphSpecialIndentKind.FirstLine,
                21f,
                9f,
                6f,
                LineSpacingOptionKind.Single,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null));

            var result = await ClickOkAsync<EditorParagraphDialogOptions?>(window, dialog);
            Assert.NotNull(result);

            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Paragraph.DialogApply, result));

            var properties = view.Document.GetParagraph(0).Properties;
            Assert.Equal(ParagraphAlignment.Center, properties.Alignment);
            Assert.InRange(properties.IndentLeft ?? 0f, 23.5f, 24.5f);
            Assert.InRange(properties.FirstLineIndent ?? 0f, 27.5f, 28.5f);
            Assert.InRange(properties.SpacingBefore ?? 0f, 11.5f, 12.5f);
            Assert.InRange(properties.SpacingAfter ?? 0f, 7.5f, 8.5f);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ListNumberingToggle_AppliesToList_AndSurvivesSaveReopen()
    {
        var (window, view) = CreateView();
        var path = Path.Combine(Path.GetTempPath(), "proedit-list-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            window.KeyTextInput("第一");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyTextInput("第二");
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));

            window.KeyPress(Key.A, PrimaryModifier, PhysicalKey.A, "");
            Dispatcher.UIThread.RunJobs();

            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Paragraph.ListNumbering));
            var first = view.Document.GetParagraph(0).ListInfo;
            var second = view.Document.GetParagraph(1).ListInfo;
            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(ListKind.Numbered, first!.Kind);
            Assert.Equal(ListKind.Numbered, second!.Kind);
            Assert.Equal(first.ListId, second.ListId);

            // 再次切换应移除编号。
            Assert.True(await router.ExecuteAsync(EditorHomeCommandIds.Paragraph.ListNumbering));
            Assert.NotEqual(ListKind.Numbered, view.Document.GetParagraph(0).ListInfo?.Kind);

            Assert.True(await router.ExecuteAsync(EditorHomeCommandIds.Paragraph.ListBullets));
            Assert.Equal(ListKind.Bullet, view.Document.GetParagraph(0).ListInfo?.Kind);

            var storage = new ProEdit.Word.Editor.Storage.FileDocumentStorage();
            await using (var session = await storage.BeginWriteAsync(
                             new ProEdit.Word.Editor.Storage.DocumentLocation(path),
                             expectedVersion: null,
                             CancellationToken.None))
            {
                new ProEdit.OpenXml.DocxExporter().Save(view.Document, session.Content);
                await session.CommitAsync(CancellationToken.None);
            }

            var imported = new ProEdit.OpenXml.DocxImporter().Load(path);
            Assert.Equal(ListKind.Bullet, imported.GetParagraph(0).ListInfo?.Kind);
            Assert.Equal(ListKind.Bullet, imported.GetParagraph(1).ListInfo?.Kind);
        }
        finally
        {
            window.Close();
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static async Task<TResult?> ClickOkAsync<TResult>(Window owner, Window dialog)
    {
        var resultTask = dialog.ShowDialog<TResult>(owner);
        await Dispatcher.UIThread.InvokeAsync(() => { });

        var ok = dialog.GetVisualDescendants()
            .OfType<Button>()
            .FirstOrDefault(button => string.Equals(button.Content as string, "OK", StringComparison.Ordinal));
        Assert.NotNull(ok);
        ok!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        return await resultTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static TextStyleProperties? StyleAt(ParagraphBlock paragraph, int offset)
    {
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            if (inline is RunInline run && offset >= position && offset < position + length)
            {
                return run.Style;
            }

            position += length;
        }

        return null;
    }

    private static RawInputModifiers PrimaryModifier =>
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static (Window Window, DocumentView View) CreateView()
    {
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        view.Focus();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    private static string GetText(Document document)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < document.ParagraphCount; index++)
        {
            builder.Append(DocumentEditHelpers.GetParagraphText(document.GetParagraph(index)));
        }

        return builder.ToString();
    }
}
