using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Language;

/// <summary>一次翻译预览：保存源文本、译文、原始范围以及捕获时的文档版本。</summary>
public sealed class TranslationPreview
{
    public Guid PreviewId { get; init; } = Guid.NewGuid();

    public string SourceText { get; init; } = string.Empty;

    public string TranslatedText { get; init; } = string.Empty;

    public TextRange Range { get; init; }

    public string? SourceLanguage { get; init; }

    public string TargetLanguage { get; init; } = string.Empty;

    public int DocumentStateId { get; init; }

    public long DocumentVersion { get; init; }
}

/// <summary>翻译预览创建结果。</summary>
public sealed record TranslationPreviewResult(
    bool Succeeded,
    TranslationPreview? Preview,
    TranslationFailure Failure,
    string? ErrorMessage);

/// <summary>翻译应用结果；过期版本、空预览等失败不会修改文档。</summary>
public sealed record TranslationApplyResult(bool Succeeded, TranslationFailure Failure, string? ErrorMessage);

/// <summary>
/// 翻译编排服务：提交前捕获选区文本与文档版本，返回译文预览；只有用户应用且文档版本未过期时才替换选区。
/// 翻译服务失败/取消不会修改文档。
/// </summary>
public sealed class DocumentTranslationService
{
    public async ValueTask<TranslationPreviewResult> CreatePreviewAsync(
        IEditorMutableSession session,
        ITranslationService? service,
        string targetLanguage,
        string? sourceLanguage = null,
        IEditorDocumentState? documentState = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (service is null)
        {
            return Fail(TranslationFailure.Unavailable, "当前宿主未配置翻译服务，无法提交翻译。");
        }

        if (string.IsNullOrWhiteSpace(targetLanguage))
        {
            return Fail(TranslationFailure.InvalidRequest, "目标语言不能为空。");
        }

        var range = session.Selection.Normalize();
        if (range.IsEmpty)
        {
            return Fail(TranslationFailure.EmptySelection, "请先选择要翻译的文本。");
        }

        var text = ExtractText(session.Document, range);
        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail(TranslationFailure.EmptySelection, "所选范围没有可翻译的文本。");
        }

        var stateId = documentState?.ContentStateId ?? 0;
        var version = documentState?.Revision ?? 0;
        TranslationResult result;
        try
        {
            result = await service.TranslateAsync(
                new TranslationRequest(text, sourceLanguage, targetLanguage),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return Fail(TranslationFailure.Canceled, "翻译已取消，文档内容未修改。");
        }
        catch (Exception ex)
        {
            return Fail(TranslationFailure.ServiceFailed, "翻译服务发生错误，文档内容未修改：" + ex.Message);
        }

        if (!result.Succeeded)
        {
            var failure = result.Failure == TranslationFailure.None
                ? TranslationFailure.ServiceFailed
                : result.Failure;
            return Fail(failure, result.ErrorMessage ?? "翻译服务失败，文档内容未修改。");
        }

        if (string.IsNullOrWhiteSpace(result.TranslatedText))
        {
            return Fail(TranslationFailure.EmptyResult, "翻译服务返回空结果，文档内容未修改。");
        }

        var preview = new TranslationPreview
        {
            SourceText = text,
            TranslatedText = result.TranslatedText!,
            Range = range,
            SourceLanguage = sourceLanguage,
            TargetLanguage = targetLanguage.Trim(),
            DocumentStateId = stateId,
            DocumentVersion = version
        };
        return new TranslationPreviewResult(true, preview, TranslationFailure.None, null);
    }

    /// <summary>
    /// 应用翻译预览：先校验文档版本与预览捕获时一致；过期预览返回 StaleDocumentVersion 且不覆盖新输入。
    /// 在原范围上替换文本（插入逻辑继承选区首字符格式），由外层可撤销命令记录单一事务。
    /// </summary>
    public TranslationApplyResult ApplyPreview(
        IEditorMutableSession session,
        TranslationPreview? preview,
        IEditorDocumentState? documentState = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (preview is null)
        {
            return new TranslationApplyResult(false, TranslationFailure.InvalidRequest, "没有可应用的翻译预览。");
        }

        var stateId = documentState?.ContentStateId ?? 0;
        var version = documentState?.Revision ?? 0;
        if (preview.DocumentStateId != stateId || preview.DocumentVersion != version)
        {
            return new TranslationApplyResult(
                false,
                TranslationFailure.StaleDocumentVersion,
                "文档内容已发生变化，翻译预览已过期，未覆盖新输入。");
        }

        session.SetSelection(preview.Range.Normalize());
        session.InsertText(preview.TranslatedText.AsSpan());
        return new TranslationApplyResult(true, TranslationFailure.None, null);
    }

    private static TranslationPreviewResult Fail(TranslationFailure failure, string message)
    {
        return new TranslationPreviewResult(false, null, failure, message);
    }

    private static string ExtractText(Document document, TextRange range)
    {
        var normalized = range.Normalize();
        var start = normalized.Start;
        var end = normalized.End;
        if (start.ParagraphIndex == end.ParagraphIndex)
        {
            var paragraph = document.GetParagraph(start.ParagraphIndex);
            var text = DocumentEditHelpers.GetParagraphText(paragraph);
            var from = Math.Clamp(start.Offset, 0, text.Length);
            var to = Math.Clamp(end.Offset, from, text.Length);
            return text[from..to];
        }

        var builder = new System.Text.StringBuilder();
        for (var paragraphIndex = start.ParagraphIndex; paragraphIndex <= end.ParagraphIndex; paragraphIndex++)
        {
            var paragraphText = DocumentEditHelpers.GetParagraphText(document.GetParagraph(paragraphIndex));
            if (paragraphIndex > start.ParagraphIndex)
            {
                builder.Append('\n');
            }

            var from = paragraphIndex == start.ParagraphIndex ? Math.Clamp(start.Offset, 0, paragraphText.Length) : 0;
            var to = paragraphIndex == end.ParagraphIndex ? Math.Clamp(end.Offset, 0, paragraphText.Length) : paragraphText.Length;
            if (to > from)
            {
                builder.Append(paragraphText, from, to - from);
            }
        }

        return builder.ToString();
    }
}
