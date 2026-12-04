using System.Linq;
using System.Reactive.Linq;
using ProEdit.Editing;
using ProEdit.Layout;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F09 文档菜单视图模型测试：单一顶层入口、命令映射、混合状态、无文档状态与执行路径。
/// </summary>
public sealed class WordDocumentMenuTests
{
    [Fact]
    public void Menu_HasSingleTopLevelDocumentEntry()
    {
        var menu = CreateMenu(out _, out _);

        Assert.Single(menu.Items);
        Assert.Equal("文档", menu.Root.Title);
        Assert.Equal(
            new[] { "文件", "编辑", "格式", "插入", "表格", "布局", "引用", "审阅", "视图" },
            menu.Root.Children.Select(child => child.Title).ToArray());
    }

    [Fact]
    public void Menu_LeavesUseUniqueFormalCommandIds()
    {
        var menu = CreateMenu(out _, out _);
        var leaves = CollectLeaves(menu.Root).ToArray();

        Assert.NotEmpty(leaves);
        Assert.Equal(leaves.Length, leaves.Select(leaf => leaf.Id).Distinct().Count());
        Assert.All(leaves, leaf =>
        {
            Assert.False(string.IsNullOrWhiteSpace(leaf.CommandId));
            Assert.NotNull(leaf.Command);
        });

        var commandIds = leaves.Select(leaf => leaf.CommandId!).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(EditorHomeCommandIds.Editing.Find, commandIds);
        Assert.Contains(EditorHomeCommandIds.Font.BoldToggle, commandIds);
        Assert.Contains(EditorInsertCommandIds.Tables.InsertTable, commandIds);
        Assert.Contains(EditorTableCommandIds.Rows.InsertAbove, commandIds);
        Assert.Contains(EditorLayoutCommandIds.PageSetup.Margins, commandIds);
        Assert.Contains(EditorReferencesCommandIds.TableOfContents.Insert, commandIds);
        Assert.Contains(EditorReviewCommandIds.Comments.NewComment, commandIds);
        Assert.Contains(EditorViewCommandIds.Show.Ruler, commandIds);
        Assert.Contains(EditorViewCommandIds.Show.NavigationPane, commandIds);
        Assert.Contains(WordDocumentMenuViewModel.HostCommands.New, commandIds);
    }

    [Fact]
    public void Menu_RefreshesCheckedAndMixedFormattingState()
    {
        var formatting = default(EditorFormattingSnapshot) with
        {
            Bold = EditorValue<bool>.FromValue(true),
            Italic = EditorValue<bool>.Mixed(),
            Underline = EditorValue<bool>.FromValue(false)
        };
        var snapshot = default(RibbonContextSnapshot) with
        {
            Formatting = formatting,
            IsFindAvailable = true
        };
        var viewOptions = new FakeViewOptions { ShowRuler = true, ShowNavigationPane = false };

        var menu = new WordDocumentMenuViewModel(
            () => new RecordingRouter((_, _, _) => true),
            () => snapshot,
            () => viewOptions);
        menu.Refresh();

        var bold = Find(menu.Root, "menu.format.bold");
        Assert.True(bold.IsChecked);
        Assert.False(bold.IsMixed);

        var italic = Find(menu.Root, "menu.format.italic");
        Assert.False(italic.IsChecked);
        Assert.True(italic.IsMixed);

        var underline = Find(menu.Root, "menu.format.underline");
        Assert.False(underline.IsChecked);
        Assert.False(underline.IsMixed);

        var ruler = Find(menu.Root, "menu.view.ruler");
        Assert.True(ruler.IsChecked);

        var navigation = Find(menu.Root, "menu.view.navigation");
        Assert.False(navigation.IsChecked);
    }

    [Fact]
    public void Menu_WithoutDocument_DisablesDocumentCommands()
    {
        var hostCalls = new List<string>();
        var menu = new WordDocumentMenuViewModel(
            () => null,
            () => null,
            () => null,
            (commandId, _) =>
            {
                hostCalls.Add(commandId);
                return ValueTask.CompletedTask;
            });
        menu.Refresh();

        var newDocument = Find(menu.Root, "menu.file.new");
        Assert.True(newDocument.IsEnabled);
        Assert.Null(newDocument.DisabledReason);

        var bold = Find(menu.Root, "menu.format.bold");
        Assert.False(bold.IsEnabled);
        Assert.Equal("没有活动文档", bold.DisabledReason);

        var editMenu = Find(menu.Root, "menu.edit");
        Assert.True(editMenu.IsEnabled);
        Assert.Empty(hostCalls);
    }

    [Fact]
    public async Task Menu_ExecutesEditorCommandsThroughRouter()
    {
        var router = new RecordingRouter((_, _, _) => true);
        var snapshot = default(RibbonContextSnapshot) with { IsFindAvailable = true };
        var menu = new WordDocumentMenuViewModel(() => router, () => snapshot, () => new FakeViewOptions());
        menu.Refresh();

        var bold = Find(menu.Root, "menu.format.bold");
        await bold.Command!.Execute();

        var call = Assert.Single(router.Calls);
        Assert.Equal(EditorHomeCommandIds.Font.BoldToggle, call.CommandId);
        Assert.Equal(snapshot, call.Context);
    }

    [Fact]
    public async Task Menu_HostFileCommandsUseHostExecutor()
    {
        var router = new RecordingRouter((_, _, _) => false);
        var hostCalls = new List<string>();
        var menu = new WordDocumentMenuViewModel(
            () => router,
            () => default,
            () => null,
            (commandId, _) =>
            {
                hostCalls.Add(commandId);
                return ValueTask.CompletedTask;
            });
        menu.Refresh();

        var newDocument = Find(menu.Root, "menu.file.new");
        await newDocument.Command!.Execute();

        Assert.Equal(WordDocumentMenuViewModel.HostCommands.New, Assert.Single(hostCalls));
        Assert.Empty(router.Calls);
    }

    private static WordDocumentMenuViewModel CreateMenu(
        out RecordingRouter router,
        out FakeViewOptions viewOptions)
    {
        router = new RecordingRouter((_, _, _) => true);
        viewOptions = new FakeViewOptions();
        var localRouter = router;
        var localViewOptions = viewOptions;
        var snapshot = default(RibbonContextSnapshot) with { IsFindAvailable = true };
        return new WordDocumentMenuViewModel(() => localRouter, () => snapshot, () => localViewOptions);
    }

    private static IEnumerable<WordMenuItemViewModel> CollectLeaves(WordMenuItemViewModel item)
    {
        if (!item.HasChildren)
        {
            yield return item;
            yield break;
        }

        foreach (var child in item.Children)
        {
            foreach (var leaf in CollectLeaves(child))
            {
                yield return leaf;
            }
        }
    }

    private static WordMenuItemViewModel Find(WordMenuItemViewModel item, string id)
    {
        if (item.Id == id)
        {
            return item;
        }

        foreach (var child in item.Children)
        {
            var found = TryFind(child, id);
            if (found is not null)
            {
                return found;
            }
        }

        throw new InvalidOperationException($"菜单项不存在：{id}");
    }

    private static WordMenuItemViewModel? TryFind(WordMenuItemViewModel item, string id)
    {
        if (item.Id == id)
        {
            return item;
        }

        foreach (var child in item.Children)
        {
            var found = TryFind(child, id);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class RecordingRouter(
        Func<string, object?, RibbonContextSnapshot?, bool> canExecute) : IEditorCommandRouter
    {
        public List<(string CommandId, object? Payload, RibbonContextSnapshot? Context)> Calls { get; } = new();

        public bool CanExecute(string commandId, object? payload = null, RibbonContextSnapshot? context = null)
        {
            return canExecute(commandId, payload, context);
        }

        public ValueTask<bool> ExecuteAsync(
            string commandId,
            object? payload = null,
            RibbonContextSnapshot? context = null,
            bool recordHistory = true)
        {
            Calls.Add((commandId, payload, context));
            return ValueTask.FromResult(true);
        }
    }

    private sealed class FakeViewOptions : IEditorViewOptionsService
    {
        public bool ShowInvisibles { get; set; }
        public bool ShowRuler { get; set; } = true;
        public bool ShowGridlines { get; set; }
        public bool ShowNavigationPane { get; set; }
        public PageFlowDirection PageMovement { get; set; } = PageFlowDirection.Vertical;
        public EditorViewMode ViewMode { get; set; } = EditorViewMode.PrintLayout;
    }
}
