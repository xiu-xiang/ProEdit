using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using ProEdit.Documents;
using ProEdit.OpenXml;
using ProEdit.Editing;
using SkiaSharp;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

/// <summary>通过 Avalonia 存储提供器实现跨平台文件操作。</summary>
public sealed class SamplePlatformService(Func<TopLevel?> owner, ISampleDocumentStorage storage) : ISamplePlatformService
{
    // 使用跨平台数据格式，DOCX 保留完整文档模型，HTML 供其他编辑器读取。
    private static readonly DataFormat<byte[]> DocxFormat = DataFormat.CreateBytesPlatformFormat("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
    private static readonly DataFormat<byte[]> DocxMacFormat = DataFormat.CreateBytesPlatformFormat("org.openxmlformats.wordprocessingml.document");
    private static readonly DataFormat<byte[]> DocxWindowsFormat = DataFormat.CreateBytesPlatformFormat("Office Open XML");
    private static readonly DataFormat<string> HtmlFormat = DataFormat.CreateStringPlatformFormat("text/html");
    private static readonly DataFormat<string> RtfFormat = DataFormat.CreateStringPlatformFormat("text/rtf");
    private static readonly DataFormat<string> HtmlWindowsFormat = DataFormat.CreateStringPlatformFormat("HTML Format");
    private static readonly DataFormat<string> RtfWindowsFormat = DataFormat.CreateStringPlatformFormat("Rich Text Format");
    private ISampleDocumentFile? _currentFile;
    /// <inheritdoc />
    public string? CurrentDocumentName => _currentFile?.Name;

    // 使用流访问文件，兼容非本地路径的存储提供器。
    private TopLevel Owner => owner() ?? throw new InvalidOperationException("窗口尚未就绪。");

    /// <inheritdoc />
    public async Task<Document?> ImportAsync()
    {
        var file = await storage.PickOpenAsync();
        if (file is null) return null;
        try
        {
            await using var source = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            await source.CopyToAsync(buffer);
            buffer.Position = 0;
            var document = await Task.Run(() => new DocxImporter().Load(buffer));
            // 仅在导入成功后切换保存目标；取消或解析失败保留原目标。
            ResetSaveTarget();
            _currentFile = file;
            return document;
        }
        catch { file.Dispose(); throw; }
    }

    /// <inheritdoc />
    public async Task<bool> ExportAsync(Document document)
    {
        using var file = await storage.PickSaveAsync("文档.docx", "导出 Word 文档");
        if (file is null) return false;
        await WriteDocumentAsync(file, document);
        return true;
    }

    /// <inheritdoc />
    public async Task<bool> SaveAsync(Document document, bool saveAs)
    {
        // 另存为成功后才替换目标；取消、写入失败都不丢失原目标。
        if (!saveAs && _currentFile is not null)
        {
            await WriteDocumentAsync(_currentFile, document);
            return true;
        }
        var file = await storage.PickSaveAsync(_currentFile?.Name ?? "文档.docx", "保存 Word 文档");
        if (file is null) return false;
        try { await WriteDocumentAsync(file, document); }
        catch { file.Dispose(); throw; }
        ResetSaveTarget();
        _currentFile = file;
        return true;
    }

    /// <inheritdoc />
    public void ResetSaveTarget()
    {
        _currentFile?.Dispose();
        _currentFile = null;
    }

    private static async Task WriteDocumentAsync(ISampleDocumentFile file, Document document)
    {
        // 先完成序列化，避免格式转换失败时提前清空目标文件。
        using var buffer = new MemoryStream();
        await Task.Run(() => new DocxExporter().Save(document, buffer));
        buffer.Position = 0;
        await using var target = await file.OpenWriteAsync();
        if (target.CanSeek) target.SetLength(0);
        await buffer.CopyToAsync(target);
    }

    /// <inheritdoc />
    public async Task<EditorImageInsertRequest?> PickImageAsync()
    {
        using var file = await storage.PickImageAsync();
        if (file is null) return null;
        await using var stream = await file.OpenReadAsync();
        using var buffer = new MemoryStream();
        // 限制压缩文件大小，解码前检查像素数，避免图片耗尽编辑器内存。
        var chunk = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + count > 32 * 1024 * 1024) throw new InvalidOperationException("图片文件不能超过 32 MB。");
            await buffer.WriteAsync(chunk.AsMemory(0, count));
        }
        var bytes = buffer.ToArray();
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 40_000_000)
            throw new InvalidOperationException("图片无效或像素数超过 4000 万。");
        var contentType = codec.EncodedFormat switch
        {
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            _ => throw new InvalidOperationException("目前支持 PNG 和 JPEG 图片。")
        };
        // 插入时保持长宽比，并限制初始尺寸以适应普通文档页面。
        var scale = MathF.Min(1f, MathF.Min(480f / codec.Info.Width, 640f / codec.Info.Height));
        return new EditorImageInsertRequest(bytes, codec.Info.Width * scale, codec.Info.Height * scale, contentType);
    }

    /// <inheritdoc />
    public async Task<string?> ReadTextAsync() => await (Owner.Clipboard ?? throw new InvalidOperationException("剪贴板不可用。")).TryGetTextAsync();
    /// <inheritdoc />
    public async Task WriteTextAsync(string text) => await (Owner.Clipboard ?? throw new InvalidOperationException("剪贴板不可用。")).SetTextAsync(text);

    /// <inheritdoc />
    public async Task WriteContentAsync(ClipboardContent content)
    {
        var clipboard = Owner.Clipboard ?? throw new InvalidOperationException("剪贴板不可用。");
        var document = ClipboardDocumentConverter.ToDocument(content);
        using var buffer = new MemoryStream();
        new DocxExporter().Save(document, buffer);
        var bytes = buffer.ToArray();
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, ClipboardPlainTextSerializer.ToPlainText(content));
        item.Set(DocxFormat, bytes);
        item.Set(DocxMacFormat, bytes);
        item.Set(DocxWindowsFormat, bytes);
        var html = ClipboardHtmlSerializer.ToHtml(document);
        var rtf = ClipboardRtfSerializer.ToRtf(document);
        item.Set(HtmlFormat, html);
        item.Set(HtmlWindowsFormat, ClipboardHtmlSerializer.ToClipboardHtml(html));
        item.Set(RtfFormat, rtf);
        item.Set(RtfWindowsFormat, rtf);
        var transfer = new DataTransfer();
        transfer.Add(item);
        // 等待系统确认写入，调用方随后才能删除原文；异常应传回界面。
        await clipboard.SetDataAsync(transfer);
    }

    /// <inheritdoc />
    public async Task<ClipboardContent?> ReadContentAsync()
    {
        var clipboard = Owner.Clipboard ?? throw new InvalidOperationException("剪贴板不可用。");
        using var transfer = await clipboard.TryGetDataAsync();
        if (transfer is null) return null;
        foreach (var item in transfer.Items)
        {
            foreach (var format in new[] { DocxFormat, DocxMacFormat, DocxWindowsFormat })
            {
                if (!item.Contains(format)) continue;
                if (await item.TryGetValueAsync(format) is not { Length: > 0 } bytes) continue;
                using var buffer = new MemoryStream(bytes, writable: false);
                return ClipboardDocumentConverter.FromDocument(new DocxImporter().Load(buffer));
            }
            foreach (var format in new[] { RtfFormat, RtfWindowsFormat })
                if (item.Contains(format) && await item.TryGetValueAsync(format) is { } rtf &&
                    ClipboardRtfSerializer.TryParse(rtf, out var rtfDocument))
                    return ClipboardDocumentConverter.FromDocument(rtfDocument);
            foreach (var format in new[] { HtmlFormat, HtmlWindowsFormat })
                if (item.Contains(format) && await item.TryGetValueAsync(format) is { } html &&
                    ClipboardHtmlSerializer.TryParse(html, out var htmlDocument))
                    return ClipboardDocumentConverter.FromDocument(htmlDocument);
        }
        return null;
    }
}
