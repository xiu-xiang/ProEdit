using System.IO;
using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 经真实 XAML、输入法客户端请求及 Headless 文本提交验证文件标题和中文输入流程。
public sealed class DocumentTitleAndInputMethodTests
{
    [AvaloniaFact]
    public void ChineseCompositionWorksInsideTableWithoutChangingOtherCells()
    {
        using var fixture = new Fixture();
        var first = new TableCell(new[] { new ParagraphBlock("原单元格") });
        var neighbour = new TableCell(new[] { new ParagraphBlock("旁边保持") });
        var table = new TableBlock(new[] { new TableRow(new[] { first, neighbour }) });
        var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(table);
        var host = fixture.Editor.DocumentHost;
        host.LoadDocument(document);
        host.EditorSession.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 4)));
        var client = fixture.Client();
        client.SetPreeditText("zhongwen", 5);
        Assert.True(client.CursorRectangle.Width > 0);
        Assert.Equal("原单元格", DocumentEditHelpers.GetParagraphText(first.Paragraphs[0]));
        fixture.Window.KeyTextInput("中文内容");
        Assert.Equal("中文内容", DocumentEditHelpers.GetParagraphText(first.Paragraphs[0]));
        Assert.Equal("旁边保持", DocumentEditHelpers.GetParagraphText(neighbour.Paragraphs[0]));
        Assert.True(TextInputOptions.GetMultiline(fixture.Editor));
    }

    [AvaloniaFact]
    public async Task TitleTracksSuccessfulOpenAndSaveAsButPreservesNameOnCancelFailureAndExport()
    {
        var platform = new Platform();
        var model = new SampleEditorViewModel(platform);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var title = window.FindControl<TextBlock>("DocumentTitle")!;
            Assert.Contains("未命名文档", title.Text);
            await model.ImportCommand.Execute(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("储量报告.docx", model.DocumentName);
            Assert.Equal("编辑文档 · 储量报告.docx", title.Text);
            platform.Cancel = true;
            await model.ImportCommand.Execute();
            Assert.Equal("储量报告.docx", model.DocumentName);
            platform.Cancel = false; platform.Fail = true;
            await model.ImportCommand.Execute();
            Assert.Equal("储量报告.docx", model.DocumentName);
            platform.Fail = false;
            await model.SaveAsCommand.Execute(); Dispatcher.UIThread.RunJobs();
            Assert.Equal("报告副本.docx", model.DocumentName);
            Assert.Contains("报告副本.docx", title.Text);
            platform.Cancel = true;
            await model.SaveAsCommand.Execute();
            Assert.Equal("报告副本.docx", model.DocumentName);
            await model.ExportCommand.Execute();
            Assert.Equal("报告副本.docx", model.DocumentName);
            model.ResetCommand.Execute().Subscribe(); Dispatcher.UIThread.RunJobs();
            Assert.Contains("未命名文档", title.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void PreeditNeverChangesDocumentAndCommitReplacesSelectionAsOneUndoStep()
    {
        using var fixture = new Fixture();
        var host = fixture.Editor.DocumentHost;
        host.SelectAll();
        var client = fixture.Client();
        Assert.True(client.SupportsPreedit);
        foreach (var text in new[] { "z", "zh", "zhong" }) client.SetPreeditText(text, text.Length);
        Assert.True(fixture.Editor.IsInputMethodComposing);
        Assert.Equal("原文", fixture.Text);
        fixture.Window.KeyTextInput("中文𠀀"); Dispatcher.UIThread.RunJobs();
        Assert.False(fixture.Editor.IsInputMethodComposing);
        Assert.Equal("中文𠀀", fixture.Text);
        Assert.Equal(4, host.EditorSession.Caret.Offset);
        fixture.Window.KeyPress(Key.Z, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.Z, "");
        Assert.Equal("原文", fixture.Text);
    }

    [AvaloniaFact]
    public void CompositionOwnsEnterBackspaceNavigationAndEscapeCancelsWithoutDeletingText()
    {
        using var fixture = new Fixture();
        var client = fixture.Client();
        var host = fixture.Editor.DocumentHost;
        host.EditorSession.MoveDocumentEnd(false);
        var selection = host.EditorSession.Selection;
        var resets = 0;
        client.ResetRequested += (_, _) => resets++;
        client.SetPreeditText("nihao", 3);
        foreach (var key in new[] { Key.Enter, Key.Back, Key.Left, Key.Right, Key.Down })
            fixture.Window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, "");
        fixture.Window.KeyPress(Key.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.Enter, "");
        Assert.Equal("原文", fixture.Text);
        Assert.Equal(selection, host.EditorSession.Selection);
        Assert.Single(host.Document.Blocks.OfType<ParagraphBlock>());
        fixture.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        Assert.False(fixture.Editor.IsInputMethodComposing);
        Assert.Equal(1, resets);
        Assert.Equal("原文", fixture.Text);
    }

    [AvaloniaFact]
    public void CandidateRectangleTracksReplacementStartZoomScrollAndPreeditCursor()
    {
        using var fixture = new Fixture();
        var host = fixture.Editor.DocumentHost;
        host.SetZoom(1.5f); host.SetScroll(8, 15);
        host.SelectAll();
        var client = fixture.Client();
        var cursorEvents = 0;
        client.CursorRectangleChanged += (_, _) => cursorEvents++;
        client.SetPreeditText("nihao", 0);
        Assert.True(host.EditorSession.TryGetCaretPoint(new TextPosition(0, 0), out var start, out var line));
        var expected = host.DocumentToScreen(start.X, start.Y);
        var first = client.CursorRectangle;
        Assert.Equal(expected.X, first.X, 2);
        Assert.Equal(expected.Y, first.Y, 2);
        Assert.Equal(host.Layout.Lines[line].LineHeight * host.Zoom, first.Height, 2);
        client.SetPreeditText("nihao", 3);
        Assert.True(client.CursorRectangle.X > first.X);
        host.SetScroll(18, 25);
        Assert.True(cursorEvents >= 3);
        Assert.Equal(first.Y - 15, client.CursorRectangle.Y, 2);
    }

    [AvaloniaFact]
    public void SurroundingTextSelectionAndReadOnlyFollowNativeInputMethodContract()
    {
        using var fixture = new Fixture();
        var client = fixture.Client();
        Assert.True(client.SupportsSurroundingText);
        Assert.Equal("原文", client.SurroundingText);
        client.Selection = new TextSelection(0, 1);
        Assert.Equal(new TextSelection(0, 1), client.Selection);
        client.SetPreeditText("zhong", 5);
        fixture.Window.KeyTextInput("中");
        Assert.Equal("中文", fixture.Text);
        client.SetPreeditText("wen", 3);
        fixture.Editor.IsReadOnly = true;
        Assert.False(fixture.Editor.IsInputMethodComposing);
        Assert.False(InputMethod.GetIsInputMethodEnabled(fixture.Editor));
        var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        fixture.Editor.RaiseEvent(request);
        Assert.Null(request.Client);
        client.SetPreeditText("ignored"); fixture.Window.KeyTextInput("不可写入");
        Assert.Equal("中文", fixture.Text);
    }

    [AvaloniaFact]
    public void MovingCaretOrLoadingAnotherDocumentCancelsStaleComposition()
    {
        using var fixture = new Fixture();
        var client = fixture.Client();
        client.SetPreeditText("zhong");
        fixture.Editor.DocumentHost.EditorSession.MoveDocumentEnd(false);
        Assert.False(fixture.Editor.IsInputMethodComposing);
        client.SetPreeditText("wen");
        fixture.Editor.DocumentHost.LoadDocument(CreateDocument("新文档"));
        Assert.False(fixture.Editor.IsInputMethodComposing);
        Assert.Equal("新文档", client.SurroundingText);
        client.SetPreeditText("xin");
        fixture.Window.Close();
        Assert.False(fixture.Editor.IsInputMethodComposing);
    }

    private static Document CreateDocument(string text)
    {
        var document = new Document(); document.Blocks.Clear(); document.Blocks.Add(new ParagraphBlock(text)); return document;
    }
    private sealed class Fixture : IDisposable
    {
        public MainWindow Window { get; }
        public ProEditDocumentEditor Editor { get; }
        public string Text => string.Join("\n", Enumerable.Range(0, Editor.DocumentHost.Document.ParagraphCount)
            .Select(index => DocumentEditHelpers.GetParagraphText(Editor.DocumentHost.Document.GetParagraph(index))));
        public Fixture()
        {
            var model = new SampleEditorViewModel(new Platform());
            Window = new MainWindow { DataContext = model };
            Window.Show();
            Editor = Window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            Editor.DocumentHost.LoadDocument(CreateDocument("原文")); model.Connect(Editor.DocumentHost);
            Editor.Focus(); Dispatcher.UIThread.RunJobs();
        }
        public TextInputMethodClient Client()
        {
            var request = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            Editor.RaiseEvent(request);
            return Assert.IsAssignableFrom<TextInputMethodClient>(request.Client);
        }
        public void Dispose() => Window.Close();
    }
    private sealed class Platform : ISamplePlatformService
    {
        public string? CurrentDocumentName { get; private set; }
        public bool Cancel { get; set; }
        public bool Fail { get; set; }
        public Task<Document?> ImportAsync()
        {
            if (Fail) throw new IOException("测试失败");
            if (Cancel) return Task.FromResult<Document?>(null);
            CurrentDocumentName = "储量报告.docx"; return Task.FromResult<Document?>(CreateDocument("报告"));
        }
        public Task<bool> SaveAsync(Document document, bool saveAs)
        {
            if (Cancel) return Task.FromResult(false);
            CurrentDocumentName = saveAs ? "报告副本.docx" : CurrentDocumentName ?? "新文档.docx";
            return Task.FromResult(true);
        }
        public Task<bool> ExportAsync(Document document) => Task.FromResult(true);
        public void ResetSaveTarget() => CurrentDocumentName = null;
        public Task<string?> ReadTextAsync() => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text) => Task.CompletedTask;
    }
}
