using System.Reactive;
using System.Reactive.Threading.Tasks;
using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// 查找替换对话框视图模型：不引用 Avalonia 控件，所有操作统一转发到正式编辑命令入口。
/// </summary>
public sealed class FindReplaceDialogViewModel : ReactiveObject
{
    private readonly Func<string, object?, ValueTask> _executeCommand;
    private string _findText = string.Empty;
    private string _replaceText = string.Empty;
    private bool _matchCase;
    private bool _wholeWord;
    private bool _wrap = true;
    private bool _isReplaceMode;

    public FindReplaceDialogViewModel(Func<string, object?, ValueTask> executeCommand)
    {
        _executeCommand = executeCommand ?? throw new ArgumentNullException(nameof(executeCommand));

        FindNextCommand = ReactiveCommand.CreateFromTask(FindNextAsync);
        ReplaceCommand = ReactiveCommand.CreateFromTask(ReplaceAsync);
        ReplaceAllCommand = ReactiveCommand.CreateFromTask(ReplaceAllAsync);
        CloseCommand = ReactiveCommand.CreateFromTask(CloseAsync);
    }

    /// <summary>请求关闭对话框；由宿主注册处理器。</summary>
    public Interaction<Unit, Unit> CloseRequested { get; } = new();

    public string FindText
    {
        get => _findText;
        set => this.RaiseAndSetIfChanged(ref _findText, value);
    }

    public string ReplaceText
    {
        get => _replaceText;
        set => this.RaiseAndSetIfChanged(ref _replaceText, value);
    }

    public bool MatchCase
    {
        get => _matchCase;
        set => this.RaiseAndSetIfChanged(ref _matchCase, value);
    }

    public bool WholeWord
    {
        get => _wholeWord;
        set => this.RaiseAndSetIfChanged(ref _wholeWord, value);
    }

    public bool Wrap
    {
        get => _wrap;
        set => this.RaiseAndSetIfChanged(ref _wrap, value);
    }

    /// <summary>是否显示替换区域。</summary>
    public bool IsReplaceMode
    {
        get => _isReplaceMode;
        set => this.RaiseAndSetIfChanged(ref _isReplaceMode, value);
    }

    public ReactiveCommand<Unit, Unit> FindNextCommand { get; }

    public ReactiveCommand<Unit, Unit> ReplaceCommand { get; }

    public ReactiveCommand<Unit, Unit> ReplaceAllCommand { get; }

    public ReactiveCommand<Unit, Unit> CloseCommand { get; }

    private async Task FindNextAsync()
    {
        if (string.IsNullOrEmpty(FindText))
        {
            return;
        }

        await _executeCommand(
            EditorHomeCommandIds.Editing.Find,
            new EditorFindQuery(FindText, MatchCase, WholeWord, Wrap));
    }

    private async Task ReplaceAsync()
    {
        if (string.IsNullOrEmpty(FindText))
        {
            return;
        }

        await _executeCommand(
            EditorHomeCommandIds.Editing.Replace,
            new EditorReplaceQuery(FindText, ReplaceText, MatchCase, WholeWord, Wrap));
    }

    private async Task ReplaceAllAsync()
    {
        if (string.IsNullOrEmpty(FindText))
        {
            return;
        }

        await _executeCommand(
            EditorHomeCommandIds.Editing.ReplaceAll,
            new EditorReplaceQuery(FindText, ReplaceText, MatchCase, WholeWord, Wrap));
    }

    private async Task CloseAsync()
    {
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }
}
