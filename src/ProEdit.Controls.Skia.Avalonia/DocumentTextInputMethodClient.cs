using System.Globalization;
using Avalonia;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Controls.Skia;

namespace ProEdit.Controls.Skia.Avalonia;

// 将 Avalonia 原生输入法协议适配到编辑会话；预编辑只绘制，不进入文档或撤销栈。
internal sealed class DocumentTextInputMethodClient(ProEditDocumentControlBase owner, ProEditDocumentHost host) : TextInputMethodClient
{
    private string _preedit = "";
    private int _cursor;
    private FormattedText? _formatted;
    private double _prefixWidth;
    private Document? _compositionDocument;
    private TextRange _compositionSelection;
    private bool _settingSelection;
    public bool IsComposing => _preedit.Length > 0;
    public override Visual TextViewVisual => owner;
    public override bool SupportsPreedit => true;
    public override bool SupportsSurroundingText => host.EditorSession.SelectedTableCells.Count == 0 &&
        host.EditorSession.Selection.Start.ParagraphIndex == host.EditorSession.Selection.End.ParagraphIndex;
    public override string SurroundingText => host.Document.ParagraphCount == 0 ? "" :
        DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(host.EditorSession.Caret.ParagraphIndex));
    public override TextSelection Selection
    {
        get
        {
            var selection = host.EditorSession.Selection;
            return SupportsSurroundingText ? new TextSelection(selection.Start.Offset, selection.End.Offset) :
                new TextSelection(host.EditorSession.Caret.Offset, host.EditorSession.Caret.Offset);
        }
        set
        {
            if (host.IsReadOnly || !SupportsSurroundingText) return;
            var length = SurroundingText.Length;
            var paragraph = host.EditorSession.Caret.ParagraphIndex;
            var range = new TextRange(new TextPosition(paragraph, Math.Clamp(value.Start, 0, length)), new TextPosition(paragraph, Math.Clamp(value.End, 0, length)));
            if (range.Equals(host.EditorSession.Selection)) return;
            _settingSelection = true;
            try
            {
                host.EditorSession.SetSelection(range);
                if (IsComposing) _compositionSelection = host.EditorSession.Selection;
            }
            finally { _settingSelection = false; }
            RaiseCursorRectangleChanged();
        }
    }
    public override Rect CursorRectangle
    {
        get
        {
            var rectangle = BaseRectangle();
            if (IsComposing) { EnsureFormatted(); rectangle = rectangle.WithX(rectangle.X + _prefixWidth); }
            return rectangle;
        }
    }

    private Rect BaseRectangle()
    {
        var position = IsComposing ? _compositionSelection.Normalize().Start : host.EditorSession.Caret;
        if (!host.EditorSession.TryGetCaretPoint(position, out var point, out var index))
            if (!host.EditorSession.TryGetCaretPoint(out point, out index)) return new Rect(0, 0, 1, 18);
        var screen = host.DocumentToScreen(point.X, point.Y);
        var height = index >= 0 && index < host.Layout.Lines.Count ? host.Layout.Lines[index].LineHeight : host.Document.DefaultTextStyle.FontSize * 1.2f;
        return new Rect(screen.X, screen.Y, Math.Max(1, host.Zoom), Math.Max(1, height * host.Zoom));
    }

    public override void SetPreeditText(string? text) => SetPreeditText(text, null);
    public override void SetPreeditText(string? text, int? cursorPos)
    {
        if (host.IsReadOnly) { Cancel(false); return; }
        if (!IsComposing)
        {
            _compositionDocument = host.Document;
            _compositionSelection = host.EditorSession.Selection;
        }
        _preedit = text ?? "";
        _cursor = Math.Clamp(cursorPos ?? _preedit.Length, 0, _preedit.Length);
        _formatted = null;
        RaiseCursorRectangleChanged();
        owner.InvalidateVisual();
    }

    public void Cancel(bool reset)
    {
        var composing = IsComposing;
        _preedit = "";
        _formatted = null;
        _prefixWidth = 0;
        _compositionDocument = null;
        if (reset && composing) RequestReset();
        if (composing) { RaiseCursorRectangleChanged(); owner.InvalidateVisual(); }
    }

    public void NotifyDocumentChanged()
    {
        // 外部移动插入点、加载文档或失去编辑权限时取消旧组合，防止提交到错误位置。
        if (IsComposing && !_settingSelection && (host.IsReadOnly || !ReferenceEquals(host.Document, _compositionDocument) || !host.EditorSession.Selection.Equals(_compositionSelection))) Cancel(true);
        _formatted = null;
        RaiseSurroundingTextChanged();
        RaiseSelectionChanged();
        RaiseCursorRectangleChanged();
    }
    public void NotifyViewportChanged()
    {
        _formatted = null;
        RaiseCursorRectangleChanged();
    }

    public void Draw(DrawingContext context)
    {
        if (!IsComposing || host.IsReadOnly) return;
        EnsureFormatted();
        var rectangle = BaseRectangle();
        var y = rectangle.Y + Math.Max(0, (rectangle.Height - _formatted!.Height) / 2);
        var area = new Rect(rectangle.X, y, Math.Max(2, _formatted.WidthIncludingTrailingWhitespace), _formatted.Height);
        using (context.PushClip(new Rect(owner.Bounds.Size)))
        {
            context.DrawRectangle(Brushes.White, null, area);
            context.DrawText(_formatted, area.TopLeft);
            var pen = new Pen(Brushes.DodgerBlue, 1);
            context.DrawLine(pen, area.BottomLeft, area.BottomRight);
            context.DrawLine(pen, new Point(area.X + _prefixWidth, area.Top), new Point(area.X + _prefixWidth, area.Bottom));
        }
    }

    private void EnsureFormatted()
    {
        if (_formatted is not null) return;
        var style = host.Document.DefaultTextStyle;
        var position = IsComposing ? _compositionSelection.Normalize().Start : host.EditorSession.Caret;
        if (host.EditorSession.TryGetCaretPoint(position, out _, out var index) && index >= 0 && index < host.Layout.Lines.Count)
        {
            var line = host.Layout.Lines[index];
            var offset = position.Offset - line.StartOffset;
            var consumed = 0;
            foreach (var run in line.Runs)
            {
                style = run.Style;
                consumed += run.Length;
                if (offset <= consumed) break;
            }
        }
        var face = new Typeface(style.FontFamilyEastAsia ?? style.FontFamily,
            style.FontStyle == DocFontStyle.Italic ? FontStyle.Italic : FontStyle.Normal,
            style.FontWeight == DocFontWeight.Bold ? FontWeight.Bold : FontWeight.Normal);
        var size = Math.Max(1, style.FontSize * host.Zoom);
        _formatted = Format(_preedit, face, size);
        _prefixWidth = _cursor == 0 ? 0 : _cursor == _preedit.Length ? _formatted.WidthIncludingTrailingWhitespace : Format(_preedit[.._cursor], face, size).WidthIncludingTrailingWhitespace;
    }
    private static FormattedText Format(string text, Typeface face, double size) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, Brushes.Black);
}
