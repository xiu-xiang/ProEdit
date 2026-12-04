using System.IO;
using Avalonia.Input;
using Avalonia.Input.Platform;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// Avalonia 平台剪贴板适配。对外提供真正的异步读写（<see cref="IPlatformClipboard"/>），
/// 同时保留同步 <see cref="IClipboardService"/> 作为已读取内容的兼容适配。
/// </summary>
public sealed class AvaloniaClipboardService : IClipboardService, IClipboardWriteResult, IPlatformClipboard
{
    private static readonly DataFormat<string> HtmlFormat = DataFormat.CreateStringPlatformFormat("text/html");
    private static readonly DataFormat<string> HtmlWindowsFormat = DataFormat.CreateStringPlatformFormat("HTML Format");
    private static readonly DataFormat<string> RtfFormat = DataFormat.CreateStringPlatformFormat("text/rtf");
    private static readonly DataFormat<string> RtfWindowsFormat = DataFormat.CreateStringPlatformFormat("Rich Text Format");
    private static readonly DataFormat<byte[]> OoxmlFormat = DataFormat.CreateBytesPlatformFormat("application/vnd.openxmlformats-officedocument.wordprocessingml.document");
    private static readonly DataFormat<byte[]> OoxmlUtiFormat = DataFormat.CreateBytesPlatformFormat("org.openxmlformats.wordprocessingml.document");
    private static readonly DataFormat<byte[]> OoxmlWindowsFormat = DataFormat.CreateBytesPlatformFormat("Office Open XML");
    private static readonly IReadOnlyList<string> DefaultFormats = new[]
    {
        "text/plain",
        "text/html",
        "text/rtf",
        "HTML Format",
        "Rich Text Format",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "org.openxmlformats.wordprocessingml.document",
        "Office Open XML"
    };
    private readonly Func<IClipboard?> _clipboardProvider;
    private readonly Func<bool>? _canCopyEvaluator;
    private readonly Func<bool>? _canCutEvaluator;
    private readonly Func<bool>? _canPasteEvaluator;
    private readonly IReadOnlyList<string> _formats;

    public AvaloniaClipboardService(
        Func<IClipboard?> clipboardProvider,
        Func<bool>? canCopyEvaluator = null,
        Func<bool>? canCutEvaluator = null,
        Func<bool>? canPasteEvaluator = null,
        IReadOnlyList<string>? supportedFormats = null)
    {
        _clipboardProvider = clipboardProvider ?? throw new ArgumentNullException(nameof(clipboardProvider));
        _canCopyEvaluator = canCopyEvaluator;
        _canCutEvaluator = canCutEvaluator;
        _canPasteEvaluator = canPasteEvaluator;
        _formats = supportedFormats ?? DefaultFormats;
    }

    public bool CanCopy => _canCopyEvaluator?.Invoke() ?? true;

    public bool CanCut => _canCutEvaluator?.Invoke() ?? CanCopy;

    // 状态查询不访问系统剪贴板；实际点击时读取并在失败时给出空结果。
    public bool CanPaste => _canPasteEvaluator?.Invoke() ?? true;

    /// <inheritdoc />
    public bool LastWriteFailed { get; private set; }

    public IReadOnlyList<string> SupportedFormats => _formats;

    /// <inheritdoc />
    public async ValueTask<string?> ReadTextAsync(CancellationToken token = default)
    {
        var clipboard = _clipboardProvider();
        if (clipboard is null)
        {
            return null;
        }

        try
        {
            var result = await clipboard.TryGetTextAsync().ConfigureAwait(false);
            return string.IsNullOrEmpty(result) ? null : result;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async ValueTask<bool> WriteTextAsync(string text, CancellationToken token = default)
    {
        LastWriteFailed = false;
        var clipboard = _clipboardProvider();
        if (clipboard is null)
        {
            LastWriteFailed = true;
            return false;
        }

        try
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(false);
            return true;
        }
        catch
        {
            LastWriteFailed = true;
            return false;
        }
    }

    /// <inheritdoc />
    public async ValueTask<ClipboardContent?> ReadContentAsync(CancellationToken token = default)
    {
        var clipboard = _clipboardProvider();
        if (clipboard is null)
        {
            return null;
        }

        try
        {
            using var dataTransfer = await clipboard.TryGetDataAsync().ConfigureAwait(false);
            if (dataTransfer is not null)
            {
                var ooxml = await TryReadOpenXmlAsync(dataTransfer).ConfigureAwait(false);
                if (ooxml is { Length: > 0 } && TryParseOpenXml(ooxml, out var content))
                {
                    return content;
                }

                var rtf = await TryReadStringAsync(dataTransfer, RtfFormat).ConfigureAwait(false)
                          ?? await TryReadStringAsync(dataTransfer, RtfWindowsFormat).ConfigureAwait(false);
                if (rtf is not null && ClipboardRtfSerializer.TryParse(rtf, out var rtfDocument))
                {
                    return ClipboardDocumentConverter.FromDocument(rtfDocument);
                }

                var html = await TryReadStringAsync(dataTransfer, HtmlFormat).ConfigureAwait(false)
                           ?? await TryReadStringAsync(dataTransfer, HtmlWindowsFormat).ConfigureAwait(false);
                if (html is not null && ClipboardHtmlSerializer.TryParse(html, out var htmlDocument))
                {
                    return ClipboardDocumentConverter.FromDocument(htmlDocument);
                }
            }
        }
        catch
        {
        }

        var text = await ReadTextAsync(token).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(text))
        {
            return ClipboardDocumentConverter.FromDocument(ClipboardPlainTextSerializer.ToDocument(text));
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask<bool> WriteContentAsync(ClipboardContent content, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        LastWriteFailed = false;
        var clipboard = _clipboardProvider();
        if (clipboard is null)
        {
            LastWriteFailed = true;
            return false;
        }

        try
        {
            var dataTransfer = BuildDataTransfer(content);
            await clipboard.SetDataAsync(dataTransfer).ConfigureAwait(false);
            return true;
        }
        catch
        {
            LastWriteFailed = true;
            return false;
        }
    }

    public bool TryGetText(out string text)
    {
        var result = ReadTextAsync().AsTask().GetAwaiter().GetResult();
        text = result ?? string.Empty;
        return !string.IsNullOrEmpty(result);
    }

    public void SetText(string text)
    {
        WriteTextAsync(text).AsTask().GetAwaiter().GetResult();
    }

    public bool TryGetContent(out ClipboardContent content)
    {
        var result = ReadContentAsync().AsTask().GetAwaiter().GetResult();
        content = result ?? ClipboardContent.Empty();
        return result is not null;
    }

    public void SetContent(ClipboardContent content)
    {
        WriteContentAsync(content).AsTask().GetAwaiter().GetResult();
    }

    private static DataTransfer BuildDataTransfer(ClipboardContent content)
    {
        var document = ClipboardDocumentConverter.ToDocument(content);
        var plainText = ClipboardPlainTextSerializer.ToPlainText(content);

        var item = new DataTransferItem();
        if (!string.IsNullOrEmpty(plainText))
        {
            item.Set(DataFormat.Text, plainText);
        }

        var html = ClipboardHtmlSerializer.ToHtml(document);
        if (!string.IsNullOrEmpty(html))
        {
            item.Set(HtmlFormat, html);
            item.Set(HtmlWindowsFormat, ClipboardHtmlSerializer.ToClipboardHtml(html));
        }

        var rtf = ClipboardRtfSerializer.ToRtf(document);
        if (!string.IsNullOrEmpty(rtf))
        {
            item.Set(RtfFormat, rtf);
            item.Set(RtfWindowsFormat, rtf);
        }

        var ooxml = TryBuildOpenXml(document);
        if (ooxml is { Length: > 0 })
        {
            item.Set(OoxmlFormat, ooxml);
            item.Set(OoxmlUtiFormat, ooxml);
            item.Set(OoxmlWindowsFormat, ooxml);
        }

        var dataTransfer = new DataTransfer();
        dataTransfer.Add(item);
        return dataTransfer;
    }

    private static async ValueTask<string?> TryReadStringAsync(IAsyncDataTransfer dataTransfer, DataFormat<string> format)
    {
        foreach (var item in dataTransfer.Items)
        {
            if (!item.Contains(format))
            {
                continue;
            }

            var result = await item.TryGetValueAsync(format).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(result))
            {
                return result;
            }
        }

        return null;
    }

    private static async ValueTask<byte[]?> TryReadOpenXmlAsync(IAsyncDataTransfer dataTransfer)
    {
        return await TryReadBytesAsync(dataTransfer, OoxmlFormat).ConfigureAwait(false)
               ?? await TryReadBytesAsync(dataTransfer, OoxmlUtiFormat).ConfigureAwait(false)
               ?? await TryReadBytesAsync(dataTransfer, OoxmlWindowsFormat).ConfigureAwait(false);
    }

    private static async ValueTask<byte[]?> TryReadBytesAsync(IAsyncDataTransfer dataTransfer, DataFormat<byte[]> format)
    {
        foreach (var item in dataTransfer.Items)
        {
            if (!item.Contains(format))
            {
                continue;
            }

            var result = await item.TryGetValueAsync(format).ConfigureAwait(false);
            if (result is { Length: > 0 })
            {
                return result;
            }
        }

        return null;
    }

    private static byte[]? TryBuildOpenXml(Document document)
    {
        try
        {
            using var stream = new MemoryStream();
            var exporter = new DocxExporter();
            exporter.Save(document, stream);
            return stream.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static bool TryParseOpenXml(byte[] data, out ClipboardContent content)
    {
        content = ClipboardContent.Empty();
        try
        {
            using var stream = new MemoryStream(data);
            var importer = new DocxImporter();
            var document = importer.Load(stream);
            content = ClipboardDocumentConverter.FromDocument(document);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
