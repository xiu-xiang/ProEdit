using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ProEdit.OpenXml;
using SkiaSharp;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 实际图片数据、编辑宿主及 Headless 鼠标事件覆盖缩放、撤销和 DOCX 往返。
public sealed class ImageResizeTests
{
    [AvaloniaFact]
    public async Task CornerResizeKeepsAspectRatioAndSurvivesUndoRedoAndSave()
    {
        using var host = Host();
        var bounds = Select(host);
        Assert.Equal(DocumentImageResizeCursor.DiagonalDown, host.GetImageResizeCursor(bounds.Right, bounds.Bottom));
        Pointer(host, EditorPointerKind.Down, bounds.Right, bounds.Bottom);
        Pointer(host, EditorPointerKind.Move, bounds.Right + 40, bounds.Bottom + 20);
        Assert.Equal(120f, Image(host).Width);
        Pointer(host, EditorPointerKind.Up, bounds.Right + 40, bounds.Bottom + 20);
        Assert.Equal(160f, Image(host).Width, 2); Assert.Equal(80f, Image(host).Height, 2);
        Assert.Equal(160f, host.Layout.Lines.SelectMany(line => line.Images).Single().Width, 2);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Undo);
        Assert.Equal(120f, Image(host).Width); Assert.Equal(60f, Image(host).Height);
        await host.CommandRouter.ExecuteAsync(EditorHomeCommandIds.Editing.Redo);
        Assert.Equal(160f, Image(host).Width, 2);
        using var saved = new MemoryStream();
        new DocxExporter().Save(host.Document, saved); saved.Position = 0;
        host.LoadDocument(new DocxImporter().Load(saved));
        Assert.Equal(160f, Image(host).Width, 1); Assert.Equal(80f, Image(host).Height, 1);
        Assert.NotEmpty(Image(host).Data);
    }

    [AvaloniaFact]
    public void EdgeResizeChangesOnlyOneDimensionAndShiftUnlocksCornerAspect()
    {
        using var host = Host();
        var bounds = Select(host);
        Pointer(host, EditorPointerKind.Down, bounds.Right, bounds.Top + bounds.Height / 2);
        Pointer(host, EditorPointerKind.Up, bounds.Right + 30, bounds.Top + bounds.Height / 2);
        Assert.Equal(150f, Image(host).Width, 2); Assert.Equal(60f, Image(host).Height, 2);
        bounds = Bounds(host);
        Pointer(host, EditorPointerKind.Down, bounds.Left + bounds.Width / 2, bounds.Bottom);
        Pointer(host, EditorPointerKind.Up, bounds.Left + bounds.Width / 2, bounds.Bottom + 20);
        Assert.Equal(150f, Image(host).Width, 2); Assert.Equal(80f, Image(host).Height, 2);
        bounds = Bounds(host);
        Pointer(host, EditorPointerKind.Down, bounds.Right, bounds.Bottom);
        Pointer(host, EditorPointerKind.Up, bounds.Right + 30, bounds.Bottom, EditorModifiers.Shift);
        Assert.Equal(180f, Image(host).Width, 2); Assert.Equal(80f, Image(host).Height, 2);
    }

    [AvaloniaFact]
    public void CancelReadOnlyAndInvalidDimensionsPreserveOriginalImage()
    {
        using var host = Host();
        var bounds = Select(host);
        Pointer(host, EditorPointerKind.Down, bounds.Right, bounds.Bottom);
        Pointer(host, EditorPointerKind.Move, bounds.Right + 50, bounds.Bottom + 25);
        host.CancelTableResize();
        Pointer(host, EditorPointerKind.Up, bounds.Right + 50, bounds.Bottom + 25);
        Assert.Equal(120f, Image(host).Width);
        host.IsReadOnly = true;
        Assert.Equal(DocumentImageResizeCursor.None, host.GetImageResizeCursor(bounds.Right, bounds.Bottom));
        Pointer(host, EditorPointerKind.Down, bounds.Right, bounds.Bottom);
        Pointer(host, EditorPointerKind.Up, bounds.Right + 40, bounds.Bottom + 20);
        Assert.Equal(120f, Image(host).Width);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResizeImageCommand(0, 1, float.NaN, 20).Execute(host.EditorSession));
        Assert.Equal(120f, Image(host).Width);
    }

    [AvaloniaFact]
    public void TableImageCanResizeWithoutChangingNeighbourCellText()
    {
        using var host = Host(inTable: true);
        var bounds = Select(host);
        Pointer(host, EditorPointerKind.Down, bounds.Right, bounds.Bottom);
        Pointer(host, EditorPointerKind.Up, bounds.Right + 20, bounds.Bottom + 10);
        Assert.Equal(140f, Image(host).Width, 2); Assert.Equal(70f, Image(host).Height, 2);
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        Assert.Equal("相邻内容", DocumentEditHelpers.GetParagraphText(table.Rows[0].Cells[1].Paragraphs[0]));
    }

    [AvaloniaFact]
    public void RealMouseResizeWorksAfterZoomAndScrollAndEscapeCancelsPreview()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model, Width = 1100, Height = 1000 };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var host = editor.DocumentHost;
            using var source = Host(); host.LoadDocument(source.Document); model.Connect(host);
            host.SetZoom(1.5f); host.SetScroll(20, 10); Dispatcher.UIThread.RunJobs();
            var bounds = Bounds(host);
            Point Screen(float x, float y)
            {
                var point = host.DocumentToScreen(x, y);
                return editor.TranslatePoint(new Point(point.X, point.Y), window)!.Value;
            }
            var center = Screen(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            window.MouseDown(center, MouseButton.Left); window.MouseUp(center, MouseButton.Left);
            var corner = Screen(bounds.Right, bounds.Bottom);
            var end = Screen(bounds.Right + 40, bounds.Bottom + 20);
            window.MouseDown(corner, MouseButton.Left); window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(160f, Image(host).Width, 2); Assert.Equal(80f, Image(host).Height, 2);
            bounds = Bounds(host); corner = Screen(bounds.Right, bounds.Bottom); end = Screen(bounds.Right + 40, bounds.Bottom + 20);
            window.MouseDown(corner, MouseButton.Left); window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, ""); window.MouseUp(end, MouseButton.Left);
            Assert.Equal(160f, Image(host).Width, 2);
        }
        finally { window.Close(); }
    }

    private static ProEditDocumentHost Host(bool inTable = false)
    {
        using var bitmap = new SKBitmap(120, 60); bitmap.Erase(SKColors.CornflowerBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("前")); paragraph.Inlines.Add(new ImageInline(data.ToArray(), 120, 60, "image/png")); paragraph.Inlines.Add(new RunInline("后"));
        var document = new Document(); document.Blocks.Clear();
        if (inTable)
        {
            var table = new TableBlock(new[] { new TableRow(new[] { new TableCell(new[] { paragraph }), new TableCell(new[] { new ParagraphBlock("相邻内容") }) }) });
            table.Properties.LayoutMode = TableLayoutMode.Fixed; table.Properties.ColumnWidths.AddRange(new[] { 240f, 180f });
            document.Blocks.Add(table);
        }
        else document.Blocks.Add(paragraph);
        var host = new ProEditDocumentHost { IsReadOnly = false }; host.LoadDocument(document); return host;
    }
    private static ImageInline Image(ProEditDocumentHost host) => host.Document.GetParagraph(0).Inlines.OfType<ImageInline>().Single();
    private static DocRect Bounds(ProEditDocumentHost host)
    {
        var line = host.Layout.Lines.Single(item => item.Images.Count > 0); var image = line.Images[0];
        return new DocRect(line.X + image.X, line.Y + line.Ascent - image.Height, image.Width, image.Height);
    }
    private static DocRect Select(ProEditDocumentHost host)
    {
        var bounds = Bounds(host);
        Pointer(host, EditorPointerKind.Down, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        Pointer(host, EditorPointerKind.Up, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        Assert.Equal(new TextRange(new TextPosition(0, 1), new TextPosition(0, 2)), host.EditorSession.Selection);
        return bounds;
    }
    private static void Pointer(ProEditDocumentHost host, EditorPointerKind kind, float x, float y, EditorModifiers modifiers = EditorModifiers.None) =>
        host.HandlePointer(new EditorPointerEvent(kind, x, y, EditorPointerButton.Primary, modifiers, kind == EditorPointerKind.Down ? 1 : 0));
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
