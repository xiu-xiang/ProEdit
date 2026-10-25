using System.IO;
using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using SkiaSharp;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 从示例命令到核心模型、排版和 DOCX 重开验证插入功能。
public sealed class InsertFeatureTests
{
    [AvaloniaFact]
    public async Task BlankPageCreatesAnEmptyPageAndCommentListTracksKeyboardUndo()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("第一页");
        var model = new SampleEditorViewModel(new Platform()); model.Connect(host);
        await model.InsertCommand.Execute("blankPage");
        host.InsertText("第三页");
        Assert.Equal(2, host.Document.Blocks.OfType<PageBreakBlock>().Count());
        Assert.True(host.Layout.Pages.Count >= 3);
        host.SelectAll(); model.CommentText = "撤销批注";
        await model.InsertCommand.Execute("comment");
        var notifications = 0;
        model.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(model.Comments)) notifications++; };
        host.HandleKey(EditorKey.Z, EditorKeyEventKind.Down, EditorModifiers.Control);
        Assert.Empty(model.Comments);
        Assert.True(notifications > 0);
    }

    [AvaloniaFact]
    public async Task InsertedContentSurvivesSaveAndReopen()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("批注锚点正文");
        host.SelectAll();
        var model = new SampleEditorViewModel(new Platform { Image = new EditorImageInsertRequest(Png(), 80, 40, "image/png") });
        model.Connect(host);
        model.CommentText = "检查此段内容";
        await model.InsertCommand.Execute("comment");
        Assert.Contains("检查此段内容", Assert.Single(model.Comments));
        host.EditorSession.MoveDocumentEnd(false);
        await model.InsertCommand.Execute("image");
        model.TableRows = "2"; model.TableColumns = "3";
        await model.InsertCommand.Execute("table");
        model.HeaderText = "报告页眉"; model.FooterText = "报告页脚";
        await model.InsertCommand.Execute("header");
        await model.InsertCommand.Execute("footer");
        await model.InsertCommand.Execute("pageNumber");
        await model.InsertCommand.Execute("pageNumber");
        Assert.Single(host.Document.Footer.Blocks.OfType<ParagraphBlock>().SelectMany(p => p.Inlines).OfType<PageNumberInline>());
        host.EditorSession.MoveDocumentEnd(false);
        await model.InsertCommand.Execute("pageBreak");
        host.InsertText("第二页");
        Assert.True(host.Layout.Pages.Count >= 2);
        Assert.Contains(host.Layout.HeaderFooters, page => page.HeaderLines.Count > 0 && page.FooterLines.Count > 0);
        using var stream = new MemoryStream();
        new DocxExporter().Save(host.Document, stream);
        stream.Position = 0;
        var reopened = new DocxImporter().Load(stream);
        Assert.Equal("检查此段内容", DocumentEditHelpers.GetParagraphText(Assert.Single(reopened.Comments).Value.Blocks.OfType<ParagraphBlock>().Single()));
        Assert.Equal("报告页眉", DocumentEditHelpers.GetParagraphText(reopened.Header.Blocks.OfType<ParagraphBlock>().First()));
        Assert.Equal("报告页脚", DocumentEditHelpers.GetParagraphText(reopened.Footer.Blocks.OfType<ParagraphBlock>().First()));
        Assert.Contains(reopened.Footer.Blocks.OfType<ParagraphBlock>().SelectMany(p => p.Inlines), inline => inline is PageNumberInline);
        Assert.Contains(reopened.Footer.Blocks.OfType<ParagraphBlock>().SelectMany(p => p.Inlines), inline => inline is TotalPagesInline);
        var table = Assert.Single(reopened.Blocks.OfType<TableBlock>());
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(3, table.Rows[0].Cells.Count);
        var paragraphs = Enumerable.Range(0, reopened.ParagraphCount).Select(reopened.GetParagraph).ToArray();
        var image = Assert.Single(paragraphs.SelectMany(p => p.Inlines).OfType<ImageInline>());
        Assert.Equal(Png(), image.Data);
        Assert.Equal(80f, image.Width, 1);
        Assert.Contains(reopened.Blocks, block => block is PageBreakBlock);
    }

    [AvaloniaFact]
    public async Task TableMenuCommandsInsertRowsAndColumnsAtCaretAndUndo()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        var model = new SampleEditorViewModel(new Platform());
        model.Connect(host);
        model.TableRows = "2"; model.TableColumns = "2";
        await model.InsertCommand.Execute("table");
        var table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        SelectCell(host, table.Rows[1].Cells[1]);
        await model.ExecuteCommand.Execute(EditorTableCommandIds.Rows.InsertAbove);
        Assert.Equal(3, table.Rows.Count);
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Undo);
        table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        Assert.Equal(2, table.Rows.Count);
        SelectCell(host, table.Rows[0].Cells[0]);
        await model.ExecuteCommand.Execute(EditorTableCommandIds.Columns.InsertRight);
        Assert.All(table.Rows, row => Assert.Equal(3, row.Cells.Count));
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Undo);
        table = Assert.Single(host.Document.Blocks.OfType<TableBlock>());
        Assert.All(table.Rows, row => Assert.Equal(2, row.Cells.Count));
        SelectCell(host, table.Rows[0].Cells[0]);
        await model.ExecuteCommand.Execute(EditorTableCommandIds.Rows.InsertBelow);
        await model.ExecuteCommand.Execute(EditorTableCommandIds.Columns.InsertLeft);
        Assert.Equal(3, table.Rows.Count);
        Assert.All(table.Rows, row => Assert.Equal(3, row.Cells.Count));
    }

    [AvaloniaFact]
    public async Task InvalidInputCancelledImageAndReadOnlyDoNotModifyDocument()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        var model = new SampleEditorViewModel(new Platform());
        model.Connect(host);
        model.TableRows = "0";
        await model.InsertCommand.Execute("table");
        Assert.Contains("1 至 12", model.Status);
        Assert.Empty(host.Document.Blocks.OfType<TableBlock>());
        await model.InsertCommand.Execute("image");
        Assert.Contains("取消", model.Status);
        await model.InsertCommand.Execute("comment");
        Assert.Empty(host.Document.Comments);
        host.IsReadOnly = true;
        model.TableRows = "2";
        foreach (var action in new[] { "image", "table", "comment", "header", "footer", "pageNumber", "pageBreak" })
        {
            await model.InsertCommand.Execute(action);
            Assert.Contains("只读", model.Status);
        }
        Assert.Empty(host.Document.Header.Blocks);
        Assert.Empty(host.Document.Blocks.OfType<TableBlock>());
    }

    [AvaloniaFact]
    public void ContextMenuHasRowAndColumnInsertionAndControlEnterInsertsPageBreak()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            editor.Focus();
            window.KeyPress(Key.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.Enter, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(editor.DocumentHost.Document.Blocks, block => block is PageBreakBlock);
            editor.ContextMenu!.Open(editor);
            Dispatcher.UIThread.RunJobs();
            foreach (var id in new[] { EditorTableCommandIds.Rows.InsertAbove, EditorTableCommandIds.Rows.InsertBelow, EditorTableCommandIds.Columns.InsertLeft, EditorTableCommandIds.Columns.InsertRight })
                Assert.Contains(editor.ContextMenu.Items.OfType<MenuItem>(), item => Equals(item.CommandParameter, id) && ReferenceEquals(item.Command, model.ExecuteCommand));
            editor.ContextMenu.Close();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ImagePickerChecksDataAndPreservesAspectRatio()
    {
        var storage = new ImageStorage { Data = Png(800, 400) };
        var service = new SamplePlatformService(() => null, storage);
        var image = await service.PickImageAsync();
        Assert.True(image.HasValue);
        Assert.Equal(480f, image.Value.Width, 2);
        Assert.Equal(240f, image.Value.Height, 2);
        Assert.Equal("image/png", image.Value.ContentType);
        storage.Data = new byte[] { 1, 2, 3 };
        await Assert.ThrowsAnyAsync<Exception>(() => service.PickImageAsync());
        storage.Data = null;
        Assert.Null(await service.PickImageAsync());
    }

    private static void SelectCell(ProEditDocumentHost host, TableCell cell)
    {
        for (var index = 0; index < host.Document.ParagraphCount; index++)
            if (ReferenceEquals(host.Document.GetParagraphLocation(index).Cell, cell))
            { var point = new TextPosition(index, 0); host.EditorSession.SetSelection(new TextRange(point, point)); return; }
        Assert.Fail("未找到目标单元格");
    }

    private static byte[] Png(int width = 80, int height = 40)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private sealed class Platform : ISamplePlatformService
    {
        public EditorImageInsertRequest? Image { get; set; }
        public Task<EditorImageInsertRequest?> PickImageAsync() => Task.FromResult(Image);
        public Task<Document?> ImportAsync() => Task.FromResult<Document?>(null);
        public Task<bool> ExportAsync(Document document) => Task.FromResult(false);
        public Task<bool> SaveAsync(Document document, bool saveAs) => Task.FromResult(false);
        public void ResetSaveTarget() { }
        public Task<string?> ReadTextAsync() => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text) => Task.CompletedTask;
    }
    private sealed class ImageStorage : ISampleDocumentStorage
    {
        public byte[]? Data { get; set; }
        public Task<ISampleDocumentFile?> PickOpenAsync() => Task.FromResult<ISampleDocumentFile?>(null);
        public Task<ISampleDocumentFile?> PickSaveAsync(string suggestedName, string title) => Task.FromResult<ISampleDocumentFile?>(null);
        public Task<ISampleDocumentFile?> PickImageAsync() => Task.FromResult<ISampleDocumentFile?>(Data is null ? null : new ImageFile(Data));
    }
    private sealed class ImageFile(byte[] data) : ISampleDocumentFile
    {
        public string Name => "test.png";
        public Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(new MemoryStream(data));
        public Task<Stream> OpenWriteAsync() => throw new NotSupportedException();
        public void Dispose() { }
    }
}
