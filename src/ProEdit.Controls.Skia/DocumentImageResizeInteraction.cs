using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.Primitives;
using SkiaSharp;

namespace ProEdit.Controls.Skia;

// 内嵌图片的选择和八向尺寸手柄；拖动只绘制预览框，释放后提交一次共享编辑命令。
internal sealed class DocumentImageResizeInteraction(ProEditDocumentHost host) : IDisposable
{
    private DocumentLayout? _layout;
    private TextRange _selection;
    private Hit? _selected;
    private Hit? _active;
    private bool _pressed;
    private int _handle;
    private float _startX, _startY;
    private DocRect _preview;
    private readonly SKPaint _outline = new() { Color = new SKColor(35, 110, 210), Style = SKPaintStyle.Stroke, IsAntialias = true };
    private readonly SKPaint _fill = new() { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };

    public void Cancel() { _active = null; _pressed = false; }
    public DocumentImageResizeCursor CursorAt(float x, float y)
    {
        if (host.IsReadOnly) return DocumentImageResizeCursor.None;
        var hit = Selected();
        var handle = _active.HasValue ? _handle : hit.HasValue ? HandleAt(hit.Value.Bounds, x, y) : -1;
        return handle switch
        {
            0 or 4 => DocumentImageResizeCursor.DiagonalDown,
            2 or 6 => DocumentImageResizeCursor.DiagonalUp,
            1 or 5 => DocumentImageResizeCursor.Vertical,
            3 or 7 => DocumentImageResizeCursor.Horizontal,
            _ => DocumentImageResizeCursor.None
        };
    }

    public bool Handle(in EditorPointerEvent pointer)
    {
        if (host.IsReadOnly) { Cancel(); return false; }
        if (pointer.Kind == EditorPointerKind.Down && pointer.Button == EditorPointerButton.Primary)
        {
            var selected = Selected();
            var handle = selected.HasValue ? HandleAt(selected.Value.Bounds, pointer.X, pointer.Y) : -1;
            if (handle >= 0)
            {
                _active = selected; _handle = handle; _startX = pointer.X; _startY = pointer.Y;
                _preview = selected!.Value.Bounds; _pressed = true;
                return true;
            }
            if (pointer.Modifiers != EditorModifiers.None) return false;
            var clicked = FindAt(pointer.X, pointer.Y);
            if (clicked is not { } hit) return false;
            var point = new TextPosition(hit.Paragraph, hit.Offset);
            host.EditorSession.SetSelection(new TextRange(point, new TextPosition(hit.Paragraph, hit.Offset + 1)));
            _pressed = true;
            return true;
        }
        if (!_pressed) return false;
        if (pointer.Kind is not (EditorPointerKind.Move or EditorPointerKind.Up)) return false;
        if (_active is { } active)
        {
            var original = active.Bounds;
            var left = _handle is 0 or 6 or 7;
            var right = _handle is 2 or 3 or 4;
            var top = _handle is 0 or 1 or 2;
            var bottom = _handle is 4 or 5 or 6;
            var width = Math.Clamp(original.Width + (right ? pointer.X - _startX : left ? _startX - pointer.X : 0), 8, 4096);
            var height = Math.Clamp(original.Height + (bottom ? pointer.Y - _startY : top ? _startY - pointer.Y : 0), 8, 4096);
            if ((left || right) && (top || bottom) && (pointer.Modifiers & EditorModifiers.Shift) == 0)
            {
                // 四角默认等比，按住 Shift 可自由改变比例；边中点只调整一个方向。
                var sx = width / original.Width; var sy = height / original.Height;
                var scale = MathF.Abs(sx - 1) >= MathF.Abs(sy - 1) ? sx : sy;
                var maximum = MathF.Min(4096 / original.Width, 4096 / original.Height);
                var minimum = MathF.Min(MathF.Max(8 / original.Width, 8 / original.Height), maximum);
                scale = Math.Clamp(scale, minimum, maximum);
                width = original.Width * scale; height = original.Height * scale;
            }
            _preview = new DocRect(left ? original.Right - width : original.Left, top ? original.Bottom - height : original.Top, width, height);
            if (pointer.Kind == EditorPointerKind.Up)
            {
                Cancel();
                var paragraph = (uint)active.Paragraph < (uint)host.Document.ParagraphCount ? host.Document.GetParagraph(active.Paragraph) : null;
                if (paragraph is not null && (uint)active.Inline < (uint)paragraph.Inlines.Count && ReferenceEquals(paragraph.Inlines[active.Inline], active.Image)
                    && (MathF.Abs(width - original.Width) > 0.1f || MathF.Abs(height - original.Height) > 0.1f))
                    host.Commands.Dispatch(new ResizeImageCommand(active.Paragraph, active.Inline,
                        active.Image.Width * width / original.Width, active.Image.Height * height / original.Height), host.EditorSession);
            }
        }
        if (pointer.Kind == EditorPointerKind.Up) Cancel();
        return true;
    }

    public void Draw(SKCanvas canvas)
    {
        if (host.IsReadOnly) return;
        var hit = Selected();
        if (hit is null) return;
        var bounds = _active.HasValue ? _preview : hit.Value.Bounds;
        _outline.StrokeWidth = 1f / host.Zoom;
        canvas.DrawRect(bounds.X, bounds.Y, bounds.Width, bounds.Height, _outline);
        var half = 3.5f / host.Zoom;
        for (var index = 0; index < 8; index++)
        {
            var (x, y) = Point(bounds, index);
            var rectangle = new SKRect(x - half, y - half, x + half, y + half);
            canvas.DrawRect(rectangle, _fill); canvas.DrawRect(rectangle, _outline);
        }
    }

    private int HandleAt(DocRect bounds, float x, float y)
    {
        var half = 5f / host.Zoom;
        for (var index = 0; index < 8; index++)
        { var point = Point(bounds, index); if (MathF.Abs(point.X - x) <= half && MathF.Abs(point.Y - y) <= half) return index; }
        return -1;
    }
    private static (float X, float Y) Point(DocRect bounds, int index) => index switch
    {
        0 => (bounds.Left, bounds.Top), 1 => (bounds.Left + bounds.Width / 2, bounds.Top),
        2 => (bounds.Right, bounds.Top), 3 => (bounds.Right, bounds.Top + bounds.Height / 2),
        4 => (bounds.Right, bounds.Bottom), 5 => (bounds.Left + bounds.Width / 2, bounds.Bottom),
        6 => (bounds.Left, bounds.Bottom), _ => (bounds.Left, bounds.Top + bounds.Height / 2)
    };

    private Hit? Selected()
    {
        var selection = host.EditorSession.Selection.Normalize();
        if (host.EditorSession.SelectedTableCells.Count > 0) { _layout = null; _selected = null; return null; }
        if (ReferenceEquals(_layout, host.Layout) && selection.Equals(_selection)) return _selected;
        _layout = host.Layout; _selection = selection; _selected = null;
        if ((uint)selection.Start.ParagraphIndex >= (uint)host.Document.ParagraphCount || selection.Start.ParagraphIndex != selection.End.ParagraphIndex || selection.End.Offset != selection.Start.Offset + 1) return null;
        var paragraph = host.Document.GetParagraph(selection.Start.ParagraphIndex);
        var offset = 0;
        for (var index = 0; index < paragraph.Inlines.Count; index++)
        {
            var inline = paragraph.Inlines[index];
            if (offset == selection.Start.Offset && inline is ImageInline image)
                foreach (var line in host.Layout.Lines)
                foreach (var item in line.Images)
                    if (ReferenceEquals(item.Image, image) && item.Width > 0 && item.Height > 0 && MathF.Abs(image.Rotation % 360) < 0.01f) return _selected = BuildHit(line, item, index, offset);
            offset += DocumentEditHelpers.GetInlineLength(inline);
        }
        return null;
    }
    private Hit? FindAt(float x, float y)
    {
        for (var lineIndex = host.Layout.Lines.Count - 1; lineIndex >= 0; lineIndex--)
        {
            var line = host.Layout.Lines[lineIndex];
            foreach (var item in line.Images)
            {
                var bounds = Bounds(line, item);
                if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.Contains(x, y) || MathF.Abs(item.Image.Rotation % 360) > 0.01f) continue;
                var paragraph = host.Document.GetParagraph(line.ParagraphIndex);
                var offset = 0;
                for (var index = 0; index < paragraph.Inlines.Count; index++)
                {
                    if (ReferenceEquals(paragraph.Inlines[index], item.Image)) return BuildHit(line, item, index, offset);
                    offset += DocumentEditHelpers.GetInlineLength(paragraph.Inlines[index]);
                }
            }
        }
        return null;
    }
    private static DocRect Bounds(LayoutLine line, LayoutImage image) => new(line.X + image.X, line.Y + line.Ascent - image.Height, image.Width, image.Height);
    private static Hit BuildHit(LayoutLine line, LayoutImage image, int inline, int offset) => new(image.Image, line.ParagraphIndex, inline, offset, Bounds(line, image));
    public void Dispose() { _outline.Dispose(); _fill.Dispose(); }
    private readonly record struct Hit(ImageInline Image, int Paragraph, int Inline, int Offset, DocRect Bounds);
}

/// <summary>图片尺寸手柄对应的鼠标光标方向。</summary>
public enum DocumentImageResizeCursor
{
    /// <summary>没有图片尺寸手柄。</summary>
    None,
    /// <summary>水平方向。</summary>
    Horizontal,
    /// <summary>垂直方向。</summary>
    Vertical,
    /// <summary>左上至右下。</summary>
    DiagonalDown,
    /// <summary>左下至右上。</summary>
    DiagonalUp
}
