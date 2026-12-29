using ProEdit.Editing;
using ProEdit.Word.Editor.Editing;

namespace ProEdit.Word.Avalonia;

/// <summary>
/// 单一“文档”顶层菜单的视图模型。菜单项与快捷键读取同一命令状态来源，
/// 所有编辑命令仍通过正式命令路由执行。
/// </summary>
public sealed class WordDocumentMenuViewModel
{
    private readonly Func<IEditorCommandRouter?> _routerProvider;
    private readonly Func<RibbonContextSnapshot?> _contextProvider;
    private readonly Func<IEditorViewOptionsService?> _viewOptionsProvider;
    private readonly Func<string, object?, ValueTask>? _hostCommandExecutor;

    internal WordDocumentMenuViewModel(
        Func<IEditorCommandRouter?> routerProvider,
        Func<RibbonContextSnapshot?> contextProvider,
        Func<IEditorViewOptionsService?> viewOptionsProvider,
        IReadOnlyDictionary<string, Func<Task>> hostCommands)
        : this(routerProvider, contextProvider, viewOptionsProvider, (id, _) =>
            hostCommands.TryGetValue(id, out var command) ? new ValueTask(command()) : ValueTask.CompletedTask)
    {
    }

    public WordDocumentMenuViewModel(
        Func<IEditorCommandRouter?> routerProvider,
        Func<RibbonContextSnapshot?> contextProvider,
        Func<IEditorViewOptionsService?> viewOptionsProvider,
        Func<string, object?, ValueTask>? hostCommandExecutor = null)
    {
        _routerProvider = routerProvider ?? throw new ArgumentNullException(nameof(routerProvider));
        _contextProvider = contextProvider ?? throw new ArgumentNullException(nameof(contextProvider));
        _viewOptionsProvider = viewOptionsProvider ?? throw new ArgumentNullException(nameof(viewOptionsProvider));
        _hostCommandExecutor = hostCommandExecutor;

        Items = new[] { BuildDocumentMenu() };
    }

    /// <summary>只在最外层保留一个“文档”入口。</summary>
    public IReadOnlyList<WordMenuItemViewModel> Items { get; }

    public WordMenuItemViewModel Root => Items[0];

    /// <summary>宿主级文件命令 ID；编辑命令仍使用 EditorHomeCommandIds 等常量。</summary>
    public static class HostCommands
    {
        public const string New = "file.new";
        public const string Open = "file.open";
        public const string Save = "file.save";
        public const string SaveAs = "file.saveAs";
        public const string DocumentPassword = "file.documentPassword";
        public const string DigitalSignature = "file.digitalSignature";
        public const string ExportPdf = "file.exportPdf";
        public const string Print = "file.print";
        public const string Close = "file.close";
    }

    /// <summary>按当前会话、格式与视图选项刷新可用/勾选状态。</summary>
    public void Refresh()
    {
        var router = _routerProvider();
        var context = _contextProvider();
        var viewOptions = _viewOptionsProvider();
        RefreshItem(Root, router, context, viewOptions);
    }

    private WordMenuItemViewModel BuildDocumentMenu()
    {
        return Sub("menu.document", "文档",
            Sub("menu.file", "文件",
                HostItem("menu.file.new", "新建", HostCommands.New, "Ctrl+N"),
                HostItem("menu.file.open", "打开", HostCommands.Open, "Ctrl+O"),
                HostItem("menu.file.save", "保存", HostCommands.Save, "Ctrl+S"),
                HostItem("menu.file.saveAs", "另存为", HostCommands.SaveAs, "F12"),
                HostItem("menu.file.password", "设置文档密码…", HostCommands.DocumentPassword),
                HostItem("menu.file.signature", "数字签名…", HostCommands.DigitalSignature),
                HostItem("menu.file.exportPdf", "导出 PDF", HostCommands.ExportPdf),
                HostItem("menu.file.print", "打印", HostCommands.Print, "Ctrl+P"),
                HostItem("menu.file.close", "关闭", HostCommands.Close)),
            Sub("menu.edit", "编辑",
                Item("menu.edit.undo", "撤销", EditorHomeCommandIds.Editing.Undo, shortcut: "Ctrl+Z"),
                Item("menu.edit.redo", "重做", EditorHomeCommandIds.Editing.Redo, shortcut: "Ctrl+Y"),
                Item("menu.edit.cut", "剪切", EditorHomeCommandIds.Clipboard.Cut, shortcut: "Ctrl+X"),
                Item("menu.edit.copy", "复制", EditorHomeCommandIds.Clipboard.Copy, shortcut: "Ctrl+C"),
                Item("menu.edit.paste", "粘贴", EditorHomeCommandIds.Clipboard.Paste, shortcut: "Ctrl+V"),
                Item("menu.edit.pasteText", "只保留文本", EditorHomeCommandIds.Clipboard.PasteTextOnly),
                Item("menu.edit.selectAll", "全选", EditorHomeCommandIds.Editing.SelectAll, shortcut: "Ctrl+A"),
                Item("menu.edit.find", "查找", EditorHomeCommandIds.Editing.Find, shortcut: "Ctrl+F"),
                Item("menu.edit.replace", "替换", EditorHomeCommandIds.Editing.Replace, shortcut: "Ctrl+H")),
            Sub("menu.format", "格式",
                Item("menu.format.font", "字体…", EditorHomeCommandIds.Font.DialogApply),
                Item("menu.format.bold", "加粗", EditorHomeCommandIds.Font.BoldToggle, isCheckable: true, shortcut: "Ctrl+B"),
                Item("menu.format.italic", "斜体", EditorHomeCommandIds.Font.ItalicToggle, isCheckable: true, shortcut: "Ctrl+I"),
                Item("menu.format.underline", "下划线", EditorHomeCommandIds.Font.UnderlineToggle, isCheckable: true, shortcut: "Ctrl+U"),
                Item("menu.format.strike", "删除线", EditorHomeCommandIds.Font.StrikethroughToggle, isCheckable: true),
                Item("menu.format.paragraph", "段落…", EditorHomeCommandIds.Paragraph.DialogApply),
                Item("menu.format.bullets", "项目符号", EditorHomeCommandIds.Paragraph.ListBullets),
                Item("menu.format.numbering", "编号", EditorHomeCommandIds.Paragraph.ListNumbering),
                Item("menu.format.multilevel", "多级列表", EditorHomeCommandIds.Paragraph.ListMultilevel),
                Item("menu.format.styles", "样式窗格", EditorHomeCommandIds.Styles.OpenPane),
                Item("menu.format.painter", "格式刷", EditorHomeCommandIds.Clipboard.FormatPainterToggle)),
            Sub("menu.insert", "插入",
                Item("menu.insert.picture", "图片", EditorInsertCommandIds.Illustrations.Pictures),
                Item("menu.insert.shape", "形状", EditorInsertCommandIds.Illustrations.Shapes),
                Item("menu.insert.hyperlink", "超链接", EditorInsertCommandIds.Links.Hyperlink),
                Item("menu.insert.bookmark", "书签", EditorInsertCommandIds.Links.Bookmark),
                Item("menu.insert.header", "页眉", EditorInsertCommandIds.HeaderFooter.Header),
                Item("menu.insert.footer", "页脚", EditorInsertCommandIds.HeaderFooter.Footer),
                Item("menu.insert.pageNumber", "页码", EditorInsertCommandIds.HeaderFooter.PageNumber),
                Item("menu.insert.pageBreak", "分页", EditorInsertCommandIds.Pages.PageBreak)),
            Sub("menu.table", "表格",
                Item("menu.table.insert", "插入表格", EditorInsertCommandIds.Tables.InsertTable),
                Item("menu.table.rowAbove", "在上方插入行", EditorTableCommandIds.Rows.InsertAbove),
                Item("menu.table.rowBelow", "在下方插入行", EditorTableCommandIds.Rows.InsertBelow),
                Item("menu.table.rowDelete", "删除行", EditorTableCommandIds.Rows.Delete),
                Item("menu.table.colLeft", "在左侧插入列", EditorTableCommandIds.Columns.InsertLeft),
                Item("menu.table.colRight", "在右侧插入列", EditorTableCommandIds.Columns.InsertRight),
                Item("menu.table.colDelete", "删除列", EditorTableCommandIds.Columns.Delete),
                Item("menu.table.merge", "合并单元格", EditorTableCommandIds.Merge.Cells),
                Item("menu.table.split", "拆分单元格", EditorTableCommandIds.Merge.Split),
                Item("menu.table.properties", "表格属性", EditorTableCommandIds.Layout.PropertiesApply)),
            Sub("menu.layout", "布局",
                Item("menu.layout.margins", "页边距", EditorLayoutCommandIds.PageSetup.Margins),
                Item("menu.layout.orientation", "纸张方向", EditorLayoutCommandIds.PageSetup.Orientation),
                Item("menu.layout.size", "纸张大小", EditorLayoutCommandIds.PageSetup.Size),
                Item("menu.layout.columns", "分栏", EditorLayoutCommandIds.PageSetup.Columns),
                Item("menu.layout.breaks", "分隔符", EditorLayoutCommandIds.PageSetup.Breaks)),
            Sub("menu.references", "引用",
                Item("menu.refs.toc", "插入目录", EditorReferencesCommandIds.TableOfContents.Insert),
                Item("menu.refs.tocUpdate", "更新目录", EditorReferencesCommandIds.TableOfContents.Update),
                Item("menu.refs.footnote", "插入脚注", EditorReferencesCommandIds.Notes.InsertFootnote),
                Item("menu.refs.endnote", "插入尾注", EditorReferencesCommandIds.Notes.InsertEndnote),
                Item("menu.refs.caption", "插入题注", EditorReferencesCommandIds.Captions.InsertCaption),
                Item("menu.refs.updateFields", "更新域", EditorReferencesCommandIds.Fields.UpdateAll)),
            Sub("menu.review", "审阅",
                Item("menu.review.comment", "新建批注", EditorReviewCommandIds.Comments.NewComment),
                Item("menu.review.track", "修订", EditorReviewCommandIds.Tracking.TrackChangesToggle),
                Item("menu.review.spelling", "拼写和语法", EditorReviewCommandIds.Proofing.SpellingGrammar),
                Item("menu.review.readAloud", "朗读所选内容", EditorReviewCommandIds.Speech.ReadAloud),
                Item("menu.review.stopSpeech", "停止朗读", EditorReviewCommandIds.Speech.Stop),
                Item("menu.review.translate", "翻译…", EditorReviewCommandIds.Language.Translate),
                Item("menu.review.accessibility", "无障碍检查…", EditorReviewCommandIds.Accessibility.CheckAccessibility),
                Item("menu.review.wordCount", "字数统计", EditorReviewCommandIds.Proofing.WordCount),
                Item("menu.review.compare", "比较文档", EditorReviewCommandIds.Compare.CompareDocuments),
                Item("menu.review.protect", "限制编辑", EditorReviewCommandIds.Protect.RestrictEditing)),
            Sub("menu.view", "视图",
                Item("menu.view.zoom", "缩放…", EditorViewCommandIds.Zoom.ZoomDialog),
                Item("menu.view.ruler", "标尺", EditorViewCommandIds.Show.Ruler, isCheckable: true),
                Item("menu.view.navigation", "导航窗格", EditorViewCommandIds.Show.NavigationPane, isCheckable: true),
                Item("menu.view.gridlines", "网格线", EditorViewCommandIds.Show.Gridlines, isCheckable: true),
                Item("menu.view.invisibles", "显示编辑标记", EditorHomeCommandIds.Paragraph.ShowInvisiblesToggle, isCheckable: true),
                Item("menu.view.reviewPane", "审阅窗格", EditorReviewCommandIds.Tracking.ReviewingPane)));
    }

    private WordMenuItemViewModel Sub(string id, string title, params WordMenuItemViewModel[] children)
    {
        return new WordMenuItemViewModel(id, title, children: children);
    }

    private WordMenuItemViewModel Item(
        string id,
        string title,
        string commandId,
        object? payload = null,
        bool isCheckable = false,
        string? shortcut = null)
    {
        return new WordMenuItemViewModel(
            id,
            title,
            commandId,
            payload,
            isCheckable,
            shortcut,
            execute: () => ExecuteLeafAsync(commandId, payload).AsTask());
    }

    private WordMenuItemViewModel HostItem(string id, string title, string commandId, string? shortcut = null)
    {
        return new WordMenuItemViewModel(
            id,
            title,
            commandId,
            shortcut: shortcut,
            execute: () => ExecuteLeafAsync(commandId, null).AsTask(),
            alwaysEnabled: true);
    }

    private async ValueTask ExecuteLeafAsync(string commandId, object? payload)
    {
        var router = _routerProvider();
        var context = _contextProvider();
        // 无参数时由宿主收集输入，有参数时由编辑器验证并执行。
        if (_hostCommandExecutor is not null && IsDialogCommand(commandId) && payload is null)
        {
            if (CanOpenDialog(commandId, context))
            {
                await _hostCommandExecutor(commandId, null);
            }
            return;
        }

        if (router is not null && router.CanExecute(commandId, payload, context))
        {
            await router.ExecuteAsync(commandId, payload, context);
            Refresh();
            return;
        }

        if (_hostCommandExecutor is not null && IsHostCommand(commandId))
        {
            await _hostCommandExecutor(commandId, payload);
            Refresh();
        }
    }

    private static bool IsHostCommand(string commandId)
    {
        return commandId.StartsWith("file.", StringComparison.Ordinal);
    }

    private static bool IsDialogCommand(string commandId)
    {
        return commandId is EditorHomeCommandIds.Editing.Find or EditorHomeCommandIds.Editing.Replace
            or EditorInsertCommandIds.Links.Hyperlink or EditorInsertCommandIds.Links.Bookmark;
    }

    private static bool CanOpenDialog(string commandId, RibbonContextSnapshot? context)
    {
        return commandId is EditorInsertCommandIds.Links.Hyperlink or EditorInsertCommandIds.Links.Bookmark
            ? context.HasValue
            : context?.IsFindAvailable == true;
    }

    private void RefreshItem(
        WordMenuItemViewModel item,
        IEditorCommandRouter? router,
        RibbonContextSnapshot? context,
        IEditorViewOptionsService? viewOptions)
    {
        if (item.HasChildren)
        {
            item.SetEnabled(true, null);
            foreach (var child in item.Children)
            {
                RefreshItem(child, router, context, viewOptions);
            }

            return;
        }

        if (item.CommandId is null)
        {
            return;
        }

        var enabled = item.AlwaysEnabled
            ? _hostCommandExecutor is not null
            : router is not null && router.CanExecute(item.CommandId, item.CommandParameter, context);
        if (_hostCommandExecutor is not null && IsDialogCommand(item.CommandId) && item.CommandParameter is null)
        {
            enabled = CanOpenDialog(item.CommandId, context);
        }
        var reason = enabled
            ? null
            : item.AlwaysEnabled
                ? "宿主未就绪"
                : context is null
                    ? "没有活动文档"
                    : "当前上下文不可用";
        item.SetEnabled(enabled, reason);

        if (!item.IsCheckable)
        {
            return;
        }

        if (TryGetViewToggle(item.CommandId, viewOptions, out var viewValue))
        {
            item.SetCheckedState(viewValue, false);
            return;
        }

        if (context is { } snapshot)
        {
            ApplyFormattingValue(item, GetFormattingValue(item.CommandId, snapshot.Formatting));
        }
    }

    private static bool TryGetViewToggle(string commandId, IEditorViewOptionsService? viewOptions, out bool value)
    {
        value = false;
        if (viewOptions is null)
        {
            return false;
        }

        switch (commandId)
        {
            case EditorViewCommandIds.Show.Ruler:
                value = viewOptions.ShowRuler;
                return true;
            case EditorViewCommandIds.Show.NavigationPane:
                value = viewOptions.ShowNavigationPane;
                return true;
            case EditorViewCommandIds.Show.Gridlines:
                value = viewOptions.ShowGridlines;
                return true;
            case EditorHomeCommandIds.Paragraph.ShowInvisiblesToggle:
                value = viewOptions.ShowInvisibles;
                return true;
            default:
                return false;
        }
    }

    private static EditorValue<bool> GetFormattingValue(string commandId, EditorFormattingSnapshot formatting)
    {
        return commandId switch
        {
            EditorHomeCommandIds.Font.BoldToggle => formatting.Bold,
            EditorHomeCommandIds.Font.ItalicToggle => formatting.Italic,
            EditorHomeCommandIds.Font.UnderlineToggle => formatting.Underline,
            EditorHomeCommandIds.Font.StrikethroughToggle => formatting.Strikethrough,
            _ => EditorValue<bool>.Missing()
        };
    }

    private static void ApplyFormattingValue(WordMenuItemViewModel item, EditorValue<bool> value)
    {
        if (value.IsMixed)
        {
            item.SetCheckedState(false, true);
        }
        else if (value.HasValue)
        {
            item.SetCheckedState(value.Value, false);
        }
        else
        {
            item.SetCheckedState(false, false);
        }
    }
}
