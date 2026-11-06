using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 使用共享编辑命令和示例菜单分别验证，避免快捷键与右键菜单行为分叉。
public sealed class TableClipboardTests
{
    [AvaloniaFact]
    public async Task UndoRestoresHeaderDirectionEvenWhenBothDirectionsCoverWholeTable()
    {
        foreach (var kind in new[] { TableSelectionKind.Rows, TableSelectionKind.Columns })
        {
            using var host = Host();
            var table = host.Document.Blocks.OfType<TableBlock>().Single();
            ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(new TableSelectionRange(table, 0, 1, 0, 2), kind);
            var command = kind == TableSelectionKind.Rows ? EditorTableCommandIds.Rows.Delete : EditorTableCommandIds.Columns.Delete;
            await host.CommandRouter.ExecuteAsync(command);
            await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
            Assert.Equal(kind, host.EditorSession.TableSelectionKind);
            Assert.True(host.CommandRouter.CanExecute(command));
            Assert.False(host.CommandRouter.CanExecute(kind == TableSelectionKind.Rows ? EditorTableCommandIds.Columns.Delete : EditorTableCommandIds.Rows.Delete));
        }
    }

    // 目标合并格不能被局部覆盖，拒绝操作前不应修改表格或资源。
    [AvaloniaFact]
    public async Task PastingAcrossMergedBoundaryLeavesTargetUnchanged()
    {
        using var host = Host();
        var source = host.Document.Blocks.OfType<TableBlock>().Single();
        ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(new TableSelectionRange(source, 0, 0, 1, 1));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Copy);
        var cell = new TableCell(new[] { new ParagraphBlock("合并目标") }) { ColumnSpan = 2 };
        var target = new TableBlock(new[] { new TableRow(new[] { cell }) });
        host.Document.Blocks.Add(target);
        host.EditorSession.RefreshLayout();
        var position = new TextPosition(host.Document.ParagraphCount - 1, 0);
        host.EditorSession.SetSelection(new TextRange(position, position));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Paste));
        Assert.Equal("合并目标", Text(cell));
        Assert.Equal(2, cell.ColumnSpan);
        Assert.Single(target.Rows[0].Cells);
    }

    // 格内文字复制应粘贴回目标单元格内，不能在表格后新增段落。
    [AvaloniaFact]
    public async Task FormattedTextPasteStaysInsideDestinationCell()
    {
        using var host = Host();
        var table = host.Document.Blocks.OfType<TableBlock>().Single();
        host.EditorSession.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 2)));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Copy);
        var position = new TextPosition(2, 0);
        host.EditorSession.SetSelection(new TextRange(position, position));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Paste);
        Assert.Single(host.Document.Blocks);
        Assert.Equal("来源内容", Text(table.Rows[0].Cells[1]));
        Assert.Equal(DocFontWeight.Bold, Assert.IsType<RunInline>(table.Rows[0].Cells[1].Paragraphs[0].Inlines[0]).Style!.FontWeight);
    }

    // 真实平台服务通过系统剪贴板传输 DOCX，验证菜单入口没有降级成纯文本。
    [AvaloniaFact]
    public async Task SystemClipboardRoundTripsFormattedCellsIntoTargetGrid()
    {
        var window = new Window();
        try
        {
            window.Show();
            var platform = new SamplePlatformService(() => window, new Storage());
            using var source = Host();
            var sourceTable = source.Document.Blocks.OfType<TableBlock>().Single();
            var model = new SampleEditorViewModel(platform);
            model.Connect(source);
            Select(source, sourceTable);
            await model.ClipboardCommand.Execute("copy");
            var content = await platform.ReadContentAsync();
            Assert.NotNull(content);
            Assert.Single(content.Fragment!.Blocks.OfType<TableBlock>());
            using var target = Host();
            var targetTable = target.Document.Blocks.OfType<TableBlock>().Single();
            ((IEditorTableSelectionSession)target.EditorSession).SelectTableRange(new TableSelectionRange(targetTable, 0, 1, 1, 2));
            model.Connect(target);
            await model.ClipboardCommand.Execute("paste");
            Assert.Equal("来源", Text(targetTable.Rows[0].Cells[0]));
            Assert.Equal("来源", Text(targetTable.Rows[0].Cells[1]));
            Assert.Equal("内容", Text(targetTable.Rows[0].Cells[2]));
            Assert.Equal(DocFontWeight.Bold, Assert.IsType<RunInline>(targetTable.Rows[0].Cells[1].Paragraphs[0].Inlines[0]).Style!.FontWeight);
            Assert.Equal(sourceTable.Rows[0].Cells[0].Properties.ShadingColor, targetTable.Rows[0].Cells[1].Properties.ShadingColor);
            Assert.Equal(2f, targetTable.Rows[0].Cells[1].Properties.Borders.Bottom!.Thickness);
            await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Undo);
            Assert.Equal("保留", Text(target.Document.Blocks.OfType<TableBlock>().Single().Rows[0].Cells[2]));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FailedClipboardWriteDoesNotDeleteCells()
    {
        using var host = Host();
        var table = host.Document.Blocks.OfType<TableBlock>().Single();
        Select(host, table);
        var model = new SampleEditorViewModel(new Platform { Fail = true });
        model.Connect(host);
        await model.ClipboardCommand.Execute("cut");
        Assert.Contains("失败", model.Status);
        Assert.Equal("来源", Text(table.Rows[0].Cells[0]));
        Assert.Equal(4, host.EditorSession.SelectedTableCells.Count);
    }

    [AvaloniaFact]
    public async Task MergedAndNestedCellsKeepTheirStructureWhenPasted()
    {
        using var host = Host();
        var table = host.Document.Blocks.OfType<TableBlock>().Single();
        table.Rows[0].Cells[0].ColumnSpan = 2;
        table.Rows[0].Cells.RemoveAt(1);
        table.Rows[1].Cells[0].Blocks.Add(new TableBlock(new[] { new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("内层表格") }) }) }));
        host.EditorSession.RefreshLayout();
        Select(host, table);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Copy);
        var destination = new TableBlock(new[] { new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("目标") }) }) });
        host.Document.Blocks.Add(destination);
        host.EditorSession.RefreshLayout();
        var position = new TextPosition(host.Document.ParagraphCount - 1, 0);
        host.EditorSession.SetSelection(new TextRange(position, position));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Paste);
        Assert.Equal(2, destination.Rows[0].Cells[0].ColumnSpan);
        Assert.Single(destination.Rows[0].Cells);
        Assert.Single(destination.Rows[1].Cells[0].Blocks.OfType<TableBlock>());
        Assert.Equal(2, destination.Rows[1].Cells.Count);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Single(host.Document.Blocks.OfType<TableBlock>().Last().Rows);
    }

    // 跨独立表格剪切必须处理中间的全部单元格，不能因容器边界留下原文。
    [AvaloniaFact]
    public async Task CuttingAcrossTablesRemovesSourceAndKeepsTablesOnClipboard()
    {
        using var host = Host();
        host.Document.Blocks.Add(new ParagraphBlock("间隔"));
        host.Document.Blocks.Add(DocumentClone.CloneBlock(host.Document.Blocks[0]));
        host.EditorSession.RefreshLayout();
        host.SelectAll();
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Cut);
        Assert.All(Enumerable.Range(0, host.Document.ParagraphCount), index =>
            Assert.Equal("", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(index))));
        Assert.True(host.TryGetService<IClipboardService>(out var clipboard));
        Assert.True(clipboard.TryGetContent(out var content));
        Assert.Equal(2, content.Fragment!.Blocks.OfType<TableBlock>().Count());
        // 两个独立表格粘贴后仍是两个表格，中间段落及源格式保留。
        var document = new Document();
        host.LoadDocument(document);
        host.Commands.Dispatch(new PasteClipboardContentCommand(content), host.EditorSession);
        var pasted = host.Document.Blocks.OfType<TableBlock>().ToArray();
        Assert.Equal(2, pasted.Length);
        Assert.Equal("来源", Text(pasted[0].Rows[0].Cells[0]));
        Assert.Equal("来源", Text(pasted[1].Rows[0].Cells[0]));
        Assert.Contains(host.Document.Blocks.OfType<ParagraphBlock>(), paragraph => DocumentEditHelpers.GetParagraphText(paragraph) == "间隔");
    }

    [AvaloniaFact]
    public async Task MenuCutClearsRectangleThroughRealEditor()
    {
        var platform = new Platform();
        var model = new SampleEditorViewModel(platform);
        var window = new MainWindow { DataContext = model, Width = 1000, Height = 900 };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            using var source = Host();
            editor.DocumentHost.LoadDocument(source.Document);
            model.Connect(editor.DocumentHost);
            var table = editor.DocumentHost.Document.Blocks.OfType<TableBlock>().Single();
            Select(editor.DocumentHost, table);
            // 模拟系统剪贴板异步等待期间焦点变化导致选区收起。
            platform.AfterWrite = () => editor.DocumentHost.EditorSession.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 0)));
            await model.ClipboardCommand.Execute("cut");
            foreach (var row in table.Rows)
            {
                Assert.Equal("", Text(row.Cells[0]));
                Assert.Equal("", Text(row.Cells[1]));
                Assert.Equal("保留", Text(row.Cells[2]));
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task CuttingRectangleClearsAllSelectedCellsAndUndoRestoresThem()
    {
        using var host = Host();
        var table = host.Document.Blocks.OfType<TableBlock>().Single();
        Select(host, table);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Cut);
        foreach (var row in table.Rows)
        {
            Assert.Equal("", Text(row.Cells[0]));
            Assert.Equal("", Text(row.Cells[1]));
            Assert.Equal("保留", Text(row.Cells[2]));
        }
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal("来源", Text(host.Document.Blocks.OfType<TableBlock>().Single().Rows[0].Cells[0]));
    }

    [AvaloniaFact]
    public async Task CopyPasteRectangleKeepsGridAndFormattingInsideTargetTable()
    {
        using var host = Host();
        var table = host.Document.Blocks.OfType<TableBlock>().Single();
        Select(host, table);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Copy);
        var destination = new TableBlock(new[] { new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("目标") }) }) });
        host.Document.Blocks.Add(destination);
        host.EditorSession.RefreshLayout();
        var position = new TextPosition(host.Document.ParagraphCount - 1, 0);
        host.EditorSession.SetSelection(new TextRange(position, position));
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.PasteKeepSource);
        Assert.Equal(2, host.Document.Blocks.OfType<TableBlock>().Count());
        Assert.Equal(2, destination.Rows.Count);
        Assert.All(destination.Rows, row => Assert.Equal(2, row.Cells.Count));
        Assert.Equal("来源", Text(destination.Rows[0].Cells[0]));
        Assert.Equal(DocFontWeight.Bold, Assert.IsType<RunInline>(destination.Rows[0].Cells[0].Paragraphs[0].Inlines[0]).Style!.FontWeight);
        Assert.Equal(2, destination.Rows[0].Cells[0].Blocks.Count);
    }

    [AvaloniaFact]
    public async Task CopyingEmptyCellKeepsItsTableStructure()
    {
        using var host = Host();
        var table = host.Document.Blocks.OfType<TableBlock>().Single();
        var cell = table.Rows[0].Cells[1];
        cell.Paragraphs[0].Text = "";
        cell.Paragraphs[0].Inlines.Clear();
        host.EditorSession.RefreshLayout();
        ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(new TableSelectionRange(table, 0, 0, 1, 1));
        Assert.True(await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Clipboard.Copy));
        Assert.True(host.TryGetService<IClipboardService>(out var clipboard));
        Assert.True(clipboard.TryGetContent(out var content));
        Assert.Single(Assert.Single(content.Fragment!.Blocks.OfType<TableBlock>()).Rows[0].Cells);
    }

    [AvaloniaFact]
    public void HeaderMenusOnlyExposeMatchingDeleteDirection()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model, Width = 1000, Height = 900 };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            using var source = Host();
            editor.DocumentHost.LoadDocument(source.Document);
            model.Connect(editor.DocumentHost);
            foreach (var column in new[] { true, false })
            {
                var bounds = editor.DocumentHost.Layout.Tables[0].Bounds;
                var x = column ? bounds.Left + 30 : bounds.Left - 8;
                var y = column ? bounds.Top - 8 : bounds.Top + 10;
                editor.DocumentHost.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, x, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
                editor.DocumentHost.HandlePointer(new EditorPointerEvent(EditorPointerKind.Up, x, y, EditorPointerButton.Primary, EditorModifiers.None, 0));
                editor.ContextMenu!.Open(editor);
                Dispatcher.UIThread.RunJobs();
                var items = editor.ContextMenu.Items.OfType<MenuItem>().ToArray();
                Assert.Equal(!column, items.Single(item => Equals(item.CommandParameter, EditorTableCommandIds.Rows.Delete)).IsVisible);
                Assert.Equal(column, items.Single(item => Equals(item.CommandParameter, EditorTableCommandIds.Columns.Delete)).IsVisible);
                // 即使绕过菜单直接派发，错误方向的命令也不可执行。
                Assert.False(editor.DocumentHost.CommandRouter.CanExecute(column ? EditorTableCommandIds.Rows.Delete : EditorTableCommandIds.Columns.Delete));
                editor.ContextMenu.Close();
            }
        }
        finally { window.Close(); }
    }

    private static void Select(ProEditDocumentHost host, TableBlock table) =>
        ((IEditorTableSelectionSession)host.EditorSession).SelectTableRange(new TableSelectionRange(table, 0, 1, 0, 1));

    private static string Text(TableCell cell) => DocumentEditHelpers.GetParagraphText(cell.Paragraphs[0]);

    private static ProEditDocumentHost Host()
    {
        var rows = new List<TableRow>();
        for (var row = 0; row < 2; row++)
        {
            var paragraph = new ParagraphBlock();
            paragraph.Inlines.Add(new RunInline("来源", new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
            var cell = new TableCell(new[] { paragraph });
            cell.Properties.ShadingColor = new DocColor(230, 240, 250);
            cell.Properties.Borders.Bottom = new BorderLine { Thickness = 2, Color = new DocColor(20, 40, 60) };
            cell.Blocks.Add(new ParagraphBlock("第二段"));
            rows.Add(new TableRow(new[] { cell, new TableCell(new[] { new ParagraphBlock("内容") }), new TableCell(new[] { new ParagraphBlock("保留") }) }));
        }
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new TableBlock(rows));
        var host = new ProEditDocumentHost { IsReadOnly = false };
        host.LoadDocument(document);
        return host;
    }

    private sealed class Platform : ISamplePlatformService
    {
        public Action? AfterWrite { get; set; }
        public bool Fail { get; set; }
        public Task<Document?> ImportAsync() => Task.FromResult<Document?>(null);
        public Task<bool> ExportAsync(Document document) => Task.FromResult(false);
        public Task<bool> SaveAsync(Document document, bool saveAs) => Task.FromResult(false);
        public void ResetSaveTarget() { }
        public Task<string?> ReadTextAsync() => Task.FromResult<string?>(null);
        public async Task WriteTextAsync(string text)
        {
            await Task.Yield();
            if (Fail) throw new IOException("模拟剪贴板写入失败");
            AfterWrite?.Invoke();
        }
    }

    private sealed class Storage : ISampleDocumentStorage
    {
        public Task<ISampleDocumentFile?> PickOpenAsync() => Task.FromResult<ISampleDocumentFile?>(null);
        public Task<ISampleDocumentFile?> PickSaveAsync(string suggestedName, string title) => Task.FromResult<ISampleDocumentFile?>(null);
    }
}
