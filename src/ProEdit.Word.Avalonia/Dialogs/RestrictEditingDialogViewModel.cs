using System.Reactive;
using System.Reactive.Threading.Tasks;
using ProEdit.Documents;
using ProEdit.Editing;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>“限制编辑”对话框视图模型：选择保护模式并输出 <see cref="RestrictEditingRequest"/>。</summary>
public sealed class RestrictEditingDialogViewModel : ReactiveObject
{
    private static readonly string[] ModeLabels =
    {
        "不限制（解除保护）",
        "只读",
        "仅允许批注",
        "仅允许填写窗体",
        "强制记录修订"
    };

    private static readonly EditProtectionMode[] Modes =
    {
        EditProtectionMode.None,
        EditProtectionMode.ReadOnly,
        EditProtectionMode.Comments,
        EditProtectionMode.Forms,
        EditProtectionMode.TrackedChanges
    };

    private int _selectedModeIndex;
    private string _password = string.Empty;
    private bool _confirmed;

    public RestrictEditingDialogViewModel(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        SelectedModeIndex = document.Protection.HasPassword ? 1 : 0;
        Note = document.Protection.HasPassword
            ? "该文档已有密码保护，解除或修改保护需要输入正确密码。"
            : "密码按 Word 标准 SHA-512 迭代哈希保存；主体身份仅由宿主提供，不采信文档内用户名。";

        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync);
        CancelCommand = ReactiveCommand.CreateFromTask(CancelAsync);
    }

    /// <summary>请求宿主关闭对话框。</summary>
    public Interaction<Unit, Unit> CloseRequested { get; } = new();

    public IReadOnlyList<string> ModeOptions => ModeLabels;

    public int SelectedModeIndex
    {
        get => _selectedModeIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedModeIndex, value);
    }

    public string Password
    {
        get => _password;
        set => this.RaiseAndSetIfChanged(ref _password, value ?? string.Empty);
    }

    public string Note { get; }

    public bool Confirmed => _confirmed;

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    /// <summary>按当前选择生成限制编辑请求。</summary>
    public RestrictEditingRequest CreateRequest()
    {
        var index = Math.Clamp(SelectedModeIndex, 0, Modes.Length - 1);
        return new RestrictEditingRequest(
            Modes[index],
            enforce: true,
            password: string.IsNullOrEmpty(Password) ? null : Password);
    }

    private async Task ConfirmAsync()
    {
        _confirmed = true;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private async Task CancelAsync()
    {
        _confirmed = false;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }
}
