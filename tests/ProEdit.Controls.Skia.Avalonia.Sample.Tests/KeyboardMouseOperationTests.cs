using System.Reactive.Linq;
using System.IO;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 使用真实按键路由和可控平台服务，覆盖菜单之外的日常操作入口。
public sealed class KeyboardMouseOperationTests
{
    // 通过 Avalonia 窗口发送 Delete，验证真实键盘事件能够清空列选区。
    [AvaloniaFact]
    public void DeleteKeyClearsHeaderSelectedColumn()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var host = editor.DocumentHost;
            // 指定本机样本时走实际窗口布局及输入队列，覆盖复杂合并表格。
            var diagnosticPath = Environment.GetEnvironmentVariable("PROEDIT_DELETE_DOCUMENT");
            if (!string.IsNullOrEmpty(diagnosticPath))
            {
                using var stream = File.OpenRead(diagnosticPath);
                host.LoadDocument(new ProEdit.OpenXml.DocxImporter().Load(stream));
                Dispatcher.UIThread.RunJobs();
            }
            var table = host.Document.Blocks.OfType<TableBlock>().First();
            var layout = host.Layout.Tables.First();
            var x = layout.Bounds.Left + layout.CellSpacing + layout.ColumnWidths[0] / 2;
            var y = layout.Bounds.Top - 8 / host.Zoom;
            editor.Focus();
            host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
            host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
            Assert.NotEmpty(host.EditorSession.SelectedTableCells);
            var cells = host.EditorSession.SelectedTableCells.ToArray();
            Assert.Contains(cells, cell => cell.Paragraphs.Any(p => DocumentEditHelpers.GetParagraphText(p).Length > 0));
            var diagnosticWatch = System.Diagnostics.Stopwatch.StartNew();
            window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, "");
            System.Console.WriteLine($"窗口 Delete 返回={diagnosticWatch.ElapsedMilliseconds}ms");
            Dispatcher.UIThread.RunJobs();
            foreach (var cell in cells)
            foreach (var paragraph in cell.Paragraphs)
                Assert.Equal("", DocumentEditHelpers.GetParagraphText(paragraph));
            System.Console.WriteLine($"窗口处理完队列={diagnosticWatch.ElapsedMilliseconds}ms");
            Assert.Contains(table, host.Document.Blocks);
        }
        finally { window.Close(); }
    }
    [AvaloniaFact]
    public async Task AsynchronousPasteRestoresFocusForTheNextShortcut()
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var platform = new Platform { PendingRead = pending };
        var model = new SampleEditorViewModel(platform);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            editor.DocumentHost.SelectAll();
            editor.Focus();
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.V, primary, PhysicalKey.V, "");
            Assert.False(model.IsAvailable);
            pending.SetResult("异步粘贴");
            await model.ClipboardCommand.IsExecuting.Where(executing => !executing).FirstAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(editor.IsFocused);
            window.KeyPress(Key.A, primary, PhysicalKey.A, "");
            window.KeyPress(Key.X, primary, PhysicalKey.X, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("异步粘贴", platform.Text);
        }
        finally { window.Close(); }
    }

[AvaloniaFact]
    public void EditorShortcutsCutPasteUndoRedoAndApplyBold()
    {
        var platform = new Platform { Text = "initial" };
        var model = new SampleEditorViewModel(platform);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var host = editor.DocumentHost;
            host.SelectAll();
            host.InsertText("快捷键文本");
            editor.Focus();
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            void Press(Key key, PhysicalKey physical, RawInputModifiers extra = RawInputModifiers.None)
            {
                window.KeyPress(key, primary | extra, physical, "");
                Dispatcher.UIThread.RunJobs();
            }
            Press(Key.A, PhysicalKey.A);
            Press(Key.B, PhysicalKey.B);
            Assert.True(host.Services.GetRequired<IFormattingState>().GetSnapshot().Bold.Value);
            Press(Key.X, PhysicalKey.X);
            Assert.Equal("快捷键文本", platform.Text);
            Assert.Equal("", Texts(host)[0]);
            Press(Key.V, PhysicalKey.V);
            Assert.Equal("快捷键文本", Texts(host)[0]);
            Press(Key.Z, PhysicalKey.Z);
            Assert.Equal("", Texts(host)[0]);
            Press(Key.Z, PhysicalKey.Z, RawInputModifiers.Shift);
            Assert.Equal("快捷键文本", Texts(host)[0]);
        }
        finally { window.Close(); }
    }

[AvaloniaFact]
    public async Task WordNavigationAndDeletionKeepAnchorAndUndoAsOneStep()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("alpha beta!");
        host.EditorSession.MoveDocumentStart(false);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.Control | EditorModifiers.Shift);
        Assert.Equal(new TextPosition(0, 6), host.EditorSession.Caret);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.Control | EditorModifiers.Shift);
        Assert.Equal(new TextPosition(0, 10), host.EditorSession.Caret);
        host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.Control | EditorModifiers.Shift);
        Assert.Equal(new TextRange(new TextPosition(0, 0), new TextPosition(0, 6)), host.EditorSession.Selection);
        host.EditorSession.MoveDocumentEnd(false);
        host.HandleKey(EditorKey.Backspace, EditorKeyEventKind.Down, EditorModifiers.Control);
        Assert.Equal("alpha beta", Texts(host)[0]);
        host.HandleKey(EditorKey.Backspace, EditorKeyEventKind.Down, EditorModifiers.Control);
        Assert.Equal("alpha ", Texts(host)[0]);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal("alpha beta", Texts(host)[0]);
        host.EditorSession.MoveDocumentStart(false);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.Alt);
        Assert.Equal(new TextPosition(0, 6), host.EditorSession.Caret);
        host.HandleKey(EditorKey.Delete, EditorKeyEventKind.Down, EditorModifiers.Control);
        Assert.Equal("alpha ", Texts(host)[0]);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal("alpha beta", Texts(host)[0]);
        host.EditorSession.MoveDocumentEnd(false);
        host.EditorSession.InsertParagraphBreak();
        host.InsertText("next");
        host.EditorSession.MoveLineStart(false);
        host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.Control);
        Assert.Equal(new TextPosition(0, 10), host.EditorSession.Caret);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.Control);
        Assert.Equal(new TextPosition(1, 0), host.EditorSession.Caret);
    }

[AvaloniaFact]
    public void FileShortcutsWorkWhenToolbarTextBoxHasFocus()
    {
        var platform = new Platform();
        var model = new SampleEditorViewModel(platform) { IsRibbonExpanded = true };
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var textBox = window.GetVisualDescendants().OfType<TextBox>().First(box => box.IsEffectivelyVisible);
            textBox.Focus();
            var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.S, primary, PhysicalKey.S, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { false }, platform.Saves);
            Assert.True(textBox.IsFocused);
            window.KeyPress(Key.S, primary | RawInputModifiers.Shift, PhysicalKey.S, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { false, true }, platform.Saves);
            window.KeyPress(Key.O, primary, PhysicalKey.O, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, platform.Opens);
            // 文本框复制不得被编辑区的系统剪贴板流程拦截。
            window.KeyPress(Key.C, primary, PhysicalKey.C, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, platform.Copies);
        }
        finally { window.Close(); }
    }

[AvaloniaFact]
    public async Task MultilinePasteCutUndoAndRedoPreserveParagraphs()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("原文");
        host.SelectAll();
        var platform = new Platform { Text = "第一行\r\n第二行\n\n末行\r" };
        var model = new SampleEditorViewModel(platform);
        model.Connect(host);
        await model.ClipboardCommand.Execute("paste");
        Assert.Equal(new[] { "第一行", "第二行", "", "末行", "" }, Texts(host));
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(new[] { "原文" }, Texts(host));
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Redo);
        Assert.Equal(new[] { "第一行", "第二行", "", "末行", "" }, Texts(host));
        host.SelectAll();
        await model.ClipboardCommand.Execute("cut");
        Assert.Equal(new[] { "" }, Texts(host));
        Assert.Contains("第二行", platform.Text);
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(new[] { "第一行", "第二行", "", "末行", "" }, Texts(host));
        platform.Fail = true;
        host.SelectAll();
        await model.ClipboardCommand.Execute("cut");
        Assert.Contains("失败", model.Status);
        Assert.Equal(5, host.Document.ParagraphCount);
    }

[AvaloniaFact]
    public void KeyboardNavigationExtendsSelectionAndSupportsCommandArrows()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("alpha beta");
        host.EditorSession.MoveDocumentStart(false);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.Shift);
        Assert.Equal(1, host.EditorSession.Selection.End.Offset);
        host.HandleKey(EditorKey.Right, EditorKeyEventKind.Down, EditorModifiers.Meta | EditorModifiers.Shift);
        Assert.Equal(10, host.EditorSession.Selection.End.Offset);
        host.HandleKey(EditorKey.Left, EditorKeyEventKind.Down, EditorModifiers.Meta);
        Assert.Equal(0, host.EditorSession.Caret.Offset);
        host.SelectAll();
        host.InsertText("top");
        host.EditorSession.InsertParagraphBreak();
        host.InsertText("bottom");
        host.HandleKey(EditorKey.Up, EditorKeyEventKind.Down, EditorModifiers.Meta | EditorModifiers.Shift);
        Assert.Equal(new TextPosition(0, 0), host.EditorSession.Caret);
        host.HandleKey(EditorKey.Down, EditorKeyEventKind.Down, EditorModifiers.Meta);
        Assert.Equal(1, host.EditorSession.Caret.ParagraphIndex);
        Assert.Equal(6, host.EditorSession.Caret.Offset);
    }

[AvaloniaFact]
    public void DoubleClickSelectsWordTripleClickSelectsParagraphAndRightClickKeepsIt()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("alpha beta");
        var line = host.Layout.Lines[0];
        var x = line.X + 2;
        var y = line.Y + line.LineHeight / 2;
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 2));
        Assert.True(host.TryGetService<ISelectionTextService>(out var text));
        Assert.True(text.TryGetSelectionText(out var selected));
        Assert.Equal("alpha", selected);
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 3));
        Assert.True(text.TryGetSelectionText(out selected));
        Assert.Equal("alpha beta", selected);
        var before = host.EditorSession.Selection;
        host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x + line.Width, y, EditorPointerButton.Secondary, EditorModifiers.None, 1));
        Assert.Equal(before, host.EditorSession.Selection);
    }

[AvaloniaFact]
    public void ContextMenuKeepsSelectionAndUsesTheSameClipboardCommand()
    {
        var platform = new Platform();
        var model = new SampleEditorViewModel(platform);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            editor.DocumentHost.SelectAll();
            var selection = editor.DocumentHost.EditorSession.Selection;
            editor.ContextMenu!.Open(editor);
            Dispatcher.UIThread.RunJobs();
            var copy = editor.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "复制"));
            Assert.Same(model.ClipboardCommand, copy.Command);
            copy.Command!.Execute(copy.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            Assert.False(string.IsNullOrEmpty(platform.Text));
            Assert.Equal(selection, editor.DocumentHost.EditorSession.Selection);
            editor.ContextMenu.Close();
        }
        finally { window.Close(); }
    }

[AvaloniaFact]
    public async Task CancelledSaveAndFailureKeepDocumentAndResetClearsTarget()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("保存快照");
        var platform = new Platform { CancelSave = true };
        var model = new SampleEditorViewModel(platform);
        model.Connect(host);
        await model.SaveCommand.Execute();
        Assert.Contains("取消", model.Status);
        Assert.NotSame(host.Document, platform.Saved);
        platform.Fail = true;
        await model.SaveAsCommand.Execute();
        Assert.Contains("失败", model.Status);
        Assert.Equal("保存快照", Texts(host)[0]);
        model.ResetCommand.Execute().Subscribe();
        Assert.Equal(1, platform.Resets);
        Assert.True(model.IsAvailable);
    }

    private static string[] Texts(ProEditDocumentHost host) => Enumerable.Range(0, host.Document.ParagraphCount)
        .Select(index => DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(index))).ToArray();

    private sealed class Platform : ISamplePlatformService
    {
        public TaskCompletionSource<string?>? PendingRead { get; set; }
        public string? Text { get; set; }
        public int Copies { get; private set; }
        public int Opens { get; private set; }
        public int Resets { get; private set; }
        public bool CancelSave { get; set; }
        public bool Fail { get; set; }
        public Document? Saved { get; private set; }
        public List<bool> Saves { get; } = new();
        public Task<Document?> ImportAsync() { Opens++; return Task.FromResult<Document?>(null); }
        public Task<bool> ExportAsync(Document document) => Task.FromResult(true);
        public Task<bool> SaveAsync(Document document, bool saveAs)
        {
            Saves.Add(saveAs); Saved = document;
            return Fail ? throw new IOException("测试写入失败") : Task.FromResult(!CancelSave);
        }
        public void ResetSaveTarget() => Resets++;
        public Task<string?> ReadTextAsync() => PendingRead?.Task ?? Task.FromResult(Text);
        public Task WriteTextAsync(string text)
        {
            if (Fail) throw new IOException("测试剪贴板失败");
            Copies++; Text = text; return Task.CompletedTask;
        }
    }
}
