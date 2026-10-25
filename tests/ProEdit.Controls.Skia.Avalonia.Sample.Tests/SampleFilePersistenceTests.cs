using System.IO;
using ProEdit.Documents;
using ProEdit.OpenXml;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 存储接口替身使用真实文件流和 DOCX 读写，验证保存目标切换而不弹系统对话框。
public sealed class SampleFilePersistenceTests
{
    [Fact]
    public async Task SaveReusesTargetSaveAsSwitchesTargetAndResetStartsFresh()
    {
        using var files = new Storage();
        var first = files.Create("first.docx");
        var second = files.Create("second.docx");
        var service = new SamplePlatformService(() => null, files);
        files.NextSave = first;
        Assert.True(await service.SaveAsync(DocumentWith("首次"), false));
        Assert.Equal(1, files.SaveDialogs);
        Assert.Equal("first.docx", service.CurrentDocumentName);
        Assert.True(await service.SaveAsync(DocumentWith("再次"), false));
        Assert.Equal(1, files.SaveDialogs);
        Assert.Equal("再次", first.ReadText());
        files.NextSave = second;
        Assert.True(await service.SaveAsync(DocumentWith("新位置"), true));
        Assert.Equal(2, files.SaveDialogs);
        Assert.True(first.Disposed);
        Assert.Equal("second.docx", service.CurrentDocumentName);
        Assert.True(await service.SaveAsync(DocumentWith("新位置再次"), false));
        Assert.Equal("再次", first.ReadText());
        Assert.Equal("新位置再次", second.ReadText());
        service.ResetSaveTarget();
        Assert.True(second.Disposed);
        Assert.Null(service.CurrentDocumentName);
        files.NextSave = null;
        Assert.False(await service.SaveAsync(DocumentWith("取消"), false));
        Assert.Equal(3, files.SaveDialogs);
    }

    [Fact]
    public async Task OpenSetsTargetButCancelledOrFailedSaveAsAndExportDoNotReplaceIt()
    {
        using var files = new Storage();
        var original = files.Create("original.docx");
        original.WriteDocument(DocumentWith("导入"));
        var export = files.Create("export.docx");
        var failing = files.Create("failed.docx");
        var service = new SamplePlatformService(() => null, files);
        files.NextOpen = original;
        var document = await service.ImportAsync();
        Assert.NotNull(document);
        Assert.False(original.Disposed);
        Assert.Equal("original.docx", service.CurrentDocumentName);
        files.NextSave = null;
        Assert.False(await service.SaveAsync(DocumentWith("取消另存为"), true));
        files.NextSave = failing;
        failing.FailWrite = true;
        await Assert.ThrowsAsync<IOException>(() => service.SaveAsync(document, true));
        Assert.True(failing.Disposed);
        files.NextSave = export;
        Assert.True(await service.ExportAsync(DocumentWith("仅导出")));
        Assert.Equal("仅导出", export.ReadText());
        Assert.True(await service.SaveAsync(DocumentWith("原文件已更新"), false));
        Assert.Equal("原文件已更新", original.ReadText());
        Assert.Equal("仅导出", export.ReadText());
        // 导入取消或格式错误也不能丢掉原来的保存目标。
        files.NextOpen = null;
        Assert.Null(await service.ImportAsync());
        files.NextOpen = files.Create("invalid.docx");
        await Assert.ThrowsAnyAsync<Exception>(() => service.ImportAsync());
        Assert.True(await service.SaveAsync(DocumentWith("仍是原目标"), false));
        Assert.Equal("仍是原目标", original.ReadText());
        service.ResetSaveTarget();
    }

    private static Document DocumentWith(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock(text);
        paragraph.Properties.Alignment = ParagraphAlignment.Center;
        document.Blocks.Add(paragraph);
        // 一并验证保存与重开保留表格内容和边框，覆盖现有编辑器的重要格式。
        var cell = new TableCell(new[] { new ParagraphBlock("表格内容") });
        var table = new TableBlock(new[] { new TableRow(new[] { cell }) });
        table.Properties.Borders.Top = new BorderLine { Thickness = 2f };
        document.Blocks.Add(table);
        return document;
    }

    private sealed class FileItem(string path) : ISampleDocumentFile
    {
        public bool Disposed { get; private set; }
        public bool FailWrite { get; set; }
        public string Name => System.IO.Path.GetFileName(path);
        public Task<Stream> OpenReadAsync() => Task.FromResult<Stream>(File.OpenRead(path));
        public Task<Stream> OpenWriteAsync() => FailWrite ? throw new IOException("测试拒绝写入") : Task.FromResult<Stream>(File.Open(path, FileMode.OpenOrCreate, FileAccess.Write));
        public void Dispose() => Disposed = true;
        public void WriteDocument(Document document) { using var stream = File.Create(path); new DocxExporter().Save(document, stream); }
        public string ReadText()
        {
            using var stream = File.OpenRead(path);
            var document = new DocxImporter().Load(stream);
            Assert.Equal(ParagraphAlignment.Center, document.GetParagraph(0).Properties.Alignment);
            var table = Assert.Single(document.Blocks.OfType<TableBlock>());
            Assert.Equal("表格内容", ProEdit.Editing.DocumentEditHelpers.GetParagraphText(table.Rows[0].Cells[0].Paragraphs[0]));
            Assert.Equal(2f, table.Properties.Borders.Top!.Thickness);
            return ProEdit.Editing.DocumentEditHelpers.GetParagraphText(document.GetParagraph(0));
        }
    }

    private sealed class Storage : ISampleDocumentStorage, IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proedit-save-" + Guid.NewGuid().ToString("N"));
        public FileItem? NextOpen { get; set; }
        public FileItem? NextSave { get; set; }
        public int SaveDialogs { get; private set; }
        public FileItem Create(string name)
        {
            Directory.CreateDirectory(_directory);
            var path = System.IO.Path.Combine(_directory, name);
            File.WriteAllBytes(path, Array.Empty<byte>());
            return new FileItem(path);
        }
        public Task<ISampleDocumentFile?> PickOpenAsync() => Task.FromResult<ISampleDocumentFile?>(NextOpen);
        public Task<ISampleDocumentFile?> PickSaveAsync(string suggestedName, string title)
        { SaveDialogs++; return Task.FromResult<ISampleDocumentFile?>(NextSave); }
        public void Dispose()
        {
            // 删除前校验绝对路径仍位于本测试专用的临时目录中。
            var fullPath = System.IO.Path.GetFullPath(_directory);
            var temporaryRoot = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath());
            Assert.StartsWith(temporaryRoot, fullPath, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith("proedit-save-", System.IO.Path.GetFileName(fullPath));
            if (Directory.Exists(fullPath)) Directory.Delete(fullPath, true);
        }
    }
}
