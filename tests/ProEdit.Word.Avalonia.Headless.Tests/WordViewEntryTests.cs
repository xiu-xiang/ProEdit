using System.Linq;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F09 正式入口测试：单一“文档”菜单、标尺与导航窗格命令直接作用于宿主 UI。
/// </summary>
public sealed class WordViewEntryTests
{
    [AvaloniaFact]
    public void WordEditorControl_ExposesSingleDocumentMenu()
    {
        var (window, control, _) = CreateEditor();
        try
        {
            var menu = control.FindControl<Menu>("DocumentMenu");
            Assert.NotNull(menu);

            var items = menu!.ItemsSource!.Cast<object>().ToArray();
            Assert.Single(items);
            var root = Assert.IsType<WordMenuItemViewModel>(items[0]);
            Assert.Equal("文档", root.Title);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task RulerCommand_TogglesHostRulerVisibility()
    {
        var (window, control, view) = CreateEditor();
        try
        {
            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            var horizontal = control.FindControl<HorizontalRuler>("HorizontalRuler");
            var vertical = control.FindControl<VerticalRuler>("VerticalRuler");
            Assert.NotNull(horizontal);
            Assert.NotNull(vertical);
            Assert.True(horizontal!.IsVisible);

            Assert.True(await router!.ExecuteAsync(EditorViewCommandIds.Show.Ruler, false));
            Assert.False(horizontal.IsVisible);
            Assert.False(vertical!.IsVisible);

            Assert.True(await router.ExecuteAsync(EditorViewCommandIds.Show.Ruler, true));
            Assert.True(horizontal.IsVisible);
            Assert.True(vertical.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task NavigationPaneCommand_TogglesPaneAndNavigatesToHeading()
    {
        var (window, control, view) = CreateEditor();
        try
        {
            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<ISelectionState>(out var selectionState));

            var pane = control.FindControl<Border>("NavigationPane");
            var list = control.FindControl<ListBox>("NavigationPaneList");
            var layoutGrid = control.FindControl<Grid>("LayoutGrid");
            Assert.NotNull(pane);
            Assert.NotNull(list);
            Assert.NotNull(layoutGrid);
            Assert.False(pane!.IsVisible);

            Assert.True(await router!.ExecuteAsync(EditorViewCommandIds.Show.NavigationPane, true));
            Dispatcher.UIThread.RunJobs();

            Assert.True(pane.IsVisible);
            Assert.NotEqual(new GridLength(0), layoutGrid!.ColumnDefinitions[0].Width);

            var headings = list!.ItemsSource!.Cast<object>().ToArray();
            Assert.Single(headings);

            list.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, selectionState!.GetSnapshot().Caret.ParagraphIndex);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task ViewMenuToggle_UpdatesCheckedStateAfterExecution()
    {
        var (window, control, _) = CreateEditor();
        try
        {
            var menu = control.FindControl<Menu>("DocumentMenu");
            var horizontal = control.FindControl<HorizontalRuler>("HorizontalRuler");
            Assert.NotNull(menu);
            Assert.NotNull(horizontal);

            var root = Assert.IsType<WordMenuItemViewModel>(menu!.ItemsSource!.Cast<object>().Single());
            var rulerItem = root.Children
                .First(item => item.Id == "menu.view")
                .Children
                .First(item => item.Id == "menu.view.ruler");

            Assert.True(rulerItem.IsChecked);

            await rulerItem.Command!.Execute();

            Assert.False(horizontal!.IsVisible);
            Assert.False(rulerItem.IsChecked);
        }
        finally
        {
            window.Close();
        }
    }

    private static (Window Window, WordEditorControl Control, DocumentView View) CreateEditor()
    {
        var control = new WordEditorControl();
        var window = new Window { Width = 1000, Height = 800, Content = control };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("Intro"));
        document.Blocks.Add(new ParagraphBlock("Heading One") { StyleId = "Heading1" });
        document.Blocks.Add(new ParagraphBlock("Body"));

        control.SetInitialDocument(document, null);
        Dispatcher.UIThread.RunJobs();

        var view = control.FindControl<DocumentView>("EditorView");
        Assert.NotNull(view);
        view!.RefreshLayout();
        Dispatcher.UIThread.RunJobs();
        return (window, control, view);
    }
}
