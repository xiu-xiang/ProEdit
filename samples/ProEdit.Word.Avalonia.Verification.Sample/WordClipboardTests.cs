using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// F07 正式入口剪贴板测试：复制/剪切/粘贴、单步撤销，以及不返回陈旧文本、
/// 状态查询不访问系统剪贴板。
/// </summary>
public sealed class WordClipboardTests
{
    [AvaloniaFact]
    public void CopyPasteAndCut_UndoRestoresContent()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("剪切文本");
            Dispatcher.UIThread.RunJobs();

            // 复制 + 粘贴到末尾。
            window.KeyPress(Key.A, PrimaryModifier, PhysicalKey.A, "");
            window.KeyPress(Key.C, PrimaryModifier, PhysicalKey.C, "");
            window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyPress(Key.V, PrimaryModifier, PhysicalKey.V, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("剪切文本剪切文本", GetText(view.Document));

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("剪切文本", GetText(view.Document));

            // 剪切后文档为空，粘贴可恢复。
            window.KeyPress(Key.A, PrimaryModifier, PhysicalKey.A, "");
            window.KeyPress(Key.X, PrimaryModifier, PhysicalKey.X, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, GetText(view.Document));

            window.KeyPress(Key.V, PrimaryModifier, PhysicalKey.V, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("剪切文本", GetText(view.Document));

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("剪切文本", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ClipboardService_DoesNotReturnStaleText_AndStateDoesNotProbePlatform()
    {
        var stale = new AvaloniaClipboardService(() => null);
        stale.SetText("旧内容");
        Assert.True(stale.LastWriteFailed);
        Assert.False(stale.TryGetText(out _));

        var throwing = new AvaloniaClipboardService(
            () => throw new InvalidOperationException("状态查询不应访问系统剪贴板"));
        // CanPaste 只读取能力快照，不触发平台调用。
        Assert.True(throwing.CanPaste);
    }

    [AvaloniaFact]
    public async Task AsyncClipboardCommands_ThroughRouter_RoundTripAndUndo()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("异步剪切");
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));

            window.KeyPress(Key.A, PrimaryModifier, PhysicalKey.A, "");
            Dispatcher.UIThread.RunJobs();
            Assert.True(await router!.ExecuteAsync(EditorHomeCommandIds.Clipboard.Cut));
            Assert.Equal(string.Empty, GetText(view.Document));

            Assert.True(await router.ExecuteAsync(EditorHomeCommandIds.Clipboard.Paste));
            Assert.Equal("异步剪切", GetText(view.Document));

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("异步剪切", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    private static RawInputModifiers PrimaryModifier =>
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private static (Window Window, DocumentView View) CreateView()
    {
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        view.Focus();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    private static string GetText(Document document)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < document.ParagraphCount; index++)
        {
            builder.Append(DocumentEditHelpers.GetParagraphText(document.GetParagraph(index)));
        }

        return builder.ToString();
    }
}
