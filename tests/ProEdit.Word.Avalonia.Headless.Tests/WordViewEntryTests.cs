using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DocumentFormat.OpenXml.Packaging;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F09 正式入口测试：单一“文档”菜单、标尺与导航窗格命令直接作用于宿主 UI。
/// </summary>
public sealed class WordViewEntryTests
{
    [AvaloniaFact]
    public async Task DocumentMenu_SaveBlocksOverwriteWhenImportReportedUnsupportedContent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proedit-lossy-{Guid.NewGuid():N}.docx");
        var (window, control, view) = CreateEditor();
        try
        {
            new DocxExporter().Save(view.Document, path);
            using (var package = WordprocessingDocument.Open(path, true))
            {
                // 写入当前模型不会保留的外部图像关系。
                package.MainDocumentPart!.AddExternalRelationship(
                    "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image",
                    new Uri("https://example.invalid/image.png"));
            }
            var original = await File.ReadAllBytesAsync(path);
            await control.LoadDocumentAsync(path);
            Assert.Empty(window.OwnedWindows);

            var save = control.DocumentMenuItems.Single().Children.Single(item => item.Id == "menu.file")
                .Children.Single(item => item.Id == "menu.file.save");
            var pendingSave = save.Command!.Execute().ToTask();
            Dispatcher.UIThread.RunJobs();
            var warning = Assert.Single(window.OwnedWindows);
            Assert.Equal("DOCX 内容可能丢失", warning.Title);
            warning.Close();
            await pendingSave;
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    [AvaloniaFact]
    public async Task DocumentMenu_FindSelectsMatchAndKeepsDialogFocus()
    {
        var control = new WordEditorControl();
        var window = new Window { Width = 900, Height = 700, Content = control };
        window.Show();
        try
        {
            var view = control.FindControl<DocumentView>("EditorView")!;
            view.Focus();
            Dispatcher.UIThread.RunJobs();
            window.KeyTextInput("alpha beta");
            Dispatcher.UIThread.RunJobs();
            var find = control.DocumentMenuItems.Single().Children.Single(item => item.Id == "menu.edit")
                .Children.Single(item => item.Id == "menu.edit.find");
            await find.Command!.Execute();
            Dispatcher.UIThread.RunJobs();

            // 实际打开宿主拥有的面板，验证编辑器选区与面板焦点。
            var dialog = Assert.IsType<FindReplaceDialog>(Assert.Single(window.OwnedWindows));
            var findBox = dialog.FindControl<TextBox>("FindTextBox")!;
            Assert.True(findBox.IsFocused);
            dialog.ViewModel!.FindText = "beta";
            await dialog.ViewModel.FindNextCommand.Execute();
            Dispatcher.UIThread.RunJobs();

            Assert.True(view.TryGetService<ISelectionState>(out var selectionState));
            Assert.Equal(new TextRange(new TextPosition(0, 6), new TextPosition(0, 10)),
                selectionState!.GetSnapshot().Selection);
            Assert.True(findBox.IsFocused);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void WordEditorControl_ExposesSingleDocumentMenu()
    {
        var (window, control, _) = CreateEditor();
        try
        {
            Assert.Null(control.FindControl<Menu>("DocumentMenu"));
            var host = Assert.IsType<DockPanel>(window.Content);
            var menu = Assert.IsType<WordDocumentMenu>(host.Children[0]);
            var root = Assert.IsType<WordMenuItemViewModel>(Assert.Single(menu.Items));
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
            var horizontal = control.FindControl<HorizontalRuler>("HorizontalRuler");
            Assert.NotNull(horizontal);

            var root = Assert.Single(control.DocumentMenuItems);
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
        // 与桌面宿主一致，菜单由窗口挂载，并消费编辑器提供的菜单项。
        var menu = new WordDocumentMenu { ItemsSource = control.DocumentMenuItems };
        DockPanel.SetDock(menu, Dock.Top);
        var host = new DockPanel { Children = { menu, control } };
        var window = new Window { Width = 1000, Height = 800, Content = host };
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
