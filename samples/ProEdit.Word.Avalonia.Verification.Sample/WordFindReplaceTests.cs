using System.Reactive.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// F08 正式入口查找替换测试：命令路由、一次撤销、查找选区与焦点保持、对话框视图模型。
/// </summary>
public sealed class WordFindReplaceTests
{
    [AvaloniaFact]
    public async Task CommandRoute_ReplaceAll_UndoRestoresAll()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("cat cat");
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<IUndoRedoService>(out var undo));

            var executed = await router!.ExecuteAsync(
                EditorHomeCommandIds.Editing.ReplaceAll,
                new EditorReplaceQuery("cat", "dog"));

            Assert.True(executed);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("dog dog", GetText(view.Document));

            await undo!.UndoAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("cat cat", GetText(view.Document));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CommandRoute_FindSelectsMatchWithoutStealingEditorFocus()
    {
        var (window, view) = CreateView();
        try
        {
            window.KeyTextInput("alpha beta");
            Dispatcher.UIThread.RunJobs();
            view.Focus();
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<ISelectionState>(out var selectionState));

            var executed = await router!.ExecuteAsync(
                EditorHomeCommandIds.Editing.Find,
                new EditorFindQuery("beta"));

            Assert.True(executed);
            Dispatcher.UIThread.RunJobs();

            var snapshot = selectionState!.GetSnapshot();
            Assert.Equal(new TextRange(new TextPosition(0, 6), new TextPosition(0, 10)), snapshot.Selection);
            // 查找命令只更新选区，不应把焦点从编辑器/面板抢走。
            Assert.True(view.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task DialogViewModel_BuildsQueriesAndDispatchesCommands()
    {
        string? commandId = null;
        object? payload = null;
        var calls = 0;

        var viewModel = new FindReplaceDialogViewModel((id, value) =>
        {
            commandId = id;
            payload = value;
            calls++;
            return ValueTask.CompletedTask;
        })
        {
            FindText = "cat",
            ReplaceText = "dog",
            MatchCase = true,
            WholeWord = true,
            Wrap = false
        };

        await viewModel.ReplaceAllCommand.Execute();

        Assert.Equal(1, calls);
        Assert.Equal(EditorHomeCommandIds.Editing.ReplaceAll, commandId);
        var query = Assert.IsType<EditorReplaceQuery>(payload);
        Assert.Equal("cat", query.Text);
        Assert.Equal("dog", query.Replacement);
        Assert.True(query.MatchCase);
        Assert.True(query.WholeWord);
        Assert.False(query.Wrap);

        // 空查询不触发命令。
        viewModel.FindText = string.Empty;
        await viewModel.FindNextCommand.Execute();
        Assert.Equal(1, calls);
    }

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
