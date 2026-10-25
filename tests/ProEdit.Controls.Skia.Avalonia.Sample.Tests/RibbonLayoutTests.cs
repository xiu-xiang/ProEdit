using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using Xunit;

namespace ProEdit.Controls.Skia.Avalonia.Sample.Tests;

// 验证真实按钮切换后文档获得空间，同时不重建编辑器或丢失选区。
public sealed class RibbonLayoutTests
{
    [AvaloniaFact]
    public void ClickingRibbonToggleReclaimsDocumentHeightAndPreservesSelection()
    {
        var model = new SampleEditorViewModel(new Platform());
        var window = new MainWindow { DataContext = model, Width = 1280, Height = 900 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var editor = window.GetVisualDescendants().OfType<ProEditDocumentEditor>().Single();
            var toggle = window.FindControl<Button>("RibbonToggle")!;
            var toolbar = window.FindControl<StackPanel>("RibbonContent")!;
            var viewToolbar = window.FindControl<Border>("ViewToolbar")!;
            Assert.False(model.IsRibbonExpanded);
            Assert.False(toolbar.IsVisible);
            Assert.False(viewToolbar.IsVisible);
            var document = editor.DocumentHost.Document;
            editor.DocumentHost.SelectAll();
            var selection = editor.DocumentHost.EditorSession.Selection;
            var compactHeight = editor.Bounds.Height;
            void ClickToggle()
            {
                var point = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            ClickToggle();
            Assert.True(model.IsRibbonExpanded);
            Assert.True(toolbar.IsVisible);
            Assert.True(viewToolbar.IsVisible);
            Assert.Contains("收起", toggle.Content!.ToString());
            Assert.True(compactHeight > editor.Bounds.Height + 100, "收起功能区应显著增加中央文档的可用高度。");
            ClickToggle();
            Assert.False(model.IsRibbonExpanded);
            Assert.Equal(compactHeight, editor.Bounds.Height, 1);
            Assert.Same(document, editor.DocumentHost.Document);
            Assert.Equal(selection, editor.DocumentHost.EditorSession.Selection);
            Assert.Contains(window.GetVisualDescendants().OfType<MenuItem>(), item => Equals(item.Header, "文件") && item.IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }

    private sealed class Platform : ISamplePlatformService
    {
        public Task<Document?> ImportAsync() => Task.FromResult<Document?>(null);
        public Task<bool> ExportAsync(Document document) => Task.FromResult(false);
        public Task<bool> SaveAsync(Document document, bool saveAs) => Task.FromResult(false);
        public void ResetSaveTarget() { }
        public Task<string?> ReadTextAsync() => Task.FromResult<string?>(null);
        public Task WriteTextAsync(string text) => Task.CompletedTask;
    }
}
