using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// F10 表格正式入口测试：经 DocumentView 的命令路由插入/删除行，并验证一次撤销。
/// </summary>
public sealed class WordTableTests
{
    [AvaloniaFact]
    public async Task CommandRoute_InsertRowAndUndo()
    {
        var (window, view) = CreateView(CreateTable(new[] { "A", "B" }, new[] { "C", "D" }));
        try
        {
            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));
            Assert.True(view.TryGetService<IUndoRedoService>(out var undo));

            view.GoToParagraph(0);
            Assert.True(await router!.ExecuteAsync(EditorTableCommandIds.Rows.InsertBelow));

            var table = GetTable(view.Document);
            Assert.Equal(3, table.Rows.Count);

            await undo!.UndoAsync();
            table = GetTable(view.Document);
            Assert.Equal(2, table.Rows.Count);
            Assert.Equal("A", GetCellText(table.Rows[0].Cells[0]));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task CommandRoute_DeleteRow_KeepsRemainingText()
    {
        var (window, view) = CreateView(CreateTable(new[] { "A" }, new[] { "B" }, new[] { "C" }));
        try
        {
            Assert.True(view.TryGetService<IEditorCommandRouter>(out var router));

            view.GoToParagraph(0);
            Assert.True(await router!.ExecuteAsync(EditorTableCommandIds.Rows.Delete));

            var table = GetTable(view.Document);
            Assert.Equal(2, table.Rows.Count);
            Assert.Equal("B", GetCellText(table.Rows[0].Cells[0]));
            Assert.Equal("C", GetCellText(table.Rows[1].Cells[0]));
        }
        finally
        {
            window.Close();
        }
    }

    private static (Window Window, DocumentView View) CreateView(Document document)
    {
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.LoadDocument(document);
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    private static Document CreateTable(params string[][] rows)
    {
        var document = new Document();
        document.Blocks.Clear();
        var table = new TableBlock();
        foreach (var texts in rows)
        {
            var row = new TableRow();
            foreach (var text in texts)
            {
                row.Cells.Add(new TableCell(new[] { new ParagraphBlock(text) }));
            }

            table.Rows.Add(row);
        }

        document.Blocks.Add(table);
        return document;
    }

    private static TableBlock GetTable(Document document)
    {
        return document.Blocks.OfType<TableBlock>().First();
    }

    private static string GetCellText(TableCell cell)
    {
        return string.Concat(cell.Paragraphs.Select(DocumentEditHelpers.GetParagraphText));
    }
}
