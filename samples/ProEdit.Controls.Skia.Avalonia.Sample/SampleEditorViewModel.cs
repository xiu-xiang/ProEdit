using System.Reactive;
using ProEdit.Controls.Skia.Sample.Shared;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ReactiveUI;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

/// <summary>组织示例的编辑命令和文件操作，不依赖 Avalonia 控件。</summary>
public sealed class SampleEditorViewModel : ReactiveObject
{
    private readonly ISamplePlatformService _platform;
    private Document _document;
    private ProEditDocumentHost? _host;
    private readonly List<object> _observedComments = new();
    private string _status = "就绪：在编辑区编辑文档；工具栏作用于当前选区或插入点。";
    private string _fontFamily = "Arial";
    private string _fontSize = "12";
    private string _findText = "";
    private string _replacement = "";
    private string _symbol = "Ω";
    private string _documentName = "未命名文档";
    private bool _busy;
    private bool _isRibbonExpanded;
    private bool _showDeleteRows = true, _showDeleteColumns = true;
    private string _tableRows = "3", _tableColumns = "3", _commentText = "", _headerText = "", _footerText = "";

    /// <summary>创建示例状态与命令。</summary>
    public SampleEditorViewModel(ISamplePlatformService platform)
    {
        _platform = platform;
        _document = View.EditorDocument;
        AddSampleStyles(_document);
        // 单编辑区默认按页宽显示，并隐藏诊断辅助线。
        View.EditorZoomMode = ProEditDocumentZoomMode.PageWidth;
        View.ShowLayout = false;
        // 默认收起功能区，把更多高度留给文档；状态通过命令切换。
        ToggleRibbonCommand = ReactiveCommand.Create(() => IsRibbonExpanded = !IsRibbonExpanded);
        InsertCommand = ReactiveCommand.CreateFromTask<string>(action => RunAsync(() => InsertAsync(action)));
        ExecuteCommand = ReactiveCommand.CreateFromTask<string>(id => RunAsync(() => ExecuteAsync(id)));
        ImportCommand = ReactiveCommand.CreateFromTask(() => RunAsync(ImportAsync));
        SaveCommand = ReactiveCommand.CreateFromTask(() => RunAsync(() => SaveAsync(false)));
        SaveAsCommand = ReactiveCommand.CreateFromTask(() => RunAsync(() => SaveAsync(true)));
        ExportCommand = ReactiveCommand.CreateFromTask(() => RunAsync(ExportAsync));
        ApplyFontCommand = ReactiveCommand.CreateFromTask(() => RunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(FontFamily)) throw new InvalidOperationException("请输入字体名称。");
            if (!float.TryParse(FontSize, out var points) || !float.IsFinite(points) || points < 1 || points > 200)
                throw new InvalidOperationException("字号应为 1 至 200 磅。");
            await ExecuteAsync(EditorHomeCommandIds.Font.FamilySet, FontFamily);
            // 编辑核心使用 DIP；界面字号使用磅。
            await ExecuteAsync(EditorHomeCommandIds.Font.SizeSet, points * 96f / 72f);
        }));
        ClipboardCommand = ReactiveCommand.CreateFromTask<string>(action => RunAsync(() => ClipboardAsync(action)));
        FindCommand = ReactiveCommand.CreateFromTask(() => RunAsync(async () =>
        {
            if (string.IsNullOrEmpty(FindText)) throw new InvalidOperationException("请输入查找内容。");
            if (!Host.TryGetService<IFindReplaceService>(out var find)) throw new InvalidOperationException("查找服务不可用。");
            Status = find.TryFindNext(new EditorFindQuery(FindText), out _) ? "已找到下一处匹配。" : "未找到匹配内容。";
            await Task.CompletedTask;
        }));
        ReplaceCommand = ReactiveCommand.CreateFromTask(() => RunAsync(async () =>
        {
            if (string.IsNullOrEmpty(FindText)) throw new InvalidOperationException("请输入查找内容。");
            await ExecuteAsync(EditorHomeCommandIds.Editing.ReplaceAll, new EditorReplaceQuery(FindText, Replacement));
        }));
        InsertSymbolCommand = ReactiveCommand.CreateFromTask(() => RunAsync(() =>
        {
            if (Host.IsReadOnly) throw new InvalidOperationException("当前文档为只读。");
            Host.InsertText(Symbol);
            return Task.CompletedTask;
        }));
        ResetCommand = ReactiveCommand.Create(() =>
        {
            _platform.ResetSaveTarget();
            UpdateDocumentName();
            View.ResetDocumentsCommand.Execute(null);
            AddSampleStyles(View.EditorDocument);
            Host.LoadDocument(View.EditorDocument);
            EditorDocument = Host.Document;
            Connect(Host);
            Status = "已重置示例文档。";
        });
        ApplyOptionCommand = ReactiveCommand.CreateFromTask<string>(option => RunAsync(async () =>
        {
            // 将菜单中的类型化选项转换为核心命令参数。
            switch (option)
            {
                case "red": await ExecuteAsync(EditorHomeCommandIds.Font.ColorSet, new DocColor(220, 38, 38)); break;
                case "black": await ExecuteAsync(EditorHomeCommandIds.Font.ColorSet, DocColor.Black); break;
                case "yellow": await ExecuteAsync(EditorHomeCommandIds.Font.HighlightSet, new DocColor(255, 255, 0)); break;
                case "doubleUnderline": await ExecuteAsync(EditorHomeCommandIds.Font.UnderlineStyleSet, DocUnderlineStyle.Double); break;
                case "single": await ExecuteAsync(EditorHomeCommandIds.Paragraph.LineSpacingSet, 1f); break;
                case "onehalf": await ExecuteAsync(EditorHomeCommandIds.Paragraph.LineSpacingSet, 1.5f); break;
                case "double": await ExecuteAsync(EditorHomeCommandIds.Paragraph.LineSpacingSet, 2f); break;
            }
        }));
        ApplyStyleCommand = ReactiveCommand.CreateFromTask<string>(id => RunAsync(() => ExecuteAsync(EditorHomeCommandIds.Styles.Apply, id)));
    }

    /// <summary>当前加载或成功保存的文件名。</summary>
    public string DocumentName
    {
        get => _documentName;
        private set
        {
            this.RaiseAndSetIfChanged(ref _documentName, value);
            this.RaisePropertyChanged(nameof(EditorTitle));
        }
    }
    /// <summary>编辑区域标题。</summary>
    public string EditorTitle => "编辑文档 · " + DocumentName;

    private void UpdateDocumentName() => DocumentName = _platform.CurrentDocumentName ?? "未命名文档";

    /// <summary>功能区是否展开；收起时仍保留菜单入口。</summary>
    public bool IsRibbonExpanded
    {
        get => _isRibbonExpanded;
        set
        {
            this.RaiseAndSetIfChanged(ref _isRibbonExpanded, value);
            this.RaisePropertyChanged(nameof(RibbonToggleText));
        }
    }
    /// <summary>功能区开关文字。</summary>
    public string RibbonToggleText => IsRibbonExpanded ? "收起功能区 ▴" : "展开功能区 ▾";
    /// <summary>展开或收起编辑及视图工具栏。</summary>
    public ReactiveCommand<Unit, bool> ToggleRibbonCommand { get; }

    /// <summary>保留原有缩放及视图演示状态。</summary>
    public DocumentControlSampleViewModel View { get; } = new();
    /// <summary>当前编辑文档，与控件 Document 属性保持一致。</summary>
    public Document EditorDocument { get => _document; private set => this.RaiseAndSetIfChanged(ref _document, value); }
    /// <summary>当前文档中的可用段落样式。</summary>
    public IReadOnlyList<EditorParagraphStyleInfo> Styles => _host is not null && _host.TryGetService<IStyleService>(out var service) ? service.GetParagraphStyles() : Array.Empty<EditorParagraphStyleInfo>();
    /// <summary>操作结果。</summary>
    public string Status { get => _status; private set => this.RaiseAndSetIfChanged(ref _status, value); }
    /// <summary>字体名称。</summary>
    public string FontFamily { get => _fontFamily; set => this.RaiseAndSetIfChanged(ref _fontFamily, value); }
    /// <summary>以磅表示的字号。</summary>
    public string FontSize { get => _fontSize; set => this.RaiseAndSetIfChanged(ref _fontSize, value); }
    /// <summary>查找文本。</summary>
    public string FindText { get => _findText; set => this.RaiseAndSetIfChanged(ref _findText, value); }
    /// <summary>替换文本。</summary>
    public string Replacement { get => _replacement; set => this.RaiseAndSetIfChanged(ref _replacement, value); }
    /// <summary>待插入的符号。</summary>
    public string Symbol { get => _symbol; set => this.RaiseAndSetIfChanged(ref _symbol, value); }
    /// <summary>文件操作期间禁止编辑，避免导出快照发生变化。</summary>
    public bool IsAvailable => !_busy;
    /// <summary>列头选区屏蔽删除整行。</summary>
    public bool ShowDeleteRows => _showDeleteRows;
    /// <summary>行头选区屏蔽删除整列。</summary>
    public bool ShowDeleteColumns => _showDeleteColumns;
    /// <summary>执行编辑器内置命令。</summary>
    public ReactiveCommand<string, Unit> ExecuteCommand { get; }
    /// <summary>导入 DOCX。</summary>
    public ReactiveCommand<Unit, Unit> ImportCommand { get; }
    /// <summary>导出 DOCX。</summary>
    public ReactiveCommand<Unit, Unit> ExportCommand { get; }
    /// <summary>保存到当前文档；首次保存选择位置。</summary>
    public ReactiveCommand<Unit, Unit> SaveCommand { get; }
    /// <summary>选择新位置保存当前文档。</summary>
    public ReactiveCommand<Unit, Unit> SaveAsCommand { get; }
    /// <summary>应用字体和字号。</summary>
    public ReactiveCommand<Unit, Unit> ApplyFontCommand { get; }
    /// <summary>执行系统剪贴板操作。</summary>
    public ReactiveCommand<string, Unit> ClipboardCommand { get; }
    /// <summary>查找下一处。</summary>
    public ReactiveCommand<Unit, Unit> FindCommand { get; }
    /// <summary>替换所有匹配内容。</summary>
    public ReactiveCommand<Unit, Unit> ReplaceCommand { get; }
    /// <summary>插入符号。</summary>
    public ReactiveCommand<Unit, Unit> InsertSymbolCommand { get; }
    /// <summary>应用文档中的段落样式。</summary>
    public ReactiveCommand<string, Unit> ApplyStyleCommand { get; }
    /// <summary>重置编辑文档。</summary>
    public ReactiveCommand<Unit, Unit> ResetCommand { get; }
    /// <summary>应用颜色及行距选项。</summary>
    public ReactiveCommand<string, Unit> ApplyOptionCommand { get; }

    /// <summary>由视图行为连接编辑宿主。</summary>
    public void Connect(ProEditDocumentHost host)
    {
        if (_host is not null) _host.Changed -= OnHostChanged;
        _host = host;
        _host.Changed += OnHostChanged;
        UpdateObservedComments();
        EditorDocument = host.Document;
        UpdateTableMenu();
        this.RaisePropertyChanged(nameof(Styles));
        this.RaisePropertyChanged(nameof(Comments));
    }

    private void OnHostChanged(object? sender, EventArgs args)
    {
        UpdateTableMenu();
        // 普通移动选区不分配批注列表；撤销替换了批注对象时才通知界面。
        var comments = Host.Document.Comments;
        var changed = comments.Count != _observedComments.Count;
        var index = 0;
        if (!changed)
            foreach (var comment in comments.Values)
                if (!ReferenceEquals(comment, _observedComments[index++])) { changed = true; break; }
        if (!changed) return;
        UpdateObservedComments();
        this.RaisePropertyChanged(nameof(Comments));
    }

    // 用编译绑定驱动菜单显示，视图不处理表格选择业务。
    private void UpdateTableMenu()
    {
        // 仅在方向真正变化时通知菜单，避免拖选时新增无效的绑定刷新。
        this.RaiseAndSetIfChanged(ref _showDeleteRows, _host?.EditorSession.TableSelectionKind != TableSelectionKind.Columns, nameof(ShowDeleteRows));
        this.RaiseAndSetIfChanged(ref _showDeleteColumns, _host?.EditorSession.TableSelectionKind != TableSelectionKind.Rows, nameof(ShowDeleteColumns));
    }

    private void UpdateObservedComments()
    {
        _observedComments.Clear();
        foreach (var comment in Host.Document.Comments.Values) _observedComments.Add(comment);
    }

    /// <summary>执行插入菜单中的类型化操作。</summary>
    public ReactiveCommand<string, Unit> InsertCommand { get; }
    /// <summary>插入表格的行数。</summary>
    public string TableRows { get => _tableRows; set => this.RaiseAndSetIfChanged(ref _tableRows, value); }
    /// <summary>插入表格的列数。</summary>
    public string TableColumns { get => _tableColumns; set => this.RaiseAndSetIfChanged(ref _tableColumns, value); }
    /// <summary>新批注正文。</summary>
    public string CommentText { get => _commentText; set => this.RaiseAndSetIfChanged(ref _commentText, value); }
    /// <summary>页眉正文。</summary>
    public string HeaderText { get => _headerText; set => this.RaiseAndSetIfChanged(ref _headerText, value); }
    /// <summary>页脚正文。</summary>
    public string FooterText { get => _footerText; set => this.RaiseAndSetIfChanged(ref _footerText, value); }
    /// <summary>当前文档批注的可读列表。</summary>
    public IReadOnlyList<string> Comments => _host is null ? Array.Empty<string>() : _host.Document.Comments.Values.Select(comment =>
        $"{comment.Author}：{string.Join(" ", comment.Blocks.OfType<ParagraphBlock>().Select(DocumentEditHelpers.GetParagraphText))}").ToArray();

    private async Task InsertAsync(string action)
    {
        if (Host.IsReadOnly) throw new InvalidOperationException("当前文档为只读。");
        switch (action)
        {
            case "table":
                if (!int.TryParse(TableRows, out var rows) || !int.TryParse(TableColumns, out var columns) || rows < 1 || rows > 12 || columns < 1 || columns > 12)
                    throw new InvalidOperationException("表格行数和列数应为 1 至 12。");
                await ExecuteAsync(EditorInsertCommandIds.Tables.InsertTable, new EditorTableInsertRequest(rows, columns));
                break;
            case "image":
                var image = await _platform.PickImageAsync();
                if (image is null) { Status = "已取消插入图片。"; return; }
                await ExecuteAsync(EditorInsertCommandIds.Illustrations.Pictures, image.Value);
                break;
            case "comment":
                if (string.IsNullOrWhiteSpace(CommentText)) throw new InvalidOperationException("请输入批注内容。");
                await ExecuteAsync(EditorReviewCommandIds.Comments.NewComment, new EditorCommentInsertRequest(CommentText));
                break;
            case "header":
            case "footer":
                var paragraph = new ParagraphBlock(action == "header" ? HeaderText : FooterText);
                paragraph.Properties.Alignment = ParagraphAlignment.Center;
                await ExecuteAsync(action == "header" ? EditorInsertCommandIds.HeaderFooter.Header : EditorInsertCommandIds.HeaderFooter.Footer,
                    new EditorHeaderFooterUpdateRequest(new Block[] { paragraph }));
                break;
            case "pageNumber": await ExecuteAsync(EditorInsertCommandIds.HeaderFooter.PageNumber, new EditorPageNumberInsertRequest(true, true)); break;
            case "pageBreak": await ExecuteAsync(EditorInsertCommandIds.Pages.PageBreak); break;
            case "blankPage": await ExecuteAsync(EditorInsertCommandIds.Pages.BlankPage); break;
        }
    }

    private static void AddSampleStyles(Document document)
    {
        // 为演示文档提供真实段落样式；导入文档保留其原有样式表。
        var normal = new ParagraphStyleDefinition("Normal") { Name = "正文" };
        document.Styles.ParagraphStyles[normal.Id] = normal;
        document.Styles.DefaultParagraphStyleId = normal.Id;
        for (var level = 1; level <= 3; level++)
        {
            var heading = new ParagraphStyleDefinition("Heading" + level) { Name = "标题 " + level, BasedOnId = normal.Id };
            heading.RunProperties.FontWeight = DocFontWeight.Bold;
            heading.RunProperties.FontSize = (24 - level * 4) * 96f / 72f;
            document.Styles.ParagraphStyles[heading.Id] = heading;
        }
    }

    private ProEditDocumentHost Host => _host ?? throw new InvalidOperationException("编辑器尚未就绪。");
    private async Task ExecuteAsync(string id, object? payload = null)
    {
        if (Host.IsReadOnly && id != EditorHomeCommandIds.Editing.Find && id != EditorHomeCommandIds.Editing.SelectAll)
            throw new InvalidOperationException("当前文档为只读。");
        if (!await Host.CommandRouter.ExecuteAsync(id, payload)) throw new InvalidOperationException("当前选区无法执行此操作。");
        Status = "操作已完成。";
    }

    private async Task ClipboardAsync(string action)
    {
        if (action is "paste" or "pasteText")
        {
            if (Host.IsReadOnly) throw new InvalidOperationException("当前文档为只读。");
            if (action == "paste" && await _platform.ReadContentAsync() is { } content)
            {
                Host.Commands.Dispatch(new PasteClipboardContentCommand(content), Host.EditorSession);
                return;
            }
            var text = await _platform.ReadTextAsync();
            if (!string.IsNullOrEmpty(text)) Host.Commands.Dispatch(new PastePlainTextCommand(text), Host.EditorSession);
            return;
        }
        if (action == "cut" && Host.IsReadOnly) throw new InvalidOperationException("当前文档为只读。");
        if (Host.TryGetService<IClipboardService>(out var clipboard))
        {
            // 在等待系统剪贴板前捕获选区，异步焦点变化不能改变剪切目标。
            var deletion = action == "cut" ? new DeleteClipboardSelectionCommand(Host.EditorSession) : null;
            var controller = new EditorClipboardController(Host.EditorSession, clipboard);
            if (!controller.TryBuildSelectionContent(out var content)) return;
            await _platform.WriteContentAsync(content);
            if (deletion is not null) Host.Commands.Dispatch(deletion, Host.EditorSession);
        }
    }

    private async Task ImportAsync()
    {
        var document = await _platform.ImportAsync();
        if (document is null) { Status = "已取消导入。"; return; }
        Host.LoadDocument(document);
        Connect(Host);
        View.EditorZoomMode = ProEditDocumentZoomMode.PageWidth;
        UpdateDocumentName();
        Status = "DOCX 导入完成。";
    }

    private async Task SaveAsync(bool saveAs)
    {
        // 文件操作只读取独立快照，异步写入不会与编辑状态共享可变对象。
        var saved = await _platform.SaveAsync(DocumentClone.Clone(Host.Document), saveAs);
        if (saved) UpdateDocumentName();
        Status = saved ? "DOCX 保存完成。" : "已取消保存。";
    }

    private async Task ExportAsync()
    {
        // 导出独立快照，避免后台序列化读取可变的编辑文档。
        Status = await _platform.ExportAsync(DocumentClone.Clone(Host.Document)) ? "DOCX 导出完成。" : "已取消导出。";
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (_busy) return;
        _busy = true;
        this.RaisePropertyChanged(nameof(IsAvailable));
        try { await operation(); }
        catch (Exception ex) { Status = "操作失败：" + ex.Message; }
        finally { this.RaisePropertyChanged(nameof(Comments)); _busy = false; this.RaisePropertyChanged(nameof(IsAvailable)); }
    }
}
