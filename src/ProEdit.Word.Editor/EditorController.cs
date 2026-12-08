using System.Threading;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Primitives;
using ProEdit.Word.Editor.Editing;

using ProEdit.Editing;

namespace ProEdit.Word.Editor;

public sealed class EditorController : IEditorMutableSession, IEditorTableSelectionSession, IEditorWordNavigationSession, IEditorBatchEdit, IEditorDirectTextEdit, IContentControlInteractionSession, IEditorLayoutRefreshService, IProofingSpanProviderHost, IEditorChangeInfo, IEditorTypingStyleSession, IEditorPositionMapSource, IEditorPositionMapPublisher
{
    private readonly EditorLayoutService _layoutService;
    private readonly EditorSelectionService _selectionService;
    private int _batchDepth;
    private bool _pendingReflow;
    private bool _pendingFullReflow;
    private int? _pendingDirtyParagraphIndex;
    // 空选区格式化产生的待定输入属性，只作用于随后输入的文字。
    private TextStyleProperties? _pendingTypingStyle;
    private string? _pendingTypingStyleId;
    private TextPosition? _pendingTypingPosition;
    private bool _suppressPendingStyleReset;

    public Document Document { get; }
    public LayoutSettings LayoutSettings => _layoutService.Settings;
    public DocumentLayout Layout => _layoutService.Layout;
    public TextPosition Caret => _selectionService.Caret;
    public TextRange Selection => _selectionService.Selection;
    public IReadOnlyList<TextRange> SelectionRanges => _selectionService.SelectionRanges;
    public IReadOnlyList<TableSelectionRange> TableSelections => _selectionService.TableSelections;
    /// <summary>获取鼠标整格选区中的单元格。</summary>
    public IReadOnlyList<TableCell> SelectedTableCells => _selectionService.SelectedTableCells;
    /// <summary>当前选区由行头、列头还是单元格产生。</summary>
    public TableSelectionKind TableSelectionKind => _selectionService.TableSelectionKind;
    public Guid? SelectedFloatingObjectId => _selectionService.SelectedFloatingObjectId;
    public IReadOnlyList<Guid> SelectedFloatingObjectIds => _selectionService.SelectedFloatingObjectIds;
    public IReadOnlyList<int> DirtyPages { get; private set; } = Array.Empty<int>();
    public long DirtyVersion { get; private set; }
    public EditorChangeKind LastChangeKind { get; private set; } = EditorChangeKind.Content;
    public int? LastDirtyParagraphIndex { get; private set; }

    public event EventHandler? Changed;
    /// <inheritdoc />
    public DocumentStoryId StoryId { get; }
    /// <inheritdoc />
    public event Action<DocumentPositionMap>? PositionsMapped;
    /// <inheritdoc />
    public event Action<DocumentStoryId>? PositionsInvalidated;

    public EditorController(ITextMeasurer measurer, Document? document = null, DocumentStoryId? storyId = null)
    {
        var textMeasurer = measurer ?? throw new ArgumentNullException(nameof(measurer));
        Document = document ?? new Document();
        StoryId = storyId ?? new DocumentStoryId(Document);
        _layoutService = new EditorLayoutService(Document, textMeasurer);
        _selectionService = new EditorSelectionService(Document, _layoutService, textMeasurer);
        _layoutService.LayoutChanged += OnLayoutChanged;
        _selectionService.SelectionChanged += OnSelectionChanged;
        DirtyPages = _layoutService.Layout.Pages.Count == 0 ? Array.Empty<int>() : Enumerable.Range(0, _layoutService.Layout.Pages.Count).ToArray();
        DirtyVersion = 1;
    }

    public void UpdateLayout(float viewportWidth, float viewportHeight)
    {
        _layoutService.UpdateViewport(viewportWidth, viewportHeight);
    }

    public void RefreshLayout()
    {
        _layoutService.RefreshLayout(null);
    }

    public void RefreshLayout(int? dirtyParagraphIndex)
    {
        _layoutService.RefreshLayout(dirtyParagraphIndex);
    }

    public IDisposable BeginBatchEdit()
    {
        _batchDepth++;
        return new BatchEditScope(this);
    }

    public void SetProofingSpanProvider(IProofingSpanProvider? provider)
    {
        _layoutService.ProofingSpans = provider;
        _layoutService.RefreshLayout(null);
    }

    public bool TryGetCaretPoint(out DocPoint point, out int lineIndex)
    {
        return _selectionService.TryGetCaretPoint(out point, out lineIndex);
    }

    /// <summary>
    /// Attempts to resolve a caret point for an arbitrary position without mutating selection state.
    /// </summary>
    public bool TryGetCaretPoint(TextPosition position, out DocPoint point, out int lineIndex)
    {
        return _selectionService.TryGetCaretPoint(position, out point, out lineIndex);
    }

    /// <summary>获取位置命中的超链接，保留调用前的选区。</summary>
    public HyperlinkInfo? FindHyperlinkAtPoint(float x, float y)
    {
        return _selectionService.FindHyperlinkAtPoint(x, y);
    }

    /// <summary>获取位置命中的脚注或尾注引用，保留调用前的选区。</summary>
    public NoteReferenceHit? FindNoteReferenceAtPoint(float x, float y)
    {
        return _selectionService.FindNoteReferenceAtPoint(x, y);
    }

    public void InsertText(string text)
    {
        if (string.IsNullOrEmpty(text) || IsContentControlEditBlockedAtCaret())
        {
            return;
        }

        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        DeleteSelectionIfAny();

        var insertion = Caret;
        var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
        var applyPendingStyle = TryResolvePendingTypingStyle(out var pendingStyle, out var pendingStyleId);
        if (Document.TrackChangesEnabled)
        {
            InsertTextWithRevision(paragraph, Caret.Offset, text);
        }
        else if (applyPendingStyle)
        {
            InsertTextAtPositionWithStyle(paragraph, Caret.Offset, text, pendingStyle!, pendingStyleId);
        }
        else
        {
            InsertTextAtPosition(paragraph, Caret.Offset, text);
        }

        _suppressPendingStyleReset = true;
        try
        {
            _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex, Caret.Offset + text.Length), false);
        }
        finally
        {
            _suppressPendingStyleReset = false;
        }

        if (applyPendingStyle)
        {
            // 连续输入沿用同一待定属性，仅更新插入点。
            _pendingTypingPosition = Caret;
        }

        Reflow(dirtyParagraphIndex);
        PublishPositionMap(insertion, insertion, new TextPosition(insertion.ParagraphIndex, insertion.Offset + text.Length));
    }

    /// <inheritdoc />
    public TextStyleProperties? PendingTypingStyle => _pendingTypingStyle;

    /// <inheritdoc />
    public bool ApplyTypingStyle(Action<TextStyleProperties> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        var paragraphCount = this.GetParagraphCountFast();
        if (paragraphCount <= 0 || IsContentControlEditBlockedAtCaret())
        {
            return false;
        }

        var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
        var (baseStyle, baseStyleId) = ResolveRunStyleAt(paragraph, Caret.Offset);
        var style = baseStyle?.Clone() ?? CloneDefaultTextStyle();
        apply(style);
        _pendingTypingStyle = style;
        _pendingTypingStyleId = baseStyleId;
        _pendingTypingPosition = Caret;

        // 空选区格式化不改变内容与撤销栈，但需要刷新格式状态订阅者。
        LastChangeKind = EditorChangeKind.Selection;
        OnChanged();
        return true;
    }

    /// <inheritdoc />
    public void ClearTypingStyle()
    {
        _pendingTypingStyle = null;
        _pendingTypingStyleId = null;
        _pendingTypingPosition = null;
    }

    private bool TryResolvePendingTypingStyle(out TextStyleProperties? style, out string? styleId)
    {
        style = null;
        styleId = null;
        if (_pendingTypingStyle is not { } pending
            || _pendingTypingPosition is not { } position
            || position.ParagraphIndex != Caret.ParagraphIndex
            || position.Offset != Caret.Offset)
        {
            return false;
        }

        style = pending;
        styleId = _pendingTypingStyleId;
        return true;
    }

    /// <summary>把文档默认文字样式转换为可修改的属性副本。</summary>
    private TextStyleProperties CloneDefaultTextStyle()
    {
        var source = Document.DefaultTextStyle;
        return new TextStyleProperties
        {
            FontFamily = source.FontFamily,
            FontFamilyAscii = source.FontFamilyAscii,
            FontFamilyHighAnsi = source.FontFamilyHighAnsi,
            FontFamilyEastAsia = source.FontFamilyEastAsia,
            FontFamilyComplexScript = source.FontFamilyComplexScript,
            FontSize = source.FontSize,
            FontWeight = source.FontWeight,
            FontStyle = source.FontStyle,
            Color = source.Color,
            VerticalPosition = source.VerticalPosition,
            BaselineOffset = source.BaselineOffset,
            LetterSpacing = source.LetterSpacing,
            HorizontalScale = source.HorizontalScale,
            Caps = source.Caps,
            SmallCaps = source.SmallCaps,
            Underline = source.Underline,
            UnderlineStyle = source.UnderlineStyle,
            UnderlineColor = source.UnderlineColor,
            Strikethrough = source.Strikethrough,
            HighlightColor = source.HighlightColor,
            Hidden = source.Hidden
        };
    }

    private static (TextStyleProperties? Style, string? StyleId) ResolveRunStyleAt(ParagraphBlock paragraph, int offset)
    {
        if (paragraph.Inlines.Count == 0)
        {
            return (null, null);
        }

        var position = 0;
        RunInline? lastRun = null;
        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            if (inline is RunInline run)
            {
                if (offset >= position && offset <= position + length)
                {
                    return (run.Style, run.StyleId);
                }

                lastRun = run;
            }

            position += length;
        }

        return lastRun is null ? (null, null) : (lastRun.Style, lastRun.StyleId);
    }

    private void InsertTextAtPositionWithStyle(
        ParagraphBlock paragraph,
        int offset,
        string text,
        TextStyleProperties style,
        string? styleId)
    {
        EnsureParagraphInlines(paragraph);
        ShiftFloatingAnchorsOnInsert(paragraph, offset, text.Length);
        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Inlines.Add(new RunInline(text, style.Clone()) { StyleId = styleId });
            UpdateParagraphText(paragraph);
            return;
        }

        var position = FindInlinePosition(paragraph, offset);
        var inline = paragraph.Inlines[position.Index];
        if (inline is RunInline run)
        {
            var insertAt = Math.Clamp(position.OffsetInInline, 0, run.Text.Length);
            var newRun = new RunInline(text, style.Clone()) { StyleId = styleId };
            if (insertAt <= 0)
            {
                paragraph.Inlines.Insert(position.Index, newRun);
            }
            else if (insertAt >= run.Text.Length)
            {
                paragraph.Inlines.Insert(position.Index + 1, newRun);
            }
            else
            {
                // 在 run 中间插入：保留左右既有文字与原样式，新文字使用待定样式。
                var before = new RunInline(run.Text.SliceBuffer(0, insertAt), run.Style?.Clone()) { StyleId = run.StyleId, Hyperlink = run.Hyperlink };
                var after = new RunInline(run.Text.SliceBuffer(insertAt, run.Text.Length - insertAt), run.Style?.Clone()) { StyleId = run.StyleId, Hyperlink = run.Hyperlink };
                paragraph.Inlines.RemoveAt(position.Index);
                paragraph.Inlines.Insert(position.Index, before);
                paragraph.Inlines.Insert(position.Index + 1, newRun);
                paragraph.Inlines.Insert(position.Index + 2, after);
            }
        }
        else
        {
            var insertIndex = position.OffsetInInline <= 0 ? position.Index : position.Index + 1;
            paragraph.Inlines.Insert(insertIndex, new RunInline(text, style.Clone()) { StyleId = styleId });
        }

        MergeAdjacentRuns(paragraph);
        UpdateParagraphText(paragraph);
    }

    /// <summary>合并相邻且样式等价的 run，避免格式化与输入产生碎片。</summary>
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

    void IEditorMutableSession.InsertText(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return;
        }

        InsertText(text.ToString());
    }

    public void InsertTextAt(TextPosition position, ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || IsContentControlEditBlockedAt(position))
        {
            return;
        }

        var paragraphCount = this.GetParagraphCountFast();
        if (paragraphCount <= 0)
        {
            return;
        }

        var paragraphIndex = Math.Clamp(position.ParagraphIndex, 0, paragraphCount - 1);
        var paragraph = this.GetParagraphFast(paragraphIndex);
        var length = DocumentEditHelpers.GetParagraphLength(paragraph);
        var offset = Math.Clamp(position.Offset, 0, length);

        if (Document.TrackChangesEnabled)
        {
            InsertTextWithRevision(paragraph, offset, text.ToString());
        }
        else
        {
            InsertTextAtPosition(paragraph, offset, text.ToString());
        }

        Reflow(paragraphIndex);
    }

    public void DeleteRange(TextRange range)
    {
        var normalized = range.Normalize();
        var paragraphCount = this.GetParagraphCountFast();
        if (paragraphCount <= 0)
        {
            return;
        }

        var startIndex = normalized.Start.ParagraphIndex;
        var endIndex = normalized.End.ParagraphIndex;
        if (startIndex < 0 || endIndex < 0 || startIndex >= paragraphCount || endIndex >= paragraphCount)
        {
            return;
        }

        if (Document.TrackChangesEnabled)
        {
            if (ApplyDeletionRevision(normalized))
            {
                Reflow(Math.Min(startIndex, endIndex));
                return;
            }
        }

        if (startIndex == endIndex)
        {
            var paragraph = Document.GetParagraph(startIndex);
            DeleteTextRangeAndMap(paragraph, normalized);
        }
        else
        {
            DeleteAcrossParagraphs(normalized);
        }

        Reflow(Math.Min(startIndex, endIndex));
    }

    public void InsertEquation(MathElement root, TextStyleProperties? style = null, string? styleId = null)
    {
        ArgumentNullException.ThrowIfNull(root);

        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        DeleteSelectionIfAny();

        var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
        if (style is null && styleId is null)
        {
            EnsureParagraphInlines(paragraph);
            if (paragraph.Inlines.Count > 0)
            {
                var position = FindInlinePosition(paragraph, Caret.Offset);
                if (paragraph.Inlines[position.Index] is RunInline run && run.Text.Length > 0)
                {
                    style = run.Style?.Clone();
                    styleId = run.StyleId;
                }
                else
                {
                    var insertIndex = position.OffsetInInline <= 0 ? position.Index : position.Index + 1;
                    var (adjacentStyle, adjacentStyleId) = GetAdjacentRunStyle(paragraph, insertIndex);
                    style = adjacentStyle;
                    styleId = adjacentStyleId;
                }
            }
        }

        var equation = new EquationInline(root)
        {
            Style = style,
            StyleId = styleId
        };

        if (Document.TrackChangesEnabled)
        {
            InsertInlineWithRevision(paragraph, Caret.Offset, equation);
        }
        else
        {
            InsertInlineAtPosition(paragraph, Caret.Offset, equation);
        }
        _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex, Caret.Offset + 1), false);
        Reflow(dirtyParagraphIndex);
    }

    public void InsertParagraphBreak()
    {
        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        DeleteSelectionIfAny();

        var split = Caret;
        var location = Document.GetParagraphLocation(Caret.ParagraphIndex);
        var paragraph = location.Paragraph;
        var offset = Caret.Offset;
        var paragraphLength = DocumentEditHelpers.GetParagraphLength(paragraph);
        var newStyleId = ResolveNextParagraphStyleId(paragraph, offset >= paragraphLength);
        var moveCaretToNextParagraph = offset > 0 || paragraphLength == 0;
        var newParagraph = new ParagraphBlock(string.Empty, paragraph.ListInfo?.Clone())
        {
            StyleId = newStyleId
        };
        CopyParagraphProperties(paragraph.Properties, newParagraph.Properties);

        if (paragraph.Inlines.Count == 0)
        {
            var text = paragraph.Text ?? string.Empty;
            var before = text.Substring(0, offset);
            var after = text.Substring(offset);
            paragraph.Text = before;
            newParagraph.Text = after;
        }
        else
        {
            SplitInlinesAtOffset(paragraph, offset, out var before, out var after);
            paragraph.Inlines.Clear();
            paragraph.Inlines.AddRange(before);
            NormalizeInlines(paragraph);

            newParagraph.Inlines.AddRange(after);
            NormalizeInlines(newParagraph);
        }

        SplitFloatingAnchors(paragraph, newParagraph, offset);
        Document.InsertParagraphAfter(location, newParagraph);

        Reflow(dirtyParagraphIndex);
        var targetIndex = moveCaretToNextParagraph ? Caret.ParagraphIndex + 1 : Caret.ParagraphIndex;
        _selectionService.SetCaret(new TextPosition(targetIndex, 0), false);
        PublishPositionMap(split, split, new TextPosition(split.ParagraphIndex + 1, 0));
    }

    private string? ResolveNextParagraphStyleId(ParagraphBlock paragraph, bool isAtEnd)
    {
        if (!isAtEnd)
        {
            return paragraph.StyleId;
        }

        var currentStyleId = paragraph.StyleId ?? Document.Styles.DefaultParagraphStyleId;
        if (string.IsNullOrWhiteSpace(currentStyleId))
        {
            return paragraph.StyleId;
        }

        if (!Document.Styles.ParagraphStyles.TryGetValue(currentStyleId, out var style))
        {
            return paragraph.StyleId;
        }

        var nextStyleId = style.NextStyleId;
        if (string.IsNullOrWhiteSpace(nextStyleId))
        {
            return paragraph.StyleId;
        }

        return Document.Styles.ParagraphStyles.ContainsKey(nextStyleId)
            ? nextStyleId
            : paragraph.StyleId;
    }

    public void InsertInline(Inline inline)
    {
        ArgumentNullException.ThrowIfNull(inline);

        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        DeleteSelectionIfAny();

        var insertion = Caret;
        var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
        var offset = Caret.Offset;
        if (Document.TrackChangesEnabled)
        {
            InsertInlineWithRevision(paragraph, offset, inline);
        }
        else
        {
            InsertInlineAtPosition(paragraph, offset, inline);
        }
        var length = DocumentEditHelpers.GetInlineLength(inline);
        _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex, offset + length), false);
        Reflow(dirtyParagraphIndex);
        PublishPositionMap(insertion, insertion, new TextPosition(insertion.ParagraphIndex, offset + length));
    }

    public void InsertInlines(IReadOnlyList<Inline> inlines)
    {
        if (inlines is null || inlines.Count == 0)
        {
            return;
        }

        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        DeleteSelectionIfAny();

        var insertion = Caret;
        var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
        var offset = Caret.Offset;
        var totalLength = GetInlineRangeLength(inlines);
        if (Document.TrackChangesEnabled)
        {
            InsertInlineRangeWithRevision(paragraph, offset, inlines, totalLength);
        }
        else
        {
            InsertInlineRangeAtPosition(paragraph, offset, inlines, totalLength);
        }
        _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex, offset + totalLength), false);
        Reflow(dirtyParagraphIndex);
        PublishPositionMap(insertion, insertion, new TextPosition(insertion.ParagraphIndex, offset + totalLength));
    }

    public void InsertBlock(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);

        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        DeleteSelectionIfAny();

        var location = Document.GetParagraphLocation(Caret.ParagraphIndex);
        if (location.IsInTable)
        {
            var insertIndex = Math.Clamp(location.BlockIndex + 1, 0, Document.Blocks.Count);
            var newParagraph = new ParagraphBlock();
            Document.Blocks.Insert(insertIndex, block);
            Document.Blocks.Insert(insertIndex + 1, newParagraph);
            Reflow(dirtyParagraphIndex);
            _selectionService.SetCaret(new TextPosition(FindParagraphIndex(newParagraph), 0), false);
            return;
        }

        var paragraph = location.Paragraph;
        var offset = Caret.Offset;
        var nextParagraph = new ParagraphBlock(string.Empty, paragraph.ListInfo?.Clone())
        {
            StyleId = paragraph.StyleId
        };
        CopyParagraphProperties(paragraph.Properties, nextParagraph.Properties);

        if (paragraph.Inlines.Count == 0)
        {
            var text = paragraph.Text ?? string.Empty;
            var before = text.Substring(0, offset);
            var after = text.Substring(offset);
            paragraph.Text = before;
            nextParagraph.Text = after;
        }
        else
        {
            SplitInlinesAtOffset(paragraph, offset, out var before, out var after);
            paragraph.Inlines.Clear();
            paragraph.Inlines.AddRange(before);
            NormalizeInlines(paragraph);

            nextParagraph.Inlines.AddRange(after);
            NormalizeInlines(nextParagraph);
        }

        SplitFloatingAnchors(paragraph, nextParagraph, offset);
        var blockInsertIndex = Math.Clamp(location.BlockIndex + 1, 0, Document.Blocks.Count);
        Document.Blocks.Insert(blockInsertIndex, block);
        Document.Blocks.Insert(blockInsertIndex + 1, nextParagraph);

        Reflow(dirtyParagraphIndex);
        _selectionService.SetCaret(new TextPosition(FindParagraphIndex(nextParagraph), 0), false);
    }

    public void Backspace()
    {
        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        if (DeleteSelectionIfAny())
        {
            Reflow(dirtyParagraphIndex);
            return;
        }

        if (Document.TrackChangesEnabled)
        {
            if (Caret.Offset > 0)
            {
                var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
                // 按字素边界删除，避免只删掉代理对或组合序列的一部分。
                var start = GraphemeNavigator.PreviousBoundary(
                    DocumentEditHelpers.GetParagraphText(paragraph),
                    Caret.Offset);
                if (IsContentControlEditBlocked(new TextRange(new TextPosition(Caret.ParagraphIndex, start), Caret)))
                {
                    return;
                }

                MarkDeletionRange(paragraph, start, Caret.Offset);
                _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex, start), false);
                Reflow(dirtyParagraphIndex);
                return;
            }

            if (Caret.ParagraphIndex > 0)
            {
                var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
                InsertDeletionMarker(paragraph, 0);
                Reflow(dirtyParagraphIndex);
            }

            return;
        }

        if (Caret.Offset > 0)
        {
            var paragraph = this.GetParagraphFast(Caret.ParagraphIndex);
            // 按字素边界删除，避免只删掉代理对或组合序列的一部分。
            var start = GraphemeNavigator.PreviousBoundary(
                DocumentEditHelpers.GetParagraphText(paragraph),
                Caret.Offset);
            if (IsContentControlEditBlocked(new TextRange(new TextPosition(Caret.ParagraphIndex, start), Caret)))
            {
                return;
            }

            DeleteTextRangeAndMap(paragraph, new TextRange(new TextPosition(Caret.ParagraphIndex, start), Caret));
            _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex, start), false);
            Reflow(dirtyParagraphIndex);
            return;
        }

        if (Caret.ParagraphIndex > 0)
        {
            var currentLocation = Document.GetParagraphLocation(Caret.ParagraphIndex);
            var previousLocation = Document.GetParagraphLocation(Caret.ParagraphIndex - 1);
            var previous = previousLocation.Paragraph;
            if (!currentLocation.IsSameContainer(previousLocation))
            {
                _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex - 1, DocumentEditHelpers.GetParagraphLength(previous)), false);
                return;
            }

            var current = currentLocation.Paragraph;
            var newOffset = DocumentEditHelpers.GetParagraphLength(previous);
            var oldStartOfCurrent = new TextPosition(Caret.ParagraphIndex, 0);
            var join = new TextPosition(Caret.ParagraphIndex - 1, newOffset);
            AppendParagraphContent(previous, current);
            Document.RemoveParagraphAt(currentLocation);
            _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex - 1, newOffset), false);
            Reflow(Caret.ParagraphIndex - 1);
            PublishPositionMap(join, oldStartOfCurrent, join);
        }
    }

    public void DeleteForward()
    {
        var dirtyParagraphIndex = GetDirtyParagraphIndex();
        if (DeleteSelectionIfAny())
        {
            Reflow(dirtyParagraphIndex);
            return;
        }

        var currentLocation = Document.GetParagraphLocation(Caret.ParagraphIndex);
        var paragraph = currentLocation.Paragraph;
        if (Document.TrackChangesEnabled)
        {
            if (Caret.Offset < DocumentEditHelpers.GetParagraphLength(paragraph))
            {
                var end = GraphemeNavigator.NextBoundary(
                    DocumentEditHelpers.GetParagraphText(paragraph),
                    Caret.Offset);
                if (IsContentControlEditBlocked(new TextRange(Caret, new TextPosition(Caret.ParagraphIndex, end))))
                {
                    return;
                }

                MarkDeletionRange(paragraph, Caret.Offset, end);
                Reflow(dirtyParagraphIndex);
            }
            else if (Caret.ParagraphIndex < this.GetParagraphCountFast() - 1)
            {
                InsertDeletionMarker(paragraph, Caret.Offset);
                Reflow(dirtyParagraphIndex);
            }

            return;
        }

        if (Caret.Offset < DocumentEditHelpers.GetParagraphLength(paragraph))
        {
            var end = GraphemeNavigator.NextBoundary(
                DocumentEditHelpers.GetParagraphText(paragraph),
                Caret.Offset);
            if (IsContentControlEditBlocked(new TextRange(Caret, new TextPosition(Caret.ParagraphIndex, end))))
            {
                return;
            }

            DeleteTextRangeAndMap(paragraph, new TextRange(Caret, new TextPosition(Caret.ParagraphIndex, end)));
            Reflow(dirtyParagraphIndex);
            return;
        }

        if (Caret.ParagraphIndex < this.GetParagraphCountFast() - 1)
        {
            var nextLocation = Document.GetParagraphLocation(Caret.ParagraphIndex + 1);
            if (!currentLocation.IsSameContainer(nextLocation))
            {
                _selectionService.SetCaret(new TextPosition(Caret.ParagraphIndex + 1, 0), false);
                return;
            }

            var next = nextLocation.Paragraph;
            var join = Caret;
            var oldStartOfNext = new TextPosition(join.ParagraphIndex + 1, 0);
            AppendParagraphContent(paragraph, next);
            Document.RemoveParagraphAt(nextLocation);
            Reflow(dirtyParagraphIndex);
            PublishPositionMap(join, oldStartOfNext, join);
        }
    }

    /// <summary>按词移动或扩展选择。</summary>
    public void MoveWord(bool forward, bool extendSelection) => _selectionService.MoveWord(forward, extendSelection);

    public void MoveLeft(bool extendSelection)
    {
        _selectionService.MoveLeft(extendSelection);
    }

    public void MoveRight(bool extendSelection)
    {
        _selectionService.MoveRight(extendSelection);
    }

    public void MoveUp(bool extendSelection)
    {
        _selectionService.MoveUp(extendSelection);
    }

    public void MoveDown(bool extendSelection)
    {
        _selectionService.MoveDown(extendSelection);
    }

    public void MoveLineStart(bool extendSelection)
    {
        _selectionService.MoveLineStart(extendSelection);
    }

    public void MoveLineEnd(bool extendSelection)
    {
        _selectionService.MoveLineEnd(extendSelection);
    }

    public void MoveDocumentStart(bool extendSelection)
    {
        _selectionService.MoveDocumentStart(extendSelection);
    }

    public void MoveDocumentEnd(bool extendSelection)
    {
        _selectionService.MoveDocumentEnd(extendSelection);
    }

    public void MovePageUp(bool extendSelection)
    {
        _selectionService.MovePageUp(extendSelection);
    }

    public void MovePageDown(bool extendSelection)
    {
        _selectionService.MovePageDown(extendSelection);
    }

    public void SelectAll()
    {
        _selectionService.SelectAll();
    }

    public void SetCaretFromPoint(float x, float y, bool extendSelection)
    {
        var mode = extendSelection ? SelectionUpdateMode.Extend : SelectionUpdateMode.Replace;
        _selectionService.SetCaretFromPoint(x, y, mode);
    }

    public void SetCaretFromPoint(float x, float y, SelectionUpdateMode mode)
    {
        _selectionService.SetCaretFromPoint(x, y, mode);
    }

    /// <summary>按网格范围选中完整行、列或表格。</summary>
    public void SelectTableRange(TableSelectionRange range) => _selectionService.SelectTableRange(range);

    /// <summary>按交互来源选择网格区域。</summary>
    public void SelectTableRange(TableSelectionRange range, TableSelectionKind kind) => _selectionService.SelectTableRange(range, kind);

    /// <summary>恢复撤销快照中的完整单元格选区。</summary>
    public void RestoreTableSelection(TextRange selection) => _selectionService.RestoreTableSelection(selection);

    public void SetSelection(TextRange selection)
    {
        _selectionService.SetSelection(selection, SelectionUpdateMode.Replace);
    }

    public void SetSelection(TextRange selection, SelectionUpdateMode mode)
    {
        _selectionService.SetSelection(selection, mode);
    }

    public bool TrySelectWordFromPoint(float x, float y, SelectionUpdateMode mode)
    {
        return _selectionService.TrySelectWordFromPoint(x, y, mode);
    }

    public bool TrySelectParagraphFromPoint(float x, float y, SelectionUpdateMode mode)
    {
        return _selectionService.TrySelectParagraphFromPoint(x, y, mode);
    }

    public bool TrySelectFirstFloatingObject()
    {
        return _selectionService.TrySelectFirstFloatingObject();
    }

    public EquationInline? GetEquationAtCaret()
    {
        return _selectionService.GetEquationAtCaret();
    }

    public EquationInline? GetEquationAtPosition(TextPosition position)
    {
        return _selectionService.GetEquationAtPosition(position);
    }

    public bool TryGetContentControlAtPoint(float x, float y, out ContentControlHit hit)
    {
        return _selectionService.TryGetContentControlAtPoint(x, y, out hit);
    }

    public bool TryGetContentControlAtCaret(out ContentControlHit hit)
    {
        return _selectionService.TryGetContentControlAtCaret(out hit);
    }

    public bool TryActivateContentControl(
        in ContentControlHit hit,
        ContentControlActivationSource source,
        EditorModifiers modifiers,
        IContentControlInteractionService? interactionService)
    {
        _selectionService.SetCaret(hit.Position, SelectionUpdateMode.Replace);
        if (DocumentEditHelpers.IsContentControlContentLocked(hit.Properties))
        {
            return false;
        }

        var updated = hit.Properties.DataType switch
        {
            ContentControlDataType.CheckBox => TryToggleCheckBox(hit.Properties),
            ContentControlDataType.DropDownList => TrySelectListItem(hit.Properties, allowCustom: false, modifiers, interactionService),
            ContentControlDataType.ComboBox => TrySelectListItem(hit.Properties, allowCustom: true, modifiers, interactionService),
            ContentControlDataType.Date => TrySelectDate(hit.Properties, interactionService),
            _ => false
        };

        if (updated)
        {
            Reflow(hit.Position.ParagraphIndex);
        }

        return updated;
    }
    private void Reflow(int? dirtyParagraphIndex)
    {
        LastDirtyParagraphIndex = dirtyParagraphIndex;
        LastChangeKind = EditorChangeKind.Content;
        if (_batchDepth > 0)
        {
            _pendingReflow = true;
            if (dirtyParagraphIndex is null)
            {
                _pendingFullReflow = true;
            }
            else if (!_pendingFullReflow)
            {
                _pendingDirtyParagraphIndex = _pendingDirtyParagraphIndex.HasValue
                    ? Math.Min(_pendingDirtyParagraphIndex.Value, dirtyParagraphIndex.Value)
                    : dirtyParagraphIndex;
            }

            return;
        }

        _layoutService.RefreshLayout(dirtyParagraphIndex);
    }

    private void EndBatchEdit()
    {
        if (_batchDepth <= 0)
        {
            _batchDepth = 0;
            return;
        }

        _batchDepth--;
        if (_batchDepth > 0 || !_pendingReflow)
        {
            return;
        }

        var dirtyParagraph = _pendingFullReflow ? null : _pendingDirtyParagraphIndex;
        _pendingReflow = false;
        _pendingFullReflow = false;
        _pendingDirtyParagraphIndex = null;
        _layoutService.RefreshLayout(dirtyParagraph);
    }

    private sealed class BatchEditScope : IDisposable
    {
        private EditorController? _owner;

        public BatchEditScope(EditorController owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndBatchEdit();
        }
    }

    private bool TryToggleCheckBox(ContentControlProperties properties)
    {
        var newValue = !properties.IsChecked.GetValueOrDefault();
        var bindingValue = newValue ? "true" : "false";
        if (!TryUpdateContentControlBinding(properties, bindingValue))
        {
            return false;
        }

        properties.IsChecked = newValue;
        properties.ShowingPlaceholder = false;
        return true;
    }

    private bool TrySelectListItem(
        ContentControlProperties properties,
        bool allowCustom,
        EditorModifiers modifiers,
        IContentControlInteractionService? interactionService)
    {
        string? selectedValue = null;
        if (interactionService is not null)
        {
            var currentValue = properties.SelectedValue;
            if (!interactionService.TryPickListItem(properties, properties.Items, currentValue, allowCustom, out selectedValue))
            {
                return false;
            }

            if (!allowCustom && !TryResolveListSelection(properties, selectedValue, out selectedValue))
            {
                return false;
            }
        }
        else if (!TrySelectNextListItem(properties, modifiers, out selectedValue))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(selectedValue))
        {
            return false;
        }

        if (!TryUpdateContentControlBinding(properties, selectedValue))
        {
            return false;
        }

        properties.SelectedValue = selectedValue;
        properties.ShowingPlaceholder = false;
        return true;
    }

    private bool TrySelectDate(ContentControlProperties properties, IContentControlInteractionService? interactionService)
    {
        DateTimeOffset selectedDate;
        if (interactionService is not null)
        {
            var currentDate = ResolveCurrentDate(properties);
            if (!interactionService.TryPickDate(properties, currentDate, out selectedDate))
            {
                return false;
            }
        }
        else
        {
            selectedDate = DateTimeOffset.Now;
        }

        var value = selectedDate.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        if (!TryUpdateContentControlBinding(properties, value))
        {
            return false;
        }

        properties.FullDate = value;
        properties.ShowingPlaceholder = false;
        return true;
    }

    private bool TryUpdateContentControlBinding(ContentControlProperties properties, string value)
    {
        if (properties.DataBinding is null)
        {
            return true;
        }

        return ContentControlValueResolver.TryUpdateContentControlBinding(properties.DataBinding, Document, value);
    }

    private DateTimeOffset? ResolveCurrentDate(ContentControlProperties properties)
    {
        if (!string.IsNullOrWhiteSpace(properties.FullDate)
            && DateTimeOffset.TryParse(properties.FullDate, out var parsed))
        {
            return parsed;
        }

        if (properties.DataBinding is not null
            && ContentControlValueResolver.TryResolveContentControlBinding(properties.DataBinding, Document, out var bindingValue)
            && DateTimeOffset.TryParse(bindingValue, out var boundDate))
        {
            return boundDate;
        }

        return null;
    }

    private static bool TrySelectNextListItem(
        ContentControlProperties properties,
        EditorModifiers modifiers,
        out string? selectedValue)
    {
        selectedValue = null;
        if (properties.Items.Count == 0)
        {
            return false;
        }

        var direction = (modifiers & EditorModifiers.Shift) != 0 ? -1 : 1;
        var startIndex = -1;
        if (!string.IsNullOrWhiteSpace(properties.SelectedValue))
        {
            for (var i = 0; i < properties.Items.Count; i++)
            {
                var itemValue = properties.Items[i].Value;
                if (string.Equals(itemValue, properties.SelectedValue, StringComparison.OrdinalIgnoreCase))
                {
                    startIndex = i;
                    break;
                }
            }
        }

        for (var i = 0; i < properties.Items.Count; i++)
        {
            var index = direction > 0
                ? (startIndex + 1 + i) % properties.Items.Count
                : (startIndex - 1 - i + properties.Items.Count * 2) % properties.Items.Count;
            var candidate = properties.Items[index];
            selectedValue = candidate.Value ?? candidate.DisplayText;
            if (!string.IsNullOrWhiteSpace(selectedValue))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryResolveListSelection(
        ContentControlProperties properties,
        string? input,
        out string? selectedValue)
    {
        selectedValue = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        for (var i = 0; i < properties.Items.Count; i++)
        {
            var item = properties.Items[i];
            if (string.Equals(item.Value, input, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.DisplayText, input, StringComparison.OrdinalIgnoreCase))
            {
                selectedValue = item.Value ?? item.DisplayText;
                return !string.IsNullOrWhiteSpace(selectedValue);
            }
        }

        if (int.TryParse(input, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var index)
            && index > 0 && index <= properties.Items.Count)
        {
            var item = properties.Items[index - 1];
            selectedValue = item.Value ?? item.DisplayText;
            return !string.IsNullOrWhiteSpace(selectedValue);
        }

        return false;
    }

    private bool DeleteSelectionIfAny()
    {
        // 锁定内容的控件范围不允许删除；返回已处理以避免上层继续执行单字删除。
        if (SelectionRanges.Count > 0)
        {
            foreach (var selected in SelectionRanges)
            {
                if (IsContentControlEditBlocked(selected.Normalize()))
                {
                    return true;
                }
            }
        }
        else if (!Selection.IsEmpty && IsContentControlEditBlocked(Selection.Normalize()))
        {
            return true;
        }

        if (SelectedTableCells.Count > 0)
        {
            // 删除整格选区仅清空选中单元格的内容，保留未选中列及表格结构。
            var first = Selection.Normalize().Start;
            for (var rangeIndex = SelectionRanges.Count - 1; rangeIndex >= 0; rangeIndex--)
            {
                var selected = SelectionRanges[rangeIndex].Normalize();
                if (Document.TrackChangesEnabled && ApplyDeletionRevision(selected)) continue;
                for (var index = selected.Start.ParagraphIndex; index <= selected.End.ParagraphIndex; index++)
                {
                    var paragraph = Document.GetParagraph(index);
                    var start = index == selected.Start.ParagraphIndex ? selected.Start.Offset : 0;
                    var end = index == selected.End.ParagraphIndex ? selected.End.Offset : DocumentEditHelpers.GetParagraphLength(paragraph);
                    DeleteRangeInParagraph(paragraph, start, end);
                }
            }
            _selectionService.SetCaret(first, false);
            return true;
        }
        if (Selection.IsEmpty)
        {
            return false;
        }

        var range = Selection.Normalize();
        if (Document.TrackChangesEnabled)
        {
            if (ApplyDeletionRevision(range))
            {
                _selectionService.SetCaret(new TextPosition(range.Start.ParagraphIndex, range.Start.Offset), false);
                return true;
            }
        }

        if (range.Start.ParagraphIndex == range.End.ParagraphIndex)
        {
            var paragraph = Document.GetParagraph(range.Start.ParagraphIndex);
            DeleteTextRangeAndMap(paragraph, range);
        }
        else
        {
            DeleteAcrossParagraphs(range);
        }

        _selectionService.SetCaret(new TextPosition(range.Start.ParagraphIndex, range.Start.Offset), false);
        return true;
    }

    private int GetDirtyParagraphIndex()
    {
        if (Selection.IsEmpty)
        {
            return Caret.ParagraphIndex;
        }

        return Selection.Normalize().Start.ParagraphIndex;
    }

    /// <summary>当前光标或选区是否位于禁止编辑的锁定内容控件中。</summary>
    private bool IsContentControlEditBlockedAtCaret()
    {
        if (!Selection.IsEmpty)
        {
            return IsContentControlEditBlocked(Selection.Normalize());
        }

        return IsContentControlEditBlockedAt(Caret);
    }

    private bool IsContentControlEditBlockedAt(TextPosition position)
    {
        var paragraphCount = this.GetParagraphCountFast();
        if (paragraphCount == 0)
        {
            return false;
        }

        var paragraph = this.GetParagraphFast(Math.Clamp(position.ParagraphIndex, 0, paragraphCount - 1));
        var offset = Math.Clamp(position.Offset, 0, DocumentEditHelpers.GetParagraphLength(paragraph));
        return DocumentEditHelpers.TryFindContentControlAtOffset(paragraph, offset, out var properties)
               && DocumentEditHelpers.IsContentControlContentLocked(properties);
    }

    private bool IsContentControlEditBlocked(TextRange range)
    {
        var normalized = range.Normalize();
        if (normalized.IsEmpty)
        {
            return IsContentControlEditBlockedAt(normalized.Start);
        }

        var paragraphCount = this.GetParagraphCountFast();
        var startIndex = Math.Clamp(normalized.Start.ParagraphIndex, 0, paragraphCount - 1);
        var endIndex = Math.Clamp(normalized.End.ParagraphIndex, 0, paragraphCount - 1);
        for (var index = startIndex; index <= endIndex; index++)
        {
            var paragraph = this.GetParagraphFast(index);
            var length = DocumentEditHelpers.GetParagraphLength(paragraph);
            var start = index == startIndex ? Math.Clamp(normalized.Start.Offset, 0, length) : 0;
            var end = index == endIndex ? Math.Clamp(normalized.End.Offset, 0, length) : length;
            if (DocumentEditHelpers.RangeIntersectsLockedContentControl(paragraph, start, end)
                || DocumentEditHelpers.RangeRemovesLockedContentControl(paragraph, start, end))
            {
                return true;
            }
        }

        return false;
    }

    private void DeleteAcrossParagraphs(TextRange range)
    {
        var startIndex = range.Start.ParagraphIndex;
        var endIndex = range.End.ParagraphIndex;
        var startLocation = Document.GetParagraphLocation(startIndex);
        var endLocation = Document.GetParagraphLocation(endIndex);
        var start = startLocation.Paragraph;
        var end = endLocation.Paragraph;
        DeleteRangeInParagraph(start, range.Start.Offset, DocumentEditHelpers.GetParagraphLength(start));
        DeleteRangeInParagraph(end, 0, range.End.Offset);

        // 中间段落将被移除；依文档顺序将其中的书签与批注范围标记移到删除边界。
        for (var index = startIndex + 1; index < endIndex; index++)
        {
            var middle = Document.GetParagraph(index);
            // 整段被删除时，其中的批注引用也随内容消失，需移除对应批注线程。
            RemoveCommentsDeletedByRange(middle, 0, DocumentEditHelpers.GetParagraphLength(middle));
            foreach (var inline in middle.Inlines)
            {
                if (inline is BookmarkStartInline or BookmarkEndInline
                    or CommentRangeStartInline or CommentRangeEndInline
                    or CommentReferenceInline)
                {
                    EnsureParagraphInlines(start);
                    start.Inlines.Add(inline);
                }
            }
        }

        var merge = startLocation.IsSameContainer(endLocation);
        if (merge)
        {
            AppendParagraphContent(start, end);
        }

        var lastRemoved = merge ? endIndex : endIndex - 1;
        for (var index = lastRemoved; index > startIndex; index--)
        {
            Document.RemoveParagraphAt(index);
        }

        if (merge)
        {
            PublishPositionMap(range.Start, range.End, range.Start);
        }
    }

    private void DeleteTextRangeAndMap(ParagraphBlock paragraph, TextRange range)
    {
        DeleteRangeInParagraph(paragraph, range.Start.Offset, range.End.Offset);
        PublishPositionMap(range.Start, range.End, range.Start);
    }

    /// <inheritdoc />
    public void PublishPositionMap(TextPosition start, TextPosition oldEnd, TextPosition newEnd)
    {
        // 样式变化、逻辑修订及无长度变化的操作不发布位置偏移。
        if (start.CompareTo(oldEnd) != 0 || start.CompareTo(newEnd) != 0)
        {
            PositionsMapped?.Invoke(new DocumentPositionMap(StoryId, start, oldEnd, newEnd));
        }
    }

    /// <inheritdoc />
    public void InvalidatePositions()
    {
        PositionsInvalidated?.Invoke(StoryId);
    }

    private void InsertTextAtPosition(ParagraphBlock paragraph, int offset, string text)
    {
        EnsureParagraphInlines(paragraph);
        ShiftFloatingAnchorsOnInsert(paragraph, offset, text.Length);
        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Inlines.Add(new RunInline(text));
            UpdateParagraphText(paragraph);
            return;
        }

        var position = FindInlinePosition(paragraph, offset);
        var inline = paragraph.Inlines[position.Index];
        if (inline is RunInline run)
        {
            var insertAt = Math.Clamp(position.OffsetInInline, 0, run.Text.Length);
            run.Text.Insert(insertAt, text);
        }
        else
        {
            var insertIndex = position.OffsetInInline <= 0 ? position.Index : position.Index + 1;
            var (style, styleId) = GetAdjacentRunStyle(paragraph, insertIndex);
            paragraph.Inlines.Insert(insertIndex, new RunInline(text, style) { StyleId = styleId });
        }

        NormalizeInlines(paragraph);
    }

    private void InsertTextWithRevision(ParagraphBlock paragraph, int offset, string text)
    {
        // 与相邻的同作者插入修订合并，避免逐字输入产生大量碎片修订。
        if (TryMergeInsertIntoAdjacentRevision(paragraph, offset, text))
        {
            return;
        }

        var revision = EditorRevisionHelper.CreateRevision(Document, RevisionKind.Insert);
        if (revision is null)
        {
            InsertTextAtPosition(paragraph, offset, text);
            return;
        }

        EnsureParagraphInlines(paragraph);
        var position = FindInlinePosition(paragraph, offset);
        var run = CreateInsertionRun(paragraph, position, text);
        var inlines = new List<Inline>(3)
        {
            new RevisionStartInline(revision),
            run,
            new RevisionEndInline(revision.Kind, revision.Id)
        };

        InsertInlineRangeAtPosition(paragraph, offset, inlines, text.Length);
    }

    /// <summary>
    /// 在已有插入修订的左/右边界继续输入时复用该修订，保持一个连续修订跨度。
    /// 仅合并同作者且边界完全贴合的情况，其他位置仍创建新修订。
    /// </summary>
    private bool TryMergeInsertIntoAdjacentRevision(ParagraphBlock paragraph, int offset, string text)
    {
        if (paragraph.Inlines.Count == 0)
        {
            return false;
        }

        var author = EditorRevisionHelper.ResolveAuthor(Document);
        var open = new List<(RevisionInfo Revision, int StartIndex, int StartOffset)>();
        var position = 0;
        var bestIndex = -1;
        var bestLength = int.MaxValue;

        for (var index = 0; index < paragraph.Inlines.Count; index++)
        {
            var inline = paragraph.Inlines[index];
            if (inline is RevisionStartInline start && start.Revision.Kind == RevisionKind.Insert)
            {
                open.Add((start.Revision, index, position));
            }
            else if (inline is RevisionEndInline end && end.Kind == RevisionKind.Insert)
            {
                for (var openIndex = open.Count - 1; openIndex >= 0; openIndex--)
                {
                    var candidate = open[openIndex];
                    if (candidate.Revision.Id != end.Id)
                    {
                        continue;
                    }

                    open.RemoveAt(openIndex);
                    if (!string.Equals(candidate.Revision.Author, author, StringComparison.Ordinal))
                    {
                        break;
                    }

                    var spanLength = position - candidate.StartOffset;
                    if (spanLength >= bestLength)
                    {
                        break;
                    }

                    if (offset == candidate.StartOffset)
                    {
                        // 左边界：插到起始标记之后，仍位于修订内部。
                        bestIndex = candidate.StartIndex + 1;
                        bestLength = spanLength;
                    }
                    else if (offset == position)
                    {
                        // 右边界：插到结束标记之前，仍位于修订内部。
                        bestIndex = index;
                        bestLength = spanLength;
                    }

                    break;
                }
            }

            position += DocumentEditHelpers.GetInlineLength(inline);
        }

        if (bestIndex < 0)
        {
            return false;
        }

        var (style, styleId, hyperlink) = GetAdjacentRunFormatting(paragraph, bestIndex);
        ShiftFloatingAnchorsOnInsert(paragraph, offset, text.Length);
        paragraph.Inlines.Insert(bestIndex, new RunInline(text, style) { StyleId = styleId, Hyperlink = hyperlink });
        MergeAdjacentRuns(paragraph);
        UpdateParagraphText(paragraph);
        return true;
    }

    private void InsertInlineAtPosition(ParagraphBlock paragraph, int offset, Inline inline)
    {
        EnsureParagraphInlines(paragraph);
        var inlineLength = DocumentEditHelpers.GetInlineLength(inline);
        ShiftFloatingAnchorsOnInsert(paragraph, offset, inlineLength);
        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Inlines.Add(inline);
            UpdateParagraphText(paragraph);
            return;
        }

        var position = FindInlinePosition(paragraph, offset);
        var current = paragraph.Inlines[position.Index];
        if (current is RunInline run)
        {
            var insertAt = Math.Clamp(position.OffsetInInline, 0, run.Text.Length);
            if (insertAt <= 0)
            {
                paragraph.Inlines.Insert(position.Index, inline);
            }
            else if (insertAt >= run.Text.Length)
            {
                paragraph.Inlines.Insert(position.Index + 1, inline);
            }
            else
            {
                var beforeText = run.Text.SliceBuffer(0, insertAt);
                var afterText = run.Text.SliceBuffer(insertAt, run.Text.Length - insertAt);
                var beforeRun = new RunInline(beforeText, run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink };
                var afterRun = new RunInline(afterText, run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink };
                paragraph.Inlines.RemoveAt(position.Index);
                paragraph.Inlines.Insert(position.Index, beforeRun);
                paragraph.Inlines.Insert(position.Index + 1, inline);
                paragraph.Inlines.Insert(position.Index + 2, afterRun);
            }
        }
        else
        {
            var insertIndex = position.OffsetInInline <= 0 ? position.Index : position.Index + 1;
            paragraph.Inlines.Insert(insertIndex, inline);
        }

        NormalizeInlines(paragraph);
    }

    private void InsertInlineWithRevision(ParagraphBlock paragraph, int offset, Inline inline)
    {
        var revision = EditorRevisionHelper.CreateRevision(Document, RevisionKind.Insert);
        if (revision is null)
        {
            InsertInlineAtPosition(paragraph, offset, inline);
            return;
        }

        var inlines = new List<Inline>(3)
        {
            new RevisionStartInline(revision),
            inline,
            new RevisionEndInline(revision.Kind, revision.Id)
        };

        InsertInlineRangeAtPosition(
            paragraph,
            offset,
            inlines,
            DocumentEditHelpers.GetInlineLength(inline));
    }

    private void InsertInlineRangeAtPosition(
        ParagraphBlock paragraph,
        int offset,
        IReadOnlyList<Inline> inlines,
        int totalLength)
    {
        EnsureParagraphInlines(paragraph);
        if (totalLength > 0)
        {
            ShiftFloatingAnchorsOnInsert(paragraph, offset, totalLength);
        }

        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Inlines.AddRange(inlines);
            UpdateParagraphText(paragraph);
            return;
        }

        var position = FindInlinePosition(paragraph, offset);
        var current = paragraph.Inlines[position.Index];
        if (current is RunInline run)
        {
            var insertAt = Math.Clamp(position.OffsetInInline, 0, run.Text.Length);
            if (insertAt <= 0)
            {
                paragraph.Inlines.InsertRange(position.Index, inlines);
            }
            else if (insertAt >= run.Text.Length)
            {
                paragraph.Inlines.InsertRange(position.Index + 1, inlines);
            }
            else
            {
                var beforeText = run.Text.SliceBuffer(0, insertAt);
                var afterText = run.Text.SliceBuffer(insertAt, run.Text.Length - insertAt);
                var beforeRun = new RunInline(beforeText, run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink };
                var afterRun = new RunInline(afterText, run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink };
                paragraph.Inlines.RemoveAt(position.Index);
                paragraph.Inlines.Insert(position.Index, beforeRun);
                paragraph.Inlines.InsertRange(position.Index + 1, inlines);
                paragraph.Inlines.Insert(position.Index + 1 + inlines.Count, afterRun);
            }
        }
        else
        {
            var insertIndex = position.OffsetInInline <= 0 ? position.Index : position.Index + 1;
            paragraph.Inlines.InsertRange(insertIndex, inlines);
        }

        NormalizeInlines(paragraph);
    }

    private void InsertInlineRangeWithRevision(
        ParagraphBlock paragraph,
        int offset,
        IReadOnlyList<Inline> inlines,
        int totalLength)
    {
        var revision = EditorRevisionHelper.CreateRevision(Document, RevisionKind.Insert);
        if (revision is null)
        {
            InsertInlineRangeAtPosition(paragraph, offset, inlines, totalLength);
            return;
        }

        var wrapped = new List<Inline>(inlines.Count + 2)
        {
            new RevisionStartInline(revision)
        };
        wrapped.AddRange(inlines);
        wrapped.Add(new RevisionEndInline(revision.Kind, revision.Id));

        InsertInlineRangeAtPosition(paragraph, offset, wrapped, totalLength);
    }

    private static int GetInlineRangeLength(IReadOnlyList<Inline> inlines)
    {
        var length = 0;
        foreach (var inline in inlines)
        {
            length += DocumentEditHelpers.GetInlineLength(inline);
        }

        return length;
    }

    private void ShiftFloatingAnchorsOnInsert(ParagraphBlock paragraph, int offset, int length)
    {
        if (length <= 0 || paragraph.FloatingObjects.Count == 0)
        {
            return;
        }

        var start = new TextPosition(0, offset);
        var map = new DocumentPositionMap(StoryId, start, start, new TextPosition(0, offset + length));
        foreach (var floating in paragraph.FloatingObjects)
        {
            if (floating.Anchor.AnchorOffset is { } anchorOffset)
            {
                // 对象锚点使用右粘附，与正文位置变换应用同一规则。
                floating.Anchor.AnchorOffset = map.Map(StoryId, new TextPosition(0, anchorOffset), AnchorAffinity.Right).Offset;
            }
        }
    }


    private static void EnsureParagraphInlines(ParagraphBlock paragraph)
    {
        if (paragraph.Inlines.Count > 0)
        {
            return;
        }

        var text = paragraph.Text ?? string.Empty;
        if (text.Length > 0)
        {
            paragraph.Inlines.Add(new RunInline(text));
        }
    }

    private static void UpdateParagraphText(ParagraphBlock paragraph)
    {
        if (paragraph.Inlines.Count == 0)
        {
            return;
        }

        paragraph.Text = BuildInlineText(paragraph.Inlines);
    }

    private static string BuildInlineText(IEnumerable<Inline> inlines)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case RunInline run:
                    builder.Append(run.Text.GetText());
                    break;
                case ImageInline:
                case ShapeInline:
                case ChartInline:
                case EquationInline:
                case PageNumberInline:
                case TotalPagesInline:
                    builder.Append(DocumentConstants.ObjectReplacementChar);
                    break;
                case MetadataStartInline:
                case MetadataEndInline:
                    break;
                case FootnoteReferenceInline footnote:
                    builder.Append(footnote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case EndnoteReferenceInline endnote:
                    builder.Append(endnote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case CommentReferenceInline comment:
                    builder.Append(comment.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case FieldStartInline:
                case FieldSeparatorInline:
                case FieldEndInline:
                case BookmarkStartInline:
                case BookmarkEndInline:
                case CommentRangeStartInline:
                case CommentRangeEndInline:
                case ContentControlStartInline:
                case ContentControlEndInline:
                case RevisionStartInline:
                case RevisionEndInline:
                case RevisionRangeStartInline:
                case RevisionRangeEndInline:
                    break;
                default:
                    builder.Append(DocumentConstants.ObjectReplacementChar);
                    break;
            }
        }

        return builder.ToString();
    }

    private static InlinePosition FindInlinePosition(ParagraphBlock paragraph, int offset)
    {
        var inlines = paragraph.Inlines;
        if (inlines.Count == 0)
        {
            return new InlinePosition(0, 0, 0);
        }

        var position = 0;
        for (var i = 0; i < inlines.Count; i++)
        {
            var length = DocumentEditHelpers.GetInlineLength(inlines[i]);
            var end = position + length;
            if (offset <= end)
            {
                return new InlinePosition(i, Math.Max(0, offset - position), length);
            }

            position = end;
        }

        var lastIndex = inlines.Count - 1;
        var lastLength = DocumentEditHelpers.GetInlineLength(inlines[lastIndex]);
        return new InlinePosition(lastIndex, lastLength, lastLength);
    }

    private static RunInline CreateInsertionRun(ParagraphBlock paragraph, InlinePosition position, string text)
    {
        TextStyleProperties? style = null;
        string? styleId = null;
        HyperlinkInfo? hyperlink = null;

        if (paragraph.Inlines.Count > 0)
        {
            var current = paragraph.Inlines[position.Index];
            if (current is RunInline run && run.Text.Length > 0)
            {
                style = run.Style?.Clone();
                styleId = run.StyleId;
                hyperlink = run.Hyperlink;
            }
            else
            {
                var adjacent = GetAdjacentRunFormatting(paragraph, position.OffsetInInline <= 0 ? position.Index : position.Index + 1);
                style = adjacent.Style;
                styleId = adjacent.StyleId;
                hyperlink = adjacent.Hyperlink;
            }
        }

        return new RunInline(text, style)
        {
            StyleId = styleId,
            Hyperlink = hyperlink
        };
    }

    private int FindParagraphIndex(ParagraphBlock paragraph)
    {
        var count = 0;
        for (var i = 0; i < Document.Blocks.Count; i++)
        {
            switch (Document.Blocks[i])
            {
                case ParagraphBlock candidate:
                    if (ReferenceEquals(candidate, paragraph))
                    {
                        return count;
                    }

                    count++;
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            foreach (var candidate in cell.Paragraphs)
                            {
                                if (ReferenceEquals(candidate, paragraph))
                                {
                                    return count;
                                }

                                count++;
                            }
                        }
                    }

                    break;
            }
        }

        return Math.Clamp(Caret.ParagraphIndex, 0, Math.Max(0, this.GetParagraphCountFast() - 1));
    }

    private static void SplitInlinesAtOffset(ParagraphBlock paragraph, int offset, out List<Inline> before, out List<Inline> after)
    {
        before = new List<Inline>();
        after = new List<Inline>();

        var length = DocumentEditHelpers.GetParagraphLength(paragraph);
        var splitOffset = Math.Clamp(offset, 0, length);
        var position = 0;

        foreach (var inline in paragraph.Inlines)
        {
            var inlineLength = DocumentEditHelpers.GetInlineLength(inline);
            var end = position + inlineLength;
            if (splitOffset <= position)
            {
                after.Add(inline);
            }
            else if (splitOffset >= end)
            {
                before.Add(inline);
            }
            else if (inline is RunInline run)
            {
                var runLength = run.Text.Length;
                var splitIndex = Math.Clamp(splitOffset - position, 0, runLength);
                if (splitIndex > 0)
                {
                    before.Add(new RunInline(run.Text.SliceBuffer(0, splitIndex), run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink });
                }

                var afterLength = runLength - splitIndex;
                if (afterLength > 0)
                {
                    after.Add(new RunInline(run.Text.SliceBuffer(splitIndex, afterLength), run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink });
                }
            }
            else
            {
                before.Add(inline);
            }

            position = end;
        }
    }

    private void SplitFloatingAnchors(ParagraphBlock source, ParagraphBlock target, int splitOffset)
    {
        if (source.FloatingObjects.Count == 0)
        {
            return;
        }

        var split = new TextPosition(0, splitOffset);
        var map = new DocumentPositionMap(StoryId, split, split, new TextPosition(1, 0));
        for (var i = source.FloatingObjects.Count - 1; i >= 0; i--)
        {
            var floating = source.FloatingObjects[i];
            if (floating.Anchor.AnchorOffset is not { } anchorOffset)
            {
                continue;
            }

            var mapped = map.Map(StoryId, new TextPosition(0, anchorOffset), AnchorAffinity.Right);
            if (mapped.ParagraphIndex == 1)
            {
                floating.Anchor.AnchorOffset = mapped.Offset;
                source.FloatingObjects.RemoveAt(i);
                target.FloatingObjects.Add(floating);
            }
        }
    }

    private void DeleteRangeInParagraph(ParagraphBlock paragraph, int startOffset, int endOffset)
    {
        var length = DocumentEditHelpers.GetParagraphLength(paragraph);
        var start = Math.Clamp(startOffset, 0, length);
        var end = Math.Clamp(endOffset, 0, length);
        if (end <= start)
        {
            return;
        }

        ShiftFloatingAnchorsOnDelete(paragraph, start, end);
        // 删除包含批注引用时移除整条批注线程，避免留下无锚点的孤立批注。
        RemoveCommentsDeletedByRange(paragraph, start, end);
        if (paragraph.Inlines.Count == 0)
        {
            // 批注引用清理后可能已无内联，按当前文本长度裁剪，避免越界删除。
            var text = paragraph.Text ?? string.Empty;
            var textStart = Math.Clamp(start, 0, text.Length);
            var textEnd = Math.Clamp(end, 0, text.Length);
            if (textEnd > textStart)
            {
                paragraph.Text = text.Remove(textStart, textEnd - textStart);
            }

            return;
        }

        var newInlines = new List<Inline>(paragraph.Inlines.Count);
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var inlineLength = DocumentEditHelpers.GetInlineLength(inline);
            var inlineEnd = position + inlineLength;
            if (inline is BookmarkStartInline or BookmarkEndInline
                or CommentRangeStartInline or CommentRangeEndInline or CommentReferenceInline
                || inlineEnd <= start || position >= end)
            {
                newInlines.Add(inline);
            }
            else if (inline is RunInline run)
            {
                var runLength = run.Text.Length;
                var deleteStart = Math.Clamp(start - position, 0, runLength);
                var deleteEnd = Math.Clamp(end - position, 0, runLength);
                if (deleteStart > 0)
                {
                    newInlines.Add(new RunInline(run.Text.SliceBuffer(0, deleteStart), run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink });
                }

                var afterLength = runLength - deleteEnd;
                if (afterLength > 0)
                {
                    newInlines.Add(new RunInline(run.Text.SliceBuffer(deleteEnd, afterLength), run.Style) { StyleId = run.StyleId, Hyperlink = run.Hyperlink });
                }
            }

            position = inlineEnd;
        }

        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(newInlines);
        NormalizeInlines(paragraph);
        PruneOrphanNotes();
    }

    /// <summary>
    /// 删除范围包含批注引用标记时移除对应批注线程及全部标记。
    /// 仅覆盖范围起止标记时保留批注，由删除逻辑将其折叠为空锚点。
    /// </summary>
    private void RemoveCommentsDeletedByRange(ParagraphBlock paragraph, int startOffset, int endOffset)
    {
        DocumentEditHelpers.RemoveCommentThreadsAffectedByDeletion(Document, paragraph, startOffset, endOffset);
    }

    /// <summary>删除引用后清理无引用的脚注/尾注；修订模式下保留以便接受/拒绝。</summary>
    private void PruneOrphanNotes()
    {
        if (Document.TrackChangesEnabled
            || (Document.Footnotes.Count == 0 && Document.Endnotes.Count == 0))
        {
            return;
        }

        var footnoteIds = new HashSet<int>();
        var endnoteIds = new HashSet<int>();
        CollectNoteReferences(Document.Blocks, footnoteIds, endnoteIds);
        CollectHeaderFooterNoteReferences(Document.Header, footnoteIds, endnoteIds);
        CollectHeaderFooterNoteReferences(Document.Footer, footnoteIds, endnoteIds);
        CollectHeaderFooterNoteReferences(Document.FirstHeader, footnoteIds, endnoteIds);
        CollectHeaderFooterNoteReferences(Document.FirstFooter, footnoteIds, endnoteIds);
        CollectHeaderFooterNoteReferences(Document.EvenHeader, footnoteIds, endnoteIds);
        CollectHeaderFooterNoteReferences(Document.EvenFooter, footnoteIds, endnoteIds);
        foreach (var section in Document.Sections)
        {
            CollectHeaderFooterNoteReferences(section.Header, footnoteIds, endnoteIds);
            CollectHeaderFooterNoteReferences(section.Footer, footnoteIds, endnoteIds);
            CollectHeaderFooterNoteReferences(section.FirstHeader, footnoteIds, endnoteIds);
            CollectHeaderFooterNoteReferences(section.FirstFooter, footnoteIds, endnoteIds);
            CollectHeaderFooterNoteReferences(section.EvenHeader, footnoteIds, endnoteIds);
            CollectHeaderFooterNoteReferences(section.EvenFooter, footnoteIds, endnoteIds);
        }

        foreach (var definition in Document.Footnotes.Values)
        {
            CollectNoteReferences(definition.Blocks, footnoteIds, endnoteIds);
        }

        foreach (var definition in Document.Endnotes.Values)
        {
            CollectNoteReferences(definition.Blocks, footnoteIds, endnoteIds);
        }

        foreach (var id in Document.Footnotes.Keys.ToArray())
        {
            if (!footnoteIds.Contains(id))
            {
                Document.Footnotes.Remove(id);
            }
        }

        foreach (var id in Document.Endnotes.Keys.ToArray())
        {
            if (!endnoteIds.Contains(id))
            {
                Document.Endnotes.Remove(id);
            }
        }
    }

    private static void CollectHeaderFooterNoteReferences(
        HeaderFooter headerFooter,
        HashSet<int> footnoteIds,
        HashSet<int> endnoteIds)
    {
        CollectNoteReferences(headerFooter.Blocks, footnoteIds, endnoteIds);
    }

    private static void CollectNoteReferences(
        IEnumerable<Block> blocks,
        HashSet<int> footnoteIds,
        HashSet<int> endnoteIds)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    CollectNoteReferences(paragraph.Inlines, footnoteIds, endnoteIds);
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    foreach (var cell in row.Cells)
                    {
                        CollectNoteReferences(cell.Blocks, footnoteIds, endnoteIds);
                    }

                    break;
            }
        }
    }

    private static void CollectNoteReferences(
        IEnumerable<Inline> inlines,
        HashSet<int> footnoteIds,
        HashSet<int> endnoteIds)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case FootnoteReferenceInline footnote:
                    footnoteIds.Add(footnote.Id);
                    break;
                case EndnoteReferenceInline endnote:
                    endnoteIds.Add(endnote.Id);
                    break;
                case ShapeInline { TextBox: { } textBox }:
                    CollectNoteReferences(textBox.Blocks, footnoteIds, endnoteIds);
                    break;
            }
        }
    }

    private void ShiftFloatingAnchorsOnDelete(ParagraphBlock paragraph, int start, int end)
    {
        if (paragraph.FloatingObjects.Count == 0 || end <= start)
        {
            return;
        }

        var first = new TextPosition(0, start);
        var map = new DocumentPositionMap(StoryId, first, new TextPosition(0, end), first);
        foreach (var floating in paragraph.FloatingObjects)
        {
            if (floating.Anchor.AnchorOffset is { } anchorOffset)
            {
                floating.Anchor.AnchorOffset = map.Map(StoryId, new TextPosition(0, anchorOffset), AnchorAffinity.Right).Offset;
            }
        }
    }

    private void AppendParagraphContent(ParagraphBlock target, ParagraphBlock source)
    {
        var targetLength = DocumentEditHelpers.GetParagraphLength(target);
        if (source.Inlines.Count == 0)
        {
            var sourceText = source.Text ?? string.Empty;
            if (sourceText.Length == 0)
            {
                AppendFloatingAnchors(target, source, targetLength);
                return;
            }

            if (target.Inlines.Count == 0)
            {
                target.Text = (target.Text ?? string.Empty) + sourceText;
                AppendFloatingAnchors(target, source, targetLength);
                return;
            }

            target.Inlines.Add(new RunInline(sourceText));
            NormalizeInlines(target);
            AppendFloatingAnchors(target, source, targetLength);
            return;
        }

        EnsureParagraphInlines(target);
        foreach (var inline in source.Inlines)
        {
            target.Inlines.Add(inline);
        }

        NormalizeInlines(target);
        AppendFloatingAnchors(target, source, targetLength);
    }

    private static void AppendFloatingAnchors(ParagraphBlock target, ParagraphBlock source, int targetLength)
    {
        if (source.FloatingObjects.Count == 0)
        {
            return;
        }

        foreach (var floating in source.FloatingObjects)
        {
            if (floating.Anchor.AnchorOffset is { } anchorOffset)
            {
                floating.Anchor.AnchorOffset = anchorOffset + targetLength;
            }

            target.FloatingObjects.Add(floating);
        }

        source.FloatingObjects.Clear();
    }

    private static void NormalizeInlines(ParagraphBlock paragraph)
    {
        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Text = string.Empty;
            return;
        }

        var normalized = new List<Inline>(paragraph.Inlines.Count);
        RunInline? lastRun = null;

        foreach (var inline in paragraph.Inlines)
        {
            if (inline is RunInline run)
            {
                if (run.Text.Length == 0)
                {
                    continue;
                }

                if (lastRun is not null && AreRunsMergeable(lastRun, run))
                {
                    lastRun.Text.Append(run.Text);
                }
                else
                {
                    normalized.Add(run);
                    lastRun = run;
                }
            }
            else
            {
                normalized.Add(inline);
                lastRun = null;
            }
        }

        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(normalized);
        UpdateParagraphText(paragraph);
    }

    private static (TextStyleProperties? Style, string? StyleId) GetAdjacentRunStyle(ParagraphBlock paragraph, int insertIndex)
    {
        var inlines = paragraph.Inlines;
        for (var i = insertIndex - 1; i >= 0; i--)
        {
            if (inlines[i] is RunInline run && run.Text.Length > 0)
            {
                return (run.Style?.Clone(), run.StyleId);
            }
        }

        for (var i = insertIndex; i < inlines.Count; i++)
        {
            if (inlines[i] is RunInline run && run.Text.Length > 0)
            {
                return (run.Style?.Clone(), run.StyleId);
            }
        }

        return (null, null);
    }

    private static (TextStyleProperties? Style, string? StyleId, HyperlinkInfo? Hyperlink) GetAdjacentRunFormatting(
        ParagraphBlock paragraph,
        int insertIndex)
    {
        var inlines = paragraph.Inlines;
        for (var i = insertIndex - 1; i >= 0; i--)
        {
            if (inlines[i] is RunInline run && run.Text.Length > 0)
            {
                return (run.Style?.Clone(), run.StyleId, run.Hyperlink);
            }
        }

        for (var i = insertIndex; i < inlines.Count; i++)
        {
            if (inlines[i] is RunInline run && run.Text.Length > 0)
            {
                return (run.Style?.Clone(), run.StyleId, run.Hyperlink);
            }
        }

        return (null, null, null);
    }

    private bool ApplyDeletionRevision(TextRange range)
    {
        var revision = EditorRevisionHelper.CreateRevision(Document, RevisionKind.Delete);
        if (revision is null)
        {
            return false;
        }

        var startIndex = range.Start.ParagraphIndex;
        var endIndex = range.End.ParagraphIndex;
        if (startIndex > endIndex)
        {
            (startIndex, endIndex) = (endIndex, startIndex);
        }

        for (var i = startIndex; i <= endIndex; i++)
        {
            var paragraph = Document.GetParagraph(i);
            var paragraphLength = DocumentEditHelpers.GetParagraphLength(paragraph);
            var startOffset = i == startIndex ? range.Start.Offset : 0;
            var endOffset = i == endIndex ? range.End.Offset : paragraphLength;
            startOffset = Math.Clamp(startOffset, 0, paragraphLength);
            endOffset = Math.Clamp(endOffset, 0, paragraphLength);
            if (endOffset <= startOffset)
            {
                continue;
            }

            if (DocumentEditHelpers.WrapRangeWithRevisionMarkers(paragraph, startOffset, endOffset, revision))
            {
                NormalizeInlines(paragraph);
            }
        }

        return true;
    }

    private void MarkDeletionRange(ParagraphBlock paragraph, int startOffset, int endOffset)
    {
        var revision = EditorRevisionHelper.CreateRevision(Document, RevisionKind.Delete);
        if (revision is null)
        {
            DeleteRangeInParagraph(paragraph, startOffset, endOffset);
            return;
        }

        if (DocumentEditHelpers.WrapRangeWithRevisionMarkers(paragraph, startOffset, endOffset, revision))
        {
            NormalizeInlines(paragraph);
        }
    }

    private void InsertDeletionMarker(ParagraphBlock paragraph, int offset)
    {
        var revision = EditorRevisionHelper.CreateRevision(Document, RevisionKind.Delete);
        if (revision is null)
        {
            return;
        }

        var markers = new List<Inline>(2)
        {
            new RevisionStartInline(revision),
            new RevisionEndInline(revision.Kind, revision.Id)
        };

        InsertInlineRangeAtPosition(paragraph, offset, markers, 0);
    }

    private static bool AreRunsMergeable(RunInline left, RunInline right)
    {
        if (!string.Equals(left.StyleId, right.StyleId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (left.Style is null && right.Style is null)
        {
            return true;
        }

        if (left.Style is null || right.Style is null)
        {
            return false;
        }

        return AreTextStylesEquivalent(left.Style, right.Style);
    }

    private static bool AreTextStylesEquivalent(TextStyleProperties left, TextStyleProperties right)
    {
        return left.IsEquivalentTo(right);
    }

    private static void CopyParagraphProperties(ParagraphProperties source, ParagraphProperties target)
    {
        target.Alignment = source.Alignment;
        target.SpacingBefore = source.SpacingBefore;
        target.SpacingAfter = source.SpacingAfter;
        target.LineSpacing = source.LineSpacing;
        target.LineSpacingRule = source.LineSpacingRule;
        target.IndentLeft = source.IndentLeft;
        target.IndentRight = source.IndentRight;
        target.FirstLineIndent = source.FirstLineIndent;
        target.KeepWithNext = source.KeepWithNext;
        target.KeepLinesTogether = source.KeepLinesTogether;
        target.WidowControl = source.WidowControl;
        target.PageBreakBefore = source.PageBreakBefore;
        target.ContextualSpacing = source.ContextualSpacing;
        target.Bidi = source.Bidi;
        target.ShadingColor = source.ShadingColor;
        if (source.Borders.HasAny)
        {
            target.Borders.Top = source.Borders.Top?.Clone();
            target.Borders.Bottom = source.Borders.Bottom?.Clone();
            target.Borders.Left = source.Borders.Left?.Clone();
            target.Borders.Right = source.Borders.Right?.Clone();
        }
        target.TabStops.Clear();
        foreach (var tabStop in source.TabStops)
        {
            target.TabStops.Add(tabStop.Clone());
        }
    }

    private readonly struct InlinePosition
    {
        public int Index { get; }
        public int OffsetInInline { get; }
        public int Length { get; }

        public InlinePosition(int index, int offsetInInline, int length)
        {
            Index = index;
            OffsetInInline = offsetInInline;
            Length = length;
        }
    }

    private void OnLayoutChanged(object? sender, LayoutChangedEventArgs e)
    {
        DirtyPages = e.DirtyPages;
        DirtyVersion++;
        LastChangeKind = EditorChangeKind.Content;
        OnChanged();
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_suppressPendingStyleReset)
        {
            // 插入点或选区变化后，之前的待定输入属性不再适用。
            ClearTypingStyle();
        }

        DirtyPages = e.DirtyPages;
        DirtyVersion++;
        LastChangeKind = EditorChangeKind.Selection;
        LastDirtyParagraphIndex = null;
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
