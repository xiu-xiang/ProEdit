using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

public sealed class EditorFindReplaceService : IFindReplaceService
{
    private readonly IEditorMutableSession _session;
    private readonly IEditorDocumentState? _documentState;
    private EditorFindQuery? _lastFindQuery;
    private EditorReplaceQuery? _lastReplaceQuery;

    public EditorFindReplaceService(IEditorMutableSession session, IEditorDocumentState? documentState = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _documentState = documentState;
    }

    public bool IsAvailable => _session.Document.ParagraphCount > 0;

    /// <summary>当前文档修订号；未注入文档状态时为 null。</summary>
    public long? CurrentRevision => _documentState?.Revision;

    public bool TryFindNext(EditorFindQuery query, out EditorFindResult result)
    {
        return TryFindNextCore(query, null, out result);
    }

    /// <summary>带版本守卫的查找：文档版本变化后旧查询不再改写选区。</summary>
    public bool TryFindNext(EditorFindQuery query, long expectedRevision, out EditorFindResult result)
    {
        return TryFindNextCore(query, expectedRevision, out result);
    }

    public bool TryReplaceNext(EditorReplaceQuery query, out EditorFindResult result)
    {
        return TryReplaceNextCore(query, null, out result);
    }

    /// <summary>带版本守卫的单次替换：文档版本变化后旧查询不再写入文档。</summary>
    public bool TryReplaceNext(EditorReplaceQuery query, long expectedRevision, out EditorFindResult result)
    {
        return TryReplaceNextCore(query, expectedRevision, out result);
    }

    public int ReplaceAll(EditorReplaceQuery query)
    {
        return ReplaceAll(query, null);
    }

    /// <summary>
    /// 全部替换：先在当前快照收集匹配，确认版本未变化后按段落内逆序写入。
    /// expectedRevision 过期时返回 0，且不修改文档。
    /// </summary>
    public int ReplaceAll(EditorReplaceQuery query, long? expectedRevision)
    {
        if (!IsRevisionCurrent(expectedRevision))
        {
            return 0;
        }

        if (!TryResolveReplaceQuery(query, out var resolved))
        {
            return 0;
        }

        // 空串不参与替换，避免零宽匹配导致死循环。
        if (resolved.Text.Length == 0)
        {
            return 0;
        }

        // 跨段落替换会改变段落索引，复杂跨结构范围明确禁止。
        if (ContainsLineBreak(resolved.Replacement))
        {
            return 0;
        }

        _lastReplaceQuery = resolved;

        var revisionBeforeSnapshot = _documentState?.Revision;
        var matches = CollectMatches(resolved);
        if (matches.Count == 0)
        {
            return 0;
        }

        // 快照收集期间文档被外部修改时放弃整批替换，避免半批修改。
        if (_documentState is not null && _documentState.Revision != revisionBeforeSnapshot)
        {
            return 0;
        }

        var replaced = 0;
        // 容器内逆序替换：段内偏移只减不增，前面尚未处理的匹配不会失效。
        for (var index = matches.Count - 1; index >= 0; index--)
        {
            ApplyReplacement(matches[index], resolved);
            replaced++;
        }

        return replaced;
    }

    private bool TryFindNextCore(EditorFindQuery query, long? expectedRevision, out EditorFindResult result)
    {
        if (!IsRevisionCurrent(expectedRevision))
        {
            result = default;
            return false;
        }

        if (!TryResolveFindQuery(query, out var resolved))
        {
            result = default;
            return false;
        }

        _lastFindQuery = resolved;
        if (!TryFindRange(resolved, out var range))
        {
            result = default;
            return false;
        }

        _session.SetSelection(range);
        result = new EditorFindResult(true, range);
        return true;
    }

    private bool TryReplaceNextCore(EditorReplaceQuery query, long? expectedRevision, out EditorFindResult result)
    {
        if (!IsRevisionCurrent(expectedRevision))
        {
            result = default;
            return false;
        }

        if (!TryResolveReplaceQuery(query, out var resolved))
        {
            result = default;
            return false;
        }

        _lastReplaceQuery = resolved;
        var findQuery = new EditorFindQuery(resolved.Text, resolved.MatchCase, resolved.WholeWord, resolved.Wrap);
        if (!TryFindRange(findQuery, out var range))
        {
            result = default;
            return false;
        }

        _session.SetSelection(range);
        ApplyReplacement(new MatchSpan(range.Start.ParagraphIndex, range.Start.Offset), resolved);
        result = new EditorFindResult(true, range);
        return true;
    }

    /// <summary>有期望版本时必须能验证版本；无法验证按过期处理，避免误写。</summary>
    private bool IsRevisionCurrent(long? expectedRevision)
    {
        if (!expectedRevision.HasValue)
        {
            return true;
        }

        return _documentState is not null && _documentState.Revision == expectedRevision.Value;
    }

    /// <summary>按段落收集全部匹配，升序返回；同段内不重叠。</summary>
    private List<MatchSpan> CollectMatches(EditorReplaceQuery query)
    {
        var matches = new List<MatchSpan>();
        var comparison = query.MatchCase ? StringComparison.CurrentCulture : StringComparison.CurrentCultureIgnoreCase;
        var paragraphCount = _session.Document.ParagraphCount;
        for (var paragraphIndex = 0; paragraphIndex < paragraphCount; paragraphIndex++)
        {
            var paragraph = _session.Document.GetParagraph(paragraphIndex);
            var text = DocumentEditHelpers.GetParagraphText(paragraph);
            if (text.Length < query.Text.Length)
            {
                continue;
            }

            var searchIndex = 0;
            var maxStart = text.Length - query.Text.Length;
            while (searchIndex <= maxStart)
            {
                var found = text.IndexOf(query.Text, searchIndex, text.Length - searchIndex, comparison);
                if (found < 0)
                {
                    break;
                }

                if (!query.WholeWord || IsWholeWord(text.AsSpan(), found, query.Text.Length))
                {
                    matches.Add(new MatchSpan(paragraphIndex, found));
                    // 同段匹配不重叠，步进至少为 1（查询已保证非空）。
                    searchIndex = found + query.Text.Length;
                }
                else
                {
                    searchIndex = found + 1;
                }
            }
        }

        return matches;
    }

    private void ApplyReplacement(MatchSpan match, EditorReplaceQuery query)
    {
        _session.SetSelection(new TextRange(
            new TextPosition(match.ParagraphIndex, match.Offset),
            new TextPosition(match.ParagraphIndex, match.Offset + query.Text.Length)));

        if (query.Replacement.Length == 0)
        {
            // 会话的 InsertText 对空串是空操作，删除场景改用 Backspace 删除选区。
            _session.Backspace();
            return;
        }

        _session.InsertText(query.Replacement);
    }

    private static bool ContainsLineBreak(string text)
    {
        return text.AsSpan().IndexOfAny('\r', '\n') >= 0;
    }

    private bool TryResolveFindQuery(EditorFindQuery query, out EditorFindQuery resolved)
    {
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            resolved = query;
            return true;
        }

        if (TryGetSelectionText(out var selectionText))
        {
            resolved = new EditorFindQuery(selectionText, query.MatchCase, query.WholeWord, query.Wrap);
            return true;
        }

        if (_lastFindQuery.HasValue && !string.IsNullOrWhiteSpace(_lastFindQuery.Value.Text))
        {
            resolved = _lastFindQuery.Value;
            return true;
        }

        resolved = default;
        return false;
    }

    private bool TryResolveReplaceQuery(EditorReplaceQuery query, out EditorReplaceQuery resolved)
    {
        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            resolved = query;
            return true;
        }

        if (_lastReplaceQuery.HasValue && !string.IsNullOrWhiteSpace(_lastReplaceQuery.Value.Text))
        {
            resolved = _lastReplaceQuery.Value;
            return true;
        }

        resolved = default;
        return false;
    }

    private bool TryGetSelectionText(out string text)
    {
        var selection = _session.Selection.Normalize();
        if (selection.IsEmpty)
        {
            text = string.Empty;
            return false;
        }

        if (selection.Start.ParagraphIndex != selection.End.ParagraphIndex)
        {
            text = string.Empty;
            return false;
        }

        var paragraph = _session.Document.GetParagraph(selection.Start.ParagraphIndex);
        var paragraphText = DocumentEditHelpers.GetParagraphText(paragraph);
        var start = Math.Clamp(selection.Start.Offset, 0, paragraphText.Length);
        var end = Math.Clamp(selection.End.Offset, 0, paragraphText.Length);
        if (end <= start)
        {
            text = string.Empty;
            return false;
        }

        text = paragraphText.Substring(start, end - start);
        return !string.IsNullOrWhiteSpace(text);
    }

    private bool TryFindRange(EditorFindQuery query, out TextRange range)
    {
        range = default;
        if (_session.Document.ParagraphCount == 0)
        {
            return false;
        }

        var selection = _session.Selection.Normalize();
        var start = selection.IsEmpty ? selection.Start : selection.End;
        if (TryFindForward(query, start, null, out range))
        {
            return true;
        }

        if (!query.Wrap)
        {
            return false;
        }

        var wrapStop = start;
        if (wrapStop.ParagraphIndex <= 0 && wrapStop.Offset <= 0)
        {
            return false;
        }

        return TryFindForward(query, new TextPosition(0, 0), wrapStop, out range);
    }

    private bool TryFindForward(EditorFindQuery query, TextPosition start, TextPosition? stop, out TextRange range)
    {
        range = default;
        if (string.IsNullOrEmpty(query.Text))
        {
            return false;
        }

        var paragraphCount = _session.Document.ParagraphCount;
        if (paragraphCount == 0)
        {
            return false;
        }

        var startIndex = Math.Clamp(start.ParagraphIndex, 0, paragraphCount - 1);
        var stopIndex = stop.HasValue ? Math.Clamp(stop.Value.ParagraphIndex, 0, paragraphCount - 1) : paragraphCount - 1;
        if (startIndex > stopIndex)
        {
            return false;
        }

        var comparison = query.MatchCase ? StringComparison.CurrentCulture : StringComparison.CurrentCultureIgnoreCase;
        for (var i = startIndex; i <= stopIndex; i++)
        {
            var paragraph = _session.Document.GetParagraph(i);
            var text = DocumentEditHelpers.GetParagraphText(paragraph);
            if (text.Length == 0)
            {
                continue;
            }

            var startOffset = i == startIndex ? Math.Clamp(start.Offset, 0, text.Length) : 0;
            var endOffset = text.Length;
            if (stop.HasValue && i == stopIndex)
            {
                endOffset = Math.Clamp(stop.Value.Offset, 0, text.Length);
            }

            if (!TryFindInParagraph(text, startOffset, endOffset, query.Text, comparison, query.WholeWord, out var index))
            {
                continue;
            }

            range = new TextRange(new TextPosition(i, index), new TextPosition(i, index + query.Text.Length));
            return true;
        }

        return false;
    }

    private static bool TryFindInParagraph(
        string text,
        int startOffset,
        int endOffset,
        string needle,
        StringComparison comparison,
        bool wholeWord,
        out int index)
    {
        index = -1;
        if (startOffset >= endOffset || string.IsNullOrEmpty(needle))
        {
            return false;
        }

        var maxStart = endOffset - needle.Length;
        if (maxStart < startOffset)
        {
            return false;
        }

        var searchIndex = startOffset;
        while (searchIndex <= maxStart)
        {
            var found = text.IndexOf(needle, searchIndex, endOffset - searchIndex, comparison);
            if (found < 0)
            {
                return false;
            }

            if (!wholeWord || IsWholeWord(text.AsSpan(), found, needle.Length))
            {
                index = found;
                return true;
            }

            searchIndex = found + 1;
        }

        return false;
    }

    private static bool IsWholeWord(ReadOnlySpan<char> text, int index, int length)
    {
        if (index < 0 || index + length > text.Length)
        {
            return false;
        }

        if (index > 0 && IsWordChar(text[index - 1]))
        {
            return false;
        }

        var endIndex = index + length;
        if (endIndex < text.Length && IsWordChar(text[endIndex]))
        {
            return false;
        }

        return true;
    }

    private static bool IsWordChar(char value)
    {
        return char.IsLetterOrDigit(value) || value == '\'';
    }

    private readonly record struct MatchSpan(int ParagraphIndex, int Offset);
}
