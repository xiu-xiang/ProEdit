using System.Reactive.Linq;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ProEdit.Controls.Skia.Avalonia.Sample;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ReactiveUI.Avalonia;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ProEdit.Controls.Skia.Avalonia.Sample.Tests.TestAppBuilder))]

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 以真实 XAML 和无界面平台验证示例，而非只检查命令属性存在。
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseReactiveUI(static _ => { }).UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class SampleEditorTests
{
    [AvaloniaFact]
    public async Task MouseDragSelectsImportedTableTextAfterZoomAndScroll()
    {
        var document = new Document();
        document.Blocks.Clear();
        var table = new TableBlock(new[]
        {
            new TableRow(new[] { new TableCell(new[] { new ParagraphBlock("横向选择测试") }) })
        });
        table.Properties.LayoutMode = TableLayoutMode.Fixed;
        table.Properties.ColumnWidths.Add(300f);
        document.Blocks.Add(table);
        var model = new SampleEditorViewModel(new FakePlatform { Imported = document });
        var window = new MainWindow { DataContext = model, Width = 960, Height = 900 };
        try
        {
            window.Show();
            await model.ImportCommand.Execute();
            Dispatcher.UIThread.RunJobs();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var host = editor.DocumentHost;
            host.SetZoom(1.5f);
            host.SetScroll(20f, 40f);
            Dispatcher.UIThread.RunJobs();
            var line = host.Layout.Tables[0].Cells[0].Lines[0];
            var first = host.DocumentToScreen(line.X + 0.1f, line.Y + line.LineHeight / 2f);
            var last = host.DocumentToScreen(line.X + line.Width - 0.1f, line.Y + line.LineHeight / 2f);
            var start = editor.TranslatePoint(new Point(first.X, first.Y), window)!.Value;
            var end = editor.TranslatePoint(new Point(last.X, last.Y), window)!.Value;
            // 在真实窗口上模拟按下、横向拖动及释放，覆盖缩放和滚动后的坐标转换。
            var scrollX = host.ScrollX;
            var scrollY = host.ScrollY;
            window.MouseDown(start, MouseButton.Left);
            Assert.Equal(scrollX, host.ScrollX);
            Assert.Equal(scrollY, host.ScrollY);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(host.TryGetService<ISelectionTextService>(out var text));
            Assert.True(text.TryGetSelectionText(out var selected));
            Assert.Equal("横向选择测试", selected);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void NarrowChineseTableLinesStayInsideCellsAndRemainSelectable()
    {
        // 保留报告中的中文、合并延续格和窄列结构，不依赖用户的私有文件。
        var document = new Document();
        document.Blocks.Clear();
        document.DefaultTextStyle.FontSize = 14f;
        var origin = new TableCell(new[] { new ParagraphBlock("证实已开发正常生产（PDP）") }) { VerticalMerge = TableCellVerticalMerge.Restart };
        var continuation = new TableCell(new[] { new ParagraphBlock() }) { VerticalMerge = TableCellVerticalMerge.Continue };
        var table = new TableBlock(new[]
        {
            new TableRow(new[] { origin, new TableCell(new[] { new ParagraphBlock("最终可采量") }) }),
            new TableRow(new[] { continuation, new TableCell(new[] { new ParagraphBlock("地质储量") }) })
        });
        table.Properties.LayoutMode = TableLayoutMode.Fixed;
        table.Properties.ColumnWidths.AddRange(new[] { 78f, 64f });
        document.Blocks.Add(table);
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        // 通过真实 DOCX 读写路径覆盖导入后段落索引与绘制文本的对应关系。
        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        stream.Position = 0;
        host.LoadDocument(new DocxImporter().Load(stream));
        foreach (var cell in Assert.Single(host.Layout.Tables).Cells)
        foreach (var line in cell.Lines)
        {
            Assert.True(line.X + line.Width <= cell.Bounds.Right + 0.1f, $"文本超出单元格：{line.Text}");
            if (line.Length < 2) continue;
            var y = line.Y + line.LineHeight / 2f;
            host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Down, line.X + 0.1f, y, EditorPointerButton.Primary, EditorModifiers.None, 1));
            host.HandlePointer(new EditorPointerEvent(EditorPointerKind.Move, line.X + line.Width - 0.1f, y, EditorPointerButton.Primary, EditorModifiers.None, 0));
            var selection = host.EditorSession.Selection.Normalize();
            Assert.Equal(line.ParagraphIndex, selection.Start.ParagraphIndex);
            Assert.Equal(line.ParagraphIndex, selection.End.ParagraphIndex);
            Assert.True(selection.End.Offset > selection.Start.Offset);
        }
    }

    [AvaloniaFact]
    public void ToolbarTextRemainsReadableInBothThemes()
    {
        var window = new MainWindow { DataContext = new SampleEditorViewModel(new FakePlatform()) };
        try
        {
            window.Show();
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                Dispatcher.UIThread.RunJobs();
                var label = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "字体" && text.Parent is StackPanel);
                var toolbar = label.GetVisualAncestors().OfType<StackPanel>().First(panel => Grid.GetRow(panel) == 1);
                var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color;
                var background = Assert.IsAssignableFrom<ISolidColorBrush>(toolbar.Background).Color;
                var contrast = Contrast(foreground, background);
                Assert.True(contrast >= 4.5, $"{theme} 主题工具栏文字对比度为 {contrast:F2}，低于 4.5。");
            }
        }
        finally { window.Close(); }
    }

    // 按相对亮度检查真实主题前景色与功能区背景，防止白字白底回归。
    private static double Contrast(Color foreground, Color background)
    {
        static double Channel(byte value)
        {
            var normalized = value / 255d;
            return normalized <= 0.04045 ? normalized / 12.92 : Math.Pow((normalized + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        var first = Luminance(foreground);
        var second = Luminance(background);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    [AvaloniaFact]
    public void EditorShortcutUsesSystemClipboardService()
    {
        var platform = new FakePlatform();
        var model = new SampleEditorViewModel(platform);
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            editor.Focus();
            editor.DocumentHost.SelectAll();
            // 使用 Headless 输入辅助方法验证真实路由，而非直接调用命令。
            window.KeyPress(Key.C, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control, PhysicalKey.C, "");
            Dispatcher.UIThread.RunJobs();
            Assert.False(string.IsNullOrEmpty(platform.Text));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FindReplaceAndSymbolCommandsChangeDocument()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("alpha alpha");
        var model = CreateModel(host);
        model.FindText = "alpha";
        model.Replacement = "beta";
        await model.FindCommand.Execute();
        Assert.Contains("已找到", model.Status);
        await model.ReplaceCommand.Execute();
        Assert.Equal("beta beta", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
        host.SelectAll();
        model.Symbol = "Ω";
        await model.InsertSymbolCommand.Execute();
        Assert.Equal("Ω", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
    }

    [AvaloniaFact]
    public void WindowConnectsEditorAndShowsMenus()
    {
        var model = new SampleEditorViewModel(new FakePlatform());
        var window = new MainWindow { DataContext = model };
        try
        {
            window.Show();
            Assert.Single(window.GetVisualDescendants().OfType<ProEditDocumentEditor>());
            Assert.Empty(window.GetVisualDescendants().OfType<ProEditDocumentViewer>());
            Assert.NotEmpty(model.Styles);
            Assert.Contains(window.GetVisualDescendants().OfType<MenuItem>(), item => Equals(item.Header, "文件"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FontCommandChangesSelectionAndUndoRestoresIt()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("测试文本");
        host.SelectAll();
        var model = CreateModel(host);
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Font.BoldToggle);
        Assert.True(host.Services.GetRequired<IFormattingState>().GetSnapshot().Bold.Value);
        await model.ExecuteCommand.Execute(EditorHomeCommandIds.Editing.Undo);
        Assert.False(host.Services.GetRequired<IFormattingState>().GetSnapshot().Bold.Value);
    }

    [AvaloniaFact]
    public async Task ImportReplacesDocumentAndExportContainsLatestEdits()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        var imported = CreateDocument("导入内容");
        var platform = new FakePlatform { Imported = imported };
        var model = CreateModel(host, platform);
        await model.ImportCommand.Execute();
        Assert.Same(imported, host.Document);
        host.SelectAll();
        host.InsertText("编辑后的内容");
        await model.ExportCommand.Execute();
        Assert.NotNull(platform.Exported);
        Assert.NotSame(host.Document, platform.Exported);
        using var buffer = new MemoryStream();
        new DocxExporter().Save(platform.Exported!, buffer);
        buffer.Position = 0;
        var reopened = new DocxImporter().Load(buffer);
        Assert.Equal("编辑后的内容", DocumentEditHelpers.GetParagraphText(reopened.GetParagraph(0)));
    }

    [AvaloniaFact]
    public async Task CancelledAndFailedImportPreserveCurrentDocument()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        var original = host.Document;
        var platform = new FakePlatform();
        var model = CreateModel(host, platform);
        await model.ImportCommand.Execute();
        Assert.Same(original, host.Document);
        Assert.Contains("取消", model.Status);
        platform.Fail = true;
        await model.ImportCommand.Execute();
        Assert.Same(original, host.Document);
        Assert.Contains("失败", model.Status);
        Assert.True(model.IsAvailable);
    }

    [AvaloniaFact]
    public async Task ClipboardAndReadOnlyCommandsRespectSelection()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        host.InsertText("剪贴板内容");
        host.SelectAll();
        var platform = new FakePlatform();
        var model = CreateModel(host, platform);
        await model.ClipboardCommand.Execute("copy");
        Assert.Equal("剪贴板内容", platform.Text);
        host.IsReadOnly = true;
        await model.ClipboardCommand.Execute("cut");
        Assert.Contains("只读", model.Status);
        Assert.Equal("剪贴板内容", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
        host.IsReadOnly = false;
        await model.ClipboardCommand.Execute("paste");
        Assert.Equal("剪贴板内容", DocumentEditHelpers.GetParagraphText(host.Document.GetParagraph(0)));
    }

    [AvaloniaFact]
    public async Task InvalidFontSizeDoesNotChangeDocument()
    {
        using var host = new ProEditDocumentHost { IsReadOnly = false };
        var model = CreateModel(host);
        model.FontSize = "NaN";
        await model.ApplyFontCommand.Execute();
        Assert.Contains("字号", model.Status);
        Assert.True(model.IsAvailable);
    }

    private static SampleEditorViewModel CreateModel(ProEditDocumentHost host, FakePlatform? platform = null)
    {
        var model = new SampleEditorViewModel(platform ?? new FakePlatform());
        model.Connect(host);
        return model;
    }

    private static Document CreateDocument(string text)
    {
        var document = new Document();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline(text));
        document.Blocks.Add(paragraph);
        return document;
    }

    // 可控平台替身覆盖取消、失败和成功路径，避免测试弹出系统对话框。
    private sealed class FakePlatform : ISamplePlatformService
    {
        public Document? Imported { get; set; }
        public Document? Exported { get; private set; }
        public string? Text { get; set; }
        public bool Fail { get; set; }
        public Task<Document?> ImportAsync() => Fail ? throw new IOException("测试导入失败") : Task.FromResult(Imported);
        public Task<bool> ExportAsync(Document document) { Exported = document; return Task.FromResult(true); }
        public Task<bool> SaveAsync(Document document, bool saveAs) { Exported = document; return Task.FromResult(true); }
        public void ResetSaveTarget() { }
        public Task<string?> ReadTextAsync() => Task.FromResult(Text);
        public Task WriteTextAsync(string text) { Text = text; return Task.CompletedTask; }
    }
}

