using System.Reactive.Linq;
using System.IO;
using ProEdit.OpenXml;
using Avalonia;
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

// 边线拖动使用共享宿主命中与真实 Avalonia 鼠标捕获两条路径验证。
public sealed class TableResizeTests
{
    [AvaloniaFact]
    public void ImportedCellPreferredWidthsDoNotPreventVisibleColumnResizing()
    {
        using var host = Host();
        foreach (var row in Table(host).Rows)
        foreach (var cell in row.Cells)
        {
            cell.Properties.PreferredWidth = 100;
            cell.Properties.PreferredWidthUnit = TableWidthUnit.Dxa;
        }
        using var stream = new MemoryStream();
        new DocxExporter().Save(host.Document, stream); stream.Position = 0;
        host.LoadDocument(new DocxImporter().Load(stream));
        var layout = host.Layout.Tables[0];
        var initial = layout.ColumnWidths.ToArray();
        var x = layout.Bounds.Left + initial[0];
        var y = layout.Bounds.Top + layout.RowHeights[0] / 2;
        Pointer(host, EditorPointerKind.Down, x, y);
        Pointer(host, EditorPointerKind.Up, x + 20, y);
        Assert.Equal(initial[0] + 20, host.Layout.Tables[0].ColumnWidths[0], 2);
        Assert.Equal(initial[1] - 20, host.Layout.Tables[0].ColumnWidths[1], 2);
        using var saved = new MemoryStream();
        new DocxExporter().Save(host.Document, saved); saved.Position = 0;
        host.LoadDocument(new DocxImporter().Load(saved));
        Assert.Equal(initial[0] + 20, host.Layout.Tables[0].ColumnWidths[0], 2);
    }

    [AvaloniaFact]
    public async Task ColumnDragPreviewsThenCommitsOneUndoableChange()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        var x = layout.Bounds.Left + layout.ColumnWidths[0];
        var y = layout.Bounds.Top + layout.RowHeights[0] / 2;
        Assert.Equal(DocumentTableResizeAxis.Column, host.GetTableResizeAxis(x, y));
        Pointer(host, EditorPointerKind.Down, x, y);
        Pointer(host, EditorPointerKind.Move, x + 25, y);
        Assert.Equal(100f, Table(host).Properties.ColumnWidths[0]);
        Pointer(host, EditorPointerKind.Up, x + 25, y);
        Assert.Equal(new[] { 125f, 75f }, Table(host).Properties.ColumnWidths);
        Assert.Equal(new[] { 125f, 75f }, host.Layout.Tables[0].ColumnWidths);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(new[] { 100f, 100f }, Table(host).Properties.ColumnWidths);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo);
        Assert.Equal(new[] { 125f, 75f }, Table(host).Properties.ColumnWidths);
    }

    [AvaloniaFact]
    public async Task RowDragUndoCancellationAndReadOnlyAreSafe()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        var x = layout.Bounds.Left + 60;
        var y = layout.Cells.First(cell => cell.RowIndex == 0).Bounds.Bottom;
        var height = layout.RowHeights[0];
        Assert.Equal(DocumentTableResizeAxis.Row, host.GetTableResizeAxis(x, y));
        Pointer(host, EditorPointerKind.Down, x, y);
        Pointer(host, EditorPointerKind.Move, x, y + 20);
        Pointer(host, EditorPointerKind.Up, x, y + 20);
        Assert.Equal(height + 20, Table(host).Rows[0].Properties.Height);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Null(Table(host).Rows[0].Properties.Height);
        Pointer(host, EditorPointerKind.Down, x, y);
        Pointer(host, EditorPointerKind.Move, x, y + 30);
        host.CancelTableResize();
        Pointer(host, EditorPointerKind.Up, x, y + 30);
        Assert.Null(Table(host).Rows[0].Properties.Height);
        host.IsReadOnly = true;
        Assert.Equal(DocumentTableResizeAxis.None, host.GetTableResizeAxis(x, y));
        Pointer(host, EditorPointerKind.Down, x, y);
        Pointer(host, EditorPointerKind.Up, x, y + 30);
        Assert.Null(Table(host).Rows[0].Properties.Height);
    }

    [AvaloniaFact]
    public void ColumnDragClampsMinimumWidthAndIgnoresSpannedInterior()
    {
        using var host = Host();
        var layout = host.Layout.Tables[0];
        var x = layout.Bounds.Left + 100;
        var y = layout.Bounds.Top + layout.RowHeights[0] / 2;
        Pointer(host, EditorPointerKind.Down, x, y);
        Pointer(host, EditorPointerKind.Up, x + 500, y);
        Assert.Equal(new[] { 176f, 24f }, Table(host).Properties.ColumnWidths);
        var table = Table(host);
        table.Rows[0].Cells[0].ColumnSpan = 2;
        table.Rows[0].Cells.RemoveAt(1);
        host.EditorSession.RefreshLayout();
        layout = host.Layout.Tables[0];
        Assert.Equal(DocumentTableResizeAxis.None, host.GetTableResizeAxis(layout.Bounds.Left + 176, layout.Bounds.Top + layout.RowHeights[0] / 2));
    }

    [AvaloniaFact]
    public void ActualMouseReleaseCommitsAtZoomAndScroll()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model, Width = 1100, Height = 1000 };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var host = editor.DocumentHost;
            using var source = Host();
            host.LoadDocument(source.Document);
            model.Connect(host);
            host.SetZoom(1.25f); host.SetScroll(20, 10);
            Dispatcher.UIThread.RunJobs();
            var layout = host.Layout.Tables[0];
            var x = layout.Bounds.Left + 100;
            var y = layout.Bounds.Top + layout.RowHeights[0] / 2;
            Point Screen(float dx)
            {
                var screen = host.DocumentToScreen(dx, y);
                return editor.TranslatePoint(new Point(screen.X, screen.Y), window)!.Value;
            }
            window.MouseDown(Screen(x), MouseButton.Left);
            window.MouseMove(Screen(x + 20), RawInputModifiers.LeftMouseButton);
            window.MouseUp(Screen(x + 20), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { 120f, 80f }, Table(host).Properties.ColumnWidths);
        }
        finally { window.Close(); }
    }

    private static ProEditDocumentHost Host()
    {
        var document = new Document(); document.Blocks.Clear();
        var table = new TableBlock(Enumerable.Range(0, 2).Select(row => new TableRow(Enumerable.Range(0, 2).Select(col => new TableCell(new[] { new ParagraphBlock($"R{row}C{col}") })))));
        table.Properties.LayoutMode = TableLayoutMode.Fixed;
        table.Properties.ColumnWidths.AddRange(new[] { 100f, 100f });
        document.Blocks.Add(table);
        var host = new ProEditDocumentHost { IsReadOnly = false };
        host.LoadDocument(document);
        return host;
    }
    private static TableBlock Table(ProEditDocumentHost host) => Assert.Single(host.Document.Blocks.OfType<TableBlock>());
    private static void Pointer(ProEditDocumentHost host, EditorPointerKind kind, float x, float y) =>
        host.HandlePointer(new EditorPointerEvent(kind, x, y, EditorPointerButton.Primary, EditorModifiers.None, kind == EditorPointerKind.Down ? 1 : 0));
    private sealed class Platform : ISamplePlatformService
    {
        public Task<Document?> ImportAsync() => Task.FromResult<Document?>(null);
        public Task<bool> ExportAsync(Document document) => Task.FromResult(false);
        public Task<bool> SaveAsync(Document document, bool saveAs) => Task.FromResult(false);
        public void ResetSaveTarget() { }
        public Task<string?> ReadTextAsync() => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text) => Task.CompletedTask;
    }
}
