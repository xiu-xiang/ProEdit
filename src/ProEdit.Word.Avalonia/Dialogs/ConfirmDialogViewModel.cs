using System.Reactive;
using System.Reactive.Threading.Tasks;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>确认对话框视图模型：只暴露确认/取消命令与关闭交互，不引用 Avalonia 控件。</summary>
public sealed class ConfirmDialogViewModel : ReactiveObject
{
    private string _title = string.Empty;
    private string _message = string.Empty;

    public ConfirmDialogViewModel()
    {
        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        CancelCommand = ReactiveCommand.CreateFromTask(CancelAsync);
    }

    /// <summary>请求宿主关闭对话框。</summary>
    public Interaction<bool, Unit> CloseRequested { get; } = new();

    public string Title
    {
        get => _title;
        set => this.RaiseAndSetIfChanged(ref _title, value);
    }

    public string Message
    {
        get => _message;
        set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    private async Task ConfirmAsync()
    {
        await CloseRequested.Handle(true).ToTask().ConfigureAwait(true);
    }

    private async Task CancelAsync()
    {
        await CloseRequested.Handle(false).ToTask().ConfigureAwait(true);
    }
}
