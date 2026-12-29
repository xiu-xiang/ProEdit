using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>“设置文档密码”对话框结果；RemovePassword 为 true 时表示移除密码。</summary>
public sealed record DocumentPasswordDialogResult(bool RemovePassword, string? Password);

/// <summary>
/// “设置文档密码”对话框视图模型：校验两次密码一致，并支持对已加密文档移除密码。
/// 密码只保存在当前内存会话中，不写入日志。
/// </summary>
public sealed class DocumentPasswordDialogViewModel : ReactiveObject
{
    private string _password = string.Empty;
    private string _confirmPassword = string.Empty;
    private string _errorMessage = string.Empty;
    private bool _confirmed;
    private bool _removeRequested;

    public DocumentPasswordDialogViewModel(bool isCurrentlyEncrypted)
    {
        IsCurrentlyEncrypted = isCurrentlyEncrypted;
        Note = isCurrentlyEncrypted
            ? "文档当前已加密。可输入新密码更改密码，或移除密码后保存为未加密文件。加密文档默认禁用明文恢复快照。"
            : "设置密码后，保存文档时将使用 Word 兼容的 AES-256 加密写入。密码仅保留在当前会话内存中，不写入日志或恢复副本。";
        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        RemoveCommand = ReactiveCommand.CreateFromTask(RemoveAsync, Observable.Return(isCurrentlyEncrypted));
        CancelCommand = ReactiveCommand.CreateFromTask(CancelAsync);
    }

    public bool IsCurrentlyEncrypted { get; }

    public string Note { get; }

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

    public bool RemoveRequested => _removeRequested;

    /// <summary>对话框结果；未确认或已取消时为 null。</summary>
    public DocumentPasswordDialogResult? Result => _confirmed
        ? _removeRequested
            ? new DocumentPasswordDialogResult(true, null)
            : new DocumentPasswordDialogResult(false, _password)
        : null;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> RemoveCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    public Interaction<Unit, Unit> CloseRequested { get; } = new();

    private async Task ConfirmAsync()
    {
        if (string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "请输入新密码。";
            return;
        }

        if (!string.Equals(Password, ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = "两次输入的密码不一致，请重新输入。";
            return;
        }

        ErrorMessage = string.Empty;
        _removeRequested = false;
        _confirmed = true;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private async Task RemoveAsync()
    {
        if (!IsCurrentlyEncrypted)
        {
            return;
        }

        ErrorMessage = string.Empty;
        _removeRequested = true;
        _confirmed = true;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private async Task CancelAsync()
    {
        _confirmed = false;
        _removeRequested = false;
        ErrorMessage = string.Empty;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }
}
