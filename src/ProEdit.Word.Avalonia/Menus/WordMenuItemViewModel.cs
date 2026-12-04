using System.Reactive;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// 文档菜单项模型：只描述状态与命令，不引用任何 Avalonia 控件。
/// </summary>
public sealed class WordMenuItemViewModel : ReactiveObject
{
    private bool _isEnabled = true;
    private bool _isChecked;
    private bool _isMixed;
    private string? _disabledReason;

    public WordMenuItemViewModel(
        string id,
        string title,
        string? commandId = null,
        object? commandParameter = null,
        bool isCheckable = false,
        string? shortcut = null,
        IReadOnlyList<WordMenuItemViewModel>? children = null,
        Func<Task>? execute = null,
        bool alwaysEnabled = false)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Title = title ?? throw new ArgumentNullException(nameof(title));
        CommandId = commandId;
        CommandParameter = commandParameter;
        IsCheckable = isCheckable;
        Shortcut = shortcut;
        Children = children ?? Array.Empty<WordMenuItemViewModel>();
        AlwaysEnabled = alwaysEnabled;
        Command = execute is null ? null : ReactiveCommand.CreateFromTask(execute);
    }

    /// <summary>稳定标识，不随本地化标题变化。</summary>
    public string Id { get; }

    public string Title { get; }

    /// <summary>正式编辑命令 ID；子菜单为空。</summary>
    public string? CommandId { get; }

    public object? CommandParameter { get; }

    public string? Shortcut { get; }

    public bool IsCheckable { get; }

    /// <summary>宿主级命令（新建/打开/保存等）不依赖编辑命令路由即可启用。</summary>
    public bool AlwaysEnabled { get; }

    public IReadOnlyList<WordMenuItemViewModel> Children { get; }

    public bool HasChildren => Children.Count > 0;

    public ReactiveCommand<Unit, Unit>? Command { get; }

    public bool IsEnabled
    {
        get => _isEnabled;
        private set => this.RaiseAndSetIfChanged(ref _isEnabled, value);
    }

    public bool IsChecked
    {
        get => _isChecked;
        private set => this.RaiseAndSetIfChanged(ref _isChecked, value);
    }

    /// <summary>混合格式或混合开关状态，视图以明确标记显示而不是假定三态。</summary>
    public bool IsMixed
    {
        get => _isMixed;
        private set => this.RaiseAndSetIfChanged(ref _isMixed, value);
    }

    public string? DisabledReason
    {
        get => _disabledReason;
        private set => this.RaiseAndSetIfChanged(ref _disabledReason, value);
    }

    internal void SetEnabled(bool enabled, string? reason)
    {
        IsEnabled = enabled;
        DisabledReason = enabled ? null : reason;
    }

    internal void SetCheckedState(bool isChecked, bool isMixed)
    {
        if (!IsCheckable)
        {
            return;
        }

        IsChecked = isChecked;
        IsMixed = isMixed;
    }

    internal IEnumerable<WordMenuItemViewModel> EnumerateLeaves()
    {
        if (!HasChildren)
        {
            yield return this;
            yield break;
        }

        foreach (var child in Children)
        {
            foreach (var leaf in child.EnumerateLeaves())
            {
                yield return leaf;
            }
        }
    }
}
