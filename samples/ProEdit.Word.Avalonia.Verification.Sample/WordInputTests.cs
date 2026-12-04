using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// F05 正式入口输入测试：经真实 DocumentView、Headless 文本提交与快捷键验证输入、
/// 字素删除、Shift 选区和撤销重做。真机 IME 候选窗仍需人工验收。
/// </summary>
public sealed class WordInputTests
{
    [AvaloniaFact]
    public void ChineseEnglishAndSurrogateText_IsInsertedAndUndoable()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("中文abc𠀀");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("中文abc𠀀", GetText(view.Document));
            Assert.Equal("中文abc𠀀".Length, view.Caret.Offset);

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, GetText(view.Document));

            window.KeyPress(Key.Y, PrimaryModifier, PhysicalKey.Y, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("中文abc𠀀", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Backspace_RemovesWholeEmoji_AndUndoRestoresIt()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("A😀");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("A😀", GetText(view.Document));

            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("A", GetText(view.Document));
            Assert.Equal(1, view.Caret.Offset);

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("A😀", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ShiftRight_ExtendsSelection_AndTypingReplacesIt()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("abc");
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Home, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.None, "");
            window.KeyPress(Key.Right, RawInputModifiers.Shift, PhysicalKey.None, "");
            Dispatcher.UIThread.RunJobs();

            var selection = view.Selection;
            Assert.Equal(0, selection.Start.Offset);
            Assert.Equal(2, selection.End.Offset);

            window.KeyTextInput("X");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Xc", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SelectAllThenType_ReplacesDocumentAsOneStep()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("原文");
            Dispatcher.UIThread.RunJobs();

            window.KeyPress(Key.A, PrimaryModifier, PhysicalKey.A, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, view.Selection.End.Offset - view.Selection.Start.Offset);

            window.KeyTextInput("替换");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("替换", GetText(view.Document));

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("原文", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void InputMethodPreedit_DoesNotChangeDocument_AndCommitIsSingleUndoStep()
    {
        var (window, view) = CreateView();
        try
        {
            var client = RequestInputMethodClient(view);
            Assert.NotNull(client);

            client!.SetPreeditText("zhong", 5);
            Assert.True(client.CursorRectangle.Width > 0);
            Assert.Equal(string.Empty, GetText(view.Document));

            // 组合期间 Enter/退格/方向键由输入法拥有，不得修改文档或光标。
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.None, "");
            window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.None, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, GetText(view.Document));
            Assert.Equal(0, view.Caret.Offset);

            window.KeyTextInput("中文");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("中文", GetText(view.Document));

            window.KeyPress(Key.Z, PrimaryModifier, PhysicalKey.Z, "");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(string.Empty, GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ReadOnlyDocument_DoesNotProvideInputMethodClient()
    {
        var (window, view) = CreateView();
        try
        {
            view.IsReadOnly = true;
            Assert.Null(RequestInputMethodClient(view));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void MovingCaretCancelsStaleComposition()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("原文");
            Dispatcher.UIThread.RunJobs();

            var client = RequestInputMethodClient(view);
            Assert.NotNull(client);
            client!.SetPreeditText("zhong");
            Assert.NotEmpty(client.SurroundingText);

            view.GoToPosition(new TextPosition(0, 0));
            Dispatcher.UIThread.RunJobs();

            window.KeyTextInput("新");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("新原文", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    private static TextInputMethodClient? RequestInputMethodClient(DocumentView view)
    {
        var request = new TextInputMethodClientRequestedEventArgs
        {
            RoutedEvent = InputElement.TextInputMethodClientRequestedEvent
        };
        view.RaiseEvent(request);
        return request.Client;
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
