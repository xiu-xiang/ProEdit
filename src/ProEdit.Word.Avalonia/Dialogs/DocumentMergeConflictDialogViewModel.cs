using System.Reactive;
using System.Reactive.Threading.Tasks;
using ProEdit.Word.Editor.Comparison;
using ReactiveUI;

namespace ProEdit.Word.Avalonia;

/// <summary>合并冲突对话框视图模型：逐条选择本地/对方/保留双方，输出冲突编号到解决方式的映射。</summary>
public sealed class DocumentMergeConflictDialogViewModel : ReactiveObject
{
    private bool _confirmed;

    public DocumentMergeConflictDialogViewModel(IReadOnlyList<DocumentMergeConflict> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        var items = new List<DocumentMergeConflictChoiceViewModel>(conflicts.Count);
        foreach (var conflict in conflicts)
        {
            items.Add(new DocumentMergeConflictChoiceViewModel(conflict, _ => UpdateAllResolved()));
        }

        Conflicts = items;
        ConfirmCommand = ReactiveCommand.CreateFromTask(ConfirmAsync, this.WhenAnyValue(static vm => vm.AllResolved));
        CancelCommand = ReactiveCommand.CreateFromTask(CancelAsync);
        SelectAllLocalCommand = ReactiveCommand.Create(() => SetAll(DocumentMergeResolutionKind.Local));
        SelectAllRemoteCommand = ReactiveCommand.Create(() => SetAll(DocumentMergeResolutionKind.Remote));
        UpdateAllResolved();
    }

    /// <summary>请求宿主关闭对话框。</summary>
    public Interaction<Unit, Unit> CloseRequested { get; } = new();

    /// <summary>用户是否点击了“确定”。</summary>
    public bool Confirmed => _confirmed;

    /// <summary>所有冲突均已选择解决方式。</summary>
    public bool AllResolved { get; private set; }

    /// <summary>冲突条目视图模型列表。</summary>
    public IReadOnlyList<DocumentMergeConflictChoiceViewModel> Conflicts { get; }

    /// <summary>按冲突编号汇总的解决方式，仅包含已选择条目。</summary>
    public IReadOnlyDictionary<string, DocumentMergeResolutionKind> Resolutions
    {
        get
        {
            var map = new Dictionary<string, DocumentMergeResolutionKind>(StringComparer.Ordinal);
            foreach (var item in Conflicts)
            {
                if (item.Resolution != DocumentMergeResolutionKind.Unresolved)
                {
                    map[item.Conflict.Id] = item.Resolution;
                }
            }

            return map;
        }
    }

    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }

    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    public ReactiveCommand<Unit, Unit> SelectAllLocalCommand { get; }

    public ReactiveCommand<Unit, Unit> SelectAllRemoteCommand { get; }

    private void SetAll(DocumentMergeResolutionKind resolution)
    {
        foreach (var item in Conflicts)
        {
            item.SetResolution(resolution);
        }
    }

    private void UpdateAllResolved()
    {
        var resolved = true;
        foreach (var item in Conflicts)
        {
            if (item.Resolution == DocumentMergeResolutionKind.Unresolved)
            {
                resolved = false;
                break;
            }
        }

        AllResolved = resolved && Conflicts.Count > 0;
        this.RaisePropertyChanged(nameof(AllResolved));
    }

    private async Task ConfirmAsync()
    {
        if (!AllResolved)
        {
            return;
        }

        _confirmed = true;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }

    private async Task CancelAsync()
    {
        _confirmed = false;
        await CloseRequested.Handle(Unit.Default).ToTask().ConfigureAwait(true);
    }
}

/// <summary>单条合并冲突的选择状态与展示文本。</summary>
public sealed class DocumentMergeConflictChoiceViewModel : ReactiveObject
{
    private const int MaxPreviewLength = 160;
    private readonly Action<DocumentMergeConflictChoiceViewModel> _onResolutionChanged;
    private DocumentMergeResolutionKind _resolution = DocumentMergeResolutionKind.Unresolved;

    public DocumentMergeConflictChoiceViewModel(
        DocumentMergeConflict conflict,
        Action<DocumentMergeConflictChoiceViewModel> onResolutionChanged)
    {
        Conflict = conflict ?? throw new ArgumentNullException(nameof(conflict));
        _onResolutionChanged = onResolutionChanged ?? throw new ArgumentNullException(nameof(onResolutionChanged));

        ChooseLocalCommand = ReactiveCommand.Create(() => SetResolution(DocumentMergeResolutionKind.Local));
        ChooseRemoteCommand = ReactiveCommand.Create(() => SetResolution(DocumentMergeResolutionKind.Remote));
        ChooseKeepBothCommand = ReactiveCommand.Create(() => SetResolution(DocumentMergeResolutionKind.KeepBoth));
    }

    public DocumentMergeConflict Conflict { get; }

    public string Header
    {
        get
        {
            var location = Conflict.BaselineBlockIndex.HasValue
                ? $"分节 {Conflict.SectionIndex + 1} · 块 {Conflict.BaselineBlockIndex.Value + 1}"
                : $"分节 {Conflict.SectionIndex + 1}";
            return $"{Conflict.Id} · {GetKindText(Conflict.Kind)} · {location}";
        }
    }

    public string Description => Conflict.Description;

    public string BaselineLine => "基线：" + Preview(Conflict.BaselineText);

    public string LocalLine => "本地：" + Preview(Conflict.LocalText);

    public string RemoteLine => "对方：" + Preview(Conflict.RemoteText);

    public DocumentMergeResolutionKind Resolution
    {
        get => _resolution;
        private set
        {
            if (_resolution == value)
            {
                return;
            }

            _resolution = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ResolutionText));
            _onResolutionChanged(this);
        }
    }

    public string ResolutionText => Resolution switch
    {
        DocumentMergeResolutionKind.Local => "已选：采用本地",
        DocumentMergeResolutionKind.Remote => "已选：采用对方",
        DocumentMergeResolutionKind.KeepBoth => "已选：保留双方",
        _ => "尚未选择"
    };

    public ReactiveCommand<Unit, Unit> ChooseLocalCommand { get; }

    public ReactiveCommand<Unit, Unit> ChooseRemoteCommand { get; }

    public ReactiveCommand<Unit, Unit> ChooseKeepBothCommand { get; }

    internal void SetResolution(DocumentMergeResolutionKind resolution)
    {
        Resolution = resolution;
    }

    private static string Preview(string? text)
    {
        var normalized = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        return normalized.Length <= MaxPreviewLength
            ? normalized
            : normalized[..MaxPreviewLength] + "…";
    }

    private static string GetKindText(DocumentMergeConflictKind kind) => kind switch
    {
        DocumentMergeConflictKind.InsertedBlocks => "同位置插入",
        DocumentMergeConflictKind.ParagraphText => "段落文字",
        DocumentMergeConflictKind.ParagraphFormatting => "段落格式",
        DocumentMergeConflictKind.DeleteModify => "删除与修改",
        DocumentMergeConflictKind.Table => "表格",
        DocumentMergeConflictKind.Block => "块内容",
        DocumentMergeConflictKind.SectionFormatting => "分节属性",
        DocumentMergeConflictKind.SectionBreak => "分节符类型",
        _ => "冲突"
    };
}
