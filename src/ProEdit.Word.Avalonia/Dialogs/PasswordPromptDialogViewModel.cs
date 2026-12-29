using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// 单密码输入对话框视图模型（打开加密文档、证书私钥口令等）。
/// 输入校验失败时在对话框内显示具体原因，不关闭窗口。
/// </summary>
public sealed class PasswordPromptDialogViewModel : ReactiveObject
{
    private string _password = string.Empty;
    private string _confirmPassword = string.Empty;
    private string _errorMessage;
    private bool _confirmed;

    public PasswordPromptDialogViewModel(
        string title,
        string message,
        bool requireConfirmation = false,
        bool allowEmpty = false,
        string? errorMessage = null)
    {
        Title = string.IsNullOrWhiteSpace(title) ? "输入密码" : title;
        Message = message ?? string.Empty;
        RequireConfirmation = requireConfirmation;
        AllowEmpty = allowEmpty;
        _errorMessage = errorMessage ?? string.Empty;

        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        CancelCommand = ReactiveCommand.CreateFromTask(CancelAsync);
    }

    public string Title { get; }

    public string Message { get; }

    public bool RequireConfirmation { get; }

    public bool AllowEmpty { get; }

    public string Password
    {
        get => _password;
        set => this.RaiseAndSetIfChanged(ref _password, value ?? string.Empty);
    }

    public string ConfirmPassword
    {
        get => _confirmPassword;
        set => this.RaiseAndSetIfChanged(ref _confirmPassword, value ?? string.Empty);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set => this.RaiseAndSetIfChanged(ref _errorMessage, value ?? string.Empty);
    }

    public bool Confirmed => _confirmed;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    public Interaction<Unit, Unit> CloseRequested { get; } = new();

    private async Task ConfirmAsync()
    {
        if (!AllowEmpty && string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "请输入密码。";
            return;
        }

        if (RequireConfirmation && !string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "两次输入的密码不一致，请重新输入。";
            return;
        }

        ErrorMessage = string.Empty;
        _confirmed = true;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private async Task CancelAsync()
    {
        _confirmed = false;
        ErrorMessage = string.Empty;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }
}
