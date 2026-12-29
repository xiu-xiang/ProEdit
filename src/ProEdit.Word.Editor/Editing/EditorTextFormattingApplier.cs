using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.Editing;

internal sealed class EditorTextFormattingApplier
{
    private readonly IEditorMutableSession _session;
    private readonly ITextContainerNormalizer? _textNormalizer;

    public EditorTextFormattingApplier(IEditorMutableSession session, ITextContainerNormalizer? textNormalizer = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _textNormalizer = textNormalizer;
    }

    public bool Apply(Action<TextStyleProperties> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return ApplyInternal(apply, clearFormatting: false);
    }

    public bool ClearFormatting()
    {
        return ApplyInternal(static style => ClearStyle(style), clearFormatting: true);
    }

    private bool ApplyInternal(Action<TextStyleProperties> apply, bool clearFormatting)
    {
        var paragraphCount = _session.GetParagraphCountFast();
        if (paragraphCount == 0)
        {
            return false;
        }

        var selection = _session.Selection.Normalize();
        var trackChanges = !selection.IsEmpty && _session.Document.TrackChangesEnabled;
        var changed = false;
        if (_session.SelectedTableCells.Count > 0)
        {
            // 列选区按独立单元格范围修改，不能使用跨列的包围范围。
            foreach (var selected in _session.SelectionRanges)
            {
                var range = selected.Normalize();
                changed |= range.IsEmpty
                    ? ApplyToCaret(range.Start, apply, clearFormatting)
                    : ApplyToRange(range, apply, clearFormatting, trackChanges);
            }
        }
        else
        {
            changed = selection.IsEmpty
                ? ApplyToCaret(selection.Start, apply, clearFormatting)
                : ApplyToRange(selection, apply, clearFormatting, trackChanges);
        }

        if (changed)
        {
            _session.RefreshLayout();
        }

        return changed;
    }

    private bool ApplyToCaret(TextPosition caret, Action<TextStyleProperties> apply, bool clearFormatting)
    {
        var paragraphCount = _session.GetParagraphCountFast();
        if (paragraphCount == 0)
        {
            return false;
        }

        var caretParagraph = _session.GetParagraphFast(Math.Clamp(caret.ParagraphIndex, 0, paragraphCount - 1));
        if (DocumentEditHelpers.TryFindContentControlAtOffset(
                caretParagraph,
                Math.Clamp(caret.Offset, 0, DocumentEditHelpers.GetParagraphLength(caretParagraph)),
                out var lockedProperties)
            && DocumentEditHelpers.IsContentControlContentLocked(lockedProperties))
        {
            return false;
        }

        // 空选区格式化只记录待定输入属性，不改变已有文字。
        if (_session is IEditorTypingStyleSession typing
            && caret.ParagraphIndex == _session.Caret.ParagraphIndex
            && caret.Offset == _session.Caret.Offset)
        {
            return typing.ApplyTypingStyle(clearFormatting ? static style => ClearStyle(style) : apply);
        }

        var paragraphIndex = Math.Clamp(caret.ParagraphIndex, 0, paragraphCount - 1);
        var paragraph = _session.GetParagraphFast(paragraphIndex);
        EnsureParagraphInlines(paragraph);
        if (paragraph.Inlines.Count == 0)
        {
            return false;
        }

        var offset = Math.Clamp(caret.Offset, 0, DocumentEditHelpers.GetParagraphLength(paragraph));
        var position = 0;
        RunInline? target = null;

        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            var inlineStart = position;
            var inlineEnd = position + length;
            position = inlineEnd;

            if (inline is not RunInline run)
            {
                continue;
            }

            if (offset >= inlineStart && offset <= inlineEnd)
            {
                target = run;
                break;
            }

            target = run;
        }

        if (target is null)
        {
            return false;
        }

        if (clearFormatting)
        {
            target.Style = null;
            return true;
        }

        ApplyToRun(target, apply);
        return true;
    }

    private bool ApplyToRange(
        TextRange range,
        Action<TextStyleProperties> apply,
        bool clearFormatting,
        bool trackChanges)
    {
        var paragraphCount = _session.GetParagraphCountFast();
        var startIndex = Math.Clamp(range.Start.ParagraphIndex, 0, paragraphCount - 1);
        var endIndex = Math.Clamp(range.End.ParagraphIndex, 0, paragraphCount - 1);
        if (startIndex > endIndex)
        {
            (startIndex, endIndex) = (endIndex, startIndex);
        }

        var changed = false;
        for (var i = startIndex; i <= endIndex; i++)
        {
            var paragraph = _session.GetParagraphFast(i);
            var paragraphLength = DocumentEditHelpers.GetParagraphLength(paragraph);
            var startOffset = i == startIndex ? range.Start.Offset : 0;
            var endOffset = i == endIndex ? range.End.Offset : paragraphLength;

            startOffset = Math.Clamp(startOffset, 0, paragraphLength);
            endOffset = Math.Clamp(endOffset, 0, paragraphLength);
            if (startOffset >= endOffset)
            {
                continue;
            }

            if (DocumentEditHelpers.RangeIntersectsLockedContentControl(paragraph, startOffset, endOffset))
            {
                continue;
            }

            // 修改前记录原格式，拒绝格式修订时按段内偏移恢复。
            // 纯文本段落需先展开内联，否则无法捕获原 run 样式。
            EnsureParagraphInlines(paragraph);
            var snapshots = trackChanges ? CaptureRunFormats(paragraph, startOffset, endOffset) : null;
            var paragraphChanged = ApplyToParagraphRange(paragraph, startOffset, endOffset, apply, clearFormatting);
            if (paragraphChanged && trackChanges)
            {
                // 每段独立成一条格式修订，避免跨段快照的段落索引漂移。
                var revision = EditorRevisionHelper.CreateRevision(_session.Document, RevisionKind.FormatChange);
                if (revision is not null)
                {
                    if (snapshots is not null)
                    {
                        revision.FormatSnapshots.AddRange(snapshots);
                    }

                    paragraphChanged = DocumentEditHelpers.WrapRangeWithRevisionMarkers(paragraph, startOffset, endOffset, revision)
                                       || paragraphChanged;
                }
            }

            changed |= paragraphChanged;
        }

        return changed;
    }

    private static List<RevisionFormatSnapshot> CaptureRunFormats(
        ParagraphBlock paragraph,
        int startOffset,
        int endOffset)
    {
        var snapshots = new List<RevisionFormatSnapshot>();
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            var inlineStart = position;
            var inlineEnd = position + length;
            position = inlineEnd;
            if (inline is not RunInline run || inlineEnd <= startOffset || inlineStart >= endOffset)
            {
                continue;
            }

            var sliceStart = Math.Max(startOffset, inlineStart);
            var sliceEnd = Math.Min(endOffset, inlineEnd);
            if (sliceEnd <= sliceStart)
            {
                continue;
            }

            snapshots.Add(new RevisionFormatSnapshot
            {
                StartOffset = sliceStart,
                Length = sliceEnd - sliceStart,
                Style = run.Style?.Clone(),
                StyleId = run.StyleId
            });
        }

        return snapshots;
    }

    private bool ApplyToParagraphRange(
        ParagraphBlock paragraph,
        int startOffset,
        int endOffset,
        Action<TextStyleProperties> apply,
        bool clearFormatting)
    {
        EnsureParagraphInlines(paragraph);
        if (paragraph.Inlines.Count == 0)
        {
            return false;
        }

        var newInlines = new List<Inline>(paragraph.Inlines.Count + 2);
        var changed = false;
        var position = 0;

        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            var inlineStart = position;
            var inlineEnd = position + length;
            position = inlineEnd;

            if (inline is not RunInline run)
            {
                newInlines.Add(inline);
                continue;
            }

            if (inlineEnd <= startOffset || inlineStart >= endOffset)
            {
                newInlines.Add(run);
                continue;
            }

            var selectionStart = Math.Max(startOffset, inlineStart) - inlineStart;
            var selectionEnd = Math.Min(endOffset, inlineEnd) - inlineStart;

            if (selectionStart <= 0 && selectionEnd >= length)
            {
                if (clearFormatting)
                {
                    run.Style = null;
                }
                else
                {
                    ApplyToRun(run, apply);
                }

                newInlines.Add(run);
                changed = true;
                continue;
            }

            if (selectionStart > 0)
            {
                newInlines.Add(CloneRunSlice(run, 0, selectionStart));
            }

            if (selectionEnd > selectionStart)
            {
                var selected = CloneRunSlice(run, selectionStart, selectionEnd - selectionStart, apply, clearFormatting);
                newInlines.Add(selected);
                changed = true;
            }

            if (selectionEnd < length)
            {
                newInlines.Add(CloneRunSlice(run, selectionEnd, length - selectionEnd));
            }
        }

        if (changed)
        {
            paragraph.Inlines.Clear();
            paragraph.Inlines.AddRange(newInlines);
            MergeAdjacentRuns(paragraph);
        }

        return changed;
    }

    /// <summary>合并相邻且样式等价的 run，避免格式化产生碎片。</summary>
    private static void MergeAdjacentRuns(ParagraphBlock paragraph)
    {
        if (paragraph.Inlines.Count < 2)
        {
            return;
        }

        var merged = new List<Inline>(paragraph.Inlines.Count);
        foreach (var inline in paragraph.Inlines)
        {
            if (inline is RunInline current
                && merged.Count > 0
                && merged[^1] is RunInline previous
                && string.Equals(previous.StyleId, current.StyleId, StringComparison.Ordinal)
                && AreStylesEquivalent(previous.Style, current.Style))
            {
                previous.Text.Append(current.Text);
                continue;
            }

            merged.Add(inline);
        }

        if (merged.Count == paragraph.Inlines.Count)
        {
            return;
        }

        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(merged);
    }

    private static bool AreStylesEquivalent(TextStyleProperties? left, TextStyleProperties? right)
    {
        if (left is null)
        {
            return right is null;
        }

        return right is not null && left.IsEquivalentTo(right);
    }

    private void EnsureParagraphInlines(ParagraphBlock paragraph)
    {
        if (_textNormalizer is not null)
        {
            _textNormalizer.EnsureParagraphInlines(paragraph);
        }
        else
        {
            DocumentEditHelpers.EnsureParagraphInlines(paragraph);
        }
    }

    private static void ApplyToRun(RunInline run, Action<TextStyleProperties> apply)
    {
        var style = run.Style?.Clone() ?? new TextStyleProperties();
        apply(style);
        run.Style = style;
    }

    private static RunInline CloneRunSlice(
        RunInline run,
        int start,
        int length,
        Action<TextStyleProperties>? apply = null,
        bool clearFormatting = false)
    {
        var buffer = run.Text.SliceBuffer(start, length);
        TextStyleProperties? style = run.Style;
        if (clearFormatting)
        {
            style = null;
        }
        else if (apply is not null)
        {
            style = style?.Clone() ?? new TextStyleProperties();
            apply(style);
        }

        var clone = new RunInline(buffer, style)
        {
            StyleId = run.StyleId,
            Hyperlink = run.Hyperlink
        };
        return clone;
    }

    private static void ClearStyle(TextStyleProperties style)
    {
        style.FontFamily = null;
        style.FontFamilyAscii = null;
        style.FontFamilyHighAnsi = null;
        style.FontFamilyEastAsia = null;
        style.FontFamilyComplexScript = null;
        style.FontSize = null;
        style.FontSizeComplexScript = null;
        style.FontWeight = null;
        style.FontStyle = null;
        style.Color = null;
        style.VerticalPosition = null;
        style.BaselineOffset = null;
        style.LetterSpacing = null;
        style.HorizontalScale = null;
        style.Kerning = null;
        style.Caps = null;
        style.SmallCaps = null;
        style.Underline = null;
        style.UnderlineStyle = null;
        style.UnderlineColor = null;
        style.Strikethrough = null;
        style.HighlightColor = null;
        style.Hidden = null;
        style.ThemeFontAscii = null;
        style.ThemeFontHighAnsi = null;
        style.ThemeFontEastAsia = null;
        style.ThemeFontComplexScript = null;
        style.Language = null;
        style.LanguageEastAsia = null;
        style.LanguageBidi = null;
        style.EastAsianLayout = null;
        style.OpenTypeFeatures = null;
        style.Effects = null;
    }
}
