using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Word.Editor.Comparison;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>F26 收尾：合并基线确认与冲突选择对话框的 Headless 测试。</summary>
public sealed class DocumentMergeDialogTests
{
    [AvaloniaFact]
    public async Task ConflictDialog_RequiresEveryConflictToBeResolved()
    {
        var conflicts = new[]
        {
            new DocumentMergeConflict("M1", DocumentMergeConflictKind.ParagraphText, 0, 0, "文字冲突", "Base", "Local", "Remote"),
            new DocumentMergeConflict("M2", DocumentMergeConflictKind.Table, 0, 2, "表格冲突", "B", "L", "R")
        };

        var viewModel = new DocumentMergeConflictDialogViewModel(conflicts);
        Assert.False(viewModel.AllResolved);
        Assert.False(await viewModel.ConfirmCommand.CanExecute.FirstAsync());

        await viewModel.Conflicts[0].ChooseLocalCommand.Execute().ToTask();
        Assert.False(viewModel.AllResolved);
        Assert.Equal(DocumentMergeResolutionKind.Local, viewModel.Resolutions["M1"]);

        await viewModel.SelectAllRemoteCommand.Execute().ToTask();
        Assert.True(viewModel.AllResolved);
        Assert.Equal(DocumentMergeResolutionKind.Remote, viewModel.Resolutions["M1"]);
        Assert.Equal(DocumentMergeResolutionKind.Remote, viewModel.Resolutions["M2"]);

        await viewModel.Conflicts[1].ChooseKeepBothCommand.Execute().ToTask();
        Assert.Equal(DocumentMergeResolutionKind.KeepBoth, viewModel.Resolutions["M2"]);
        Assert.Equal("已选：保留双方", viewModel.Conflicts[1].ResolutionText);

        var closeSignals = 0;
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            closeSignals++;
            context.SetOutput(Unit.Default);
        });
        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.True(viewModel.Confirmed);
        Assert.Equal(1, closeSignals);
    }

    [AvaloniaFact]
    public async Task ConfirmDialog_ReportsSelectedButton()
    {
        var viewModel = new ConfirmDialogViewModel { Title = "合并文档", Message = "确认基线" };
        var results = new List<bool>();
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            results.Add(context.Input);
            context.SetOutput(Unit.Default);
        });

        await viewModel.CancelCommand.Execute().ToTask();
        await viewModel.ConfirmCommand.Execute().ToTask();

        Assert.Equal(new[] { false, true }, results);
    }

    [AvaloniaFact]
    public async Task ConfirmDialogService_ReturnsSelectedResultFromWindow()
    {
        var owner = new Window();
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var service = new WordEditorDialogService(() => owner);
            var pending = service.ConfirmAsync("合并文档", "确认基线").AsTask();
            Dispatcher.UIThread.RunJobs();

            var dialog = Assert.Single(owner.OwnedWindows.OfType<ConfirmDialog>());
            var viewModel = Assert.IsType<ConfirmDialogViewModel>(dialog.DataContext);
            Assert.Equal("合并文档", viewModel.Title);
            await viewModel.ConfirmCommand.Execute().ToTask();

            Assert.True(await pending);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task CombineLoadedDocuments_CancelBaselineConfirmation_DoesNotOpenResult()
    {
        var dialogService = new FakeDialogService { ConfirmResult = false };
        var opened = new List<Document>();
        var owner = new Window();
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var service = CreateService(owner, dialogService, opened);
            var result = await service.CombineLoadedDocumentsAsync(
                CreateDocument(new ParagraphBlock("Local")),
                CreateDocument(new ParagraphBlock("Base")),
                CreateDocument(new ParagraphBlock("Remote")));

            Assert.False(result);
            Assert.Empty(opened);
            Assert.Empty(dialogService.Messages);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task CombineLoadedDocuments_NoConflicts_OpensMergedDocument()
    {
        var dialogService = new FakeDialogService { ConfirmResult = true };
        var opened = new List<Document>();
        var owner = new Window();
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var service = CreateService(owner, dialogService, opened);
            var result = await service.CombineLoadedDocumentsAsync(
                CreateDocument(new ParagraphBlock("A local"), new ParagraphBlock("B")),
                CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("B")),
                CreateDocument(new ParagraphBlock("A"), new ParagraphBlock("B remote")));

            Assert.True(result);
            var merged = Assert.Single(opened);
            Assert.Equal(new[] { "A local", "B remote" }, GetTexts(merged));
            Assert.Empty(dialogService.Messages);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task CombineLoadedDocuments_UnresolvedConflict_ResolvesThroughDialog()
    {
        var dialogService = new FakeDialogService { ConfirmResult = true };
        var opened = new List<Document>();
        var owner = new Window();
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var service = CreateService(owner, dialogService, opened);
            var pending = service.CombineLoadedDocumentsAsync(
                CreateDocument(new ParagraphBlock("Local")),
                CreateDocument(new ParagraphBlock("Base")),
                CreateDocument(new ParagraphBlock("Remote"))).AsTask();

            Dispatcher.UIThread.RunJobs();
            var conflictDialog = Assert.Single(owner.OwnedWindows.OfType<DocumentMergeConflictDialog>());
            var viewModel = Assert.IsType<DocumentMergeConflictDialogViewModel>(conflictDialog.DataContext);
            Assert.Single(viewModel.Conflicts);

            await viewModel.Conflicts[0].ChooseRemoteCommand.Execute().ToTask();
            await viewModel.ConfirmCommand.Execute().ToTask();
            await pending;

            Assert.True(pending.Result);
            Assert.Equal(new[] { "Remote" }, GetTexts(Assert.Single(opened)));
        }
        finally
        {
            owner.Close();
        }
    }

    private static WordEditorComparisonService CreateService(
        Window owner,
        IEditorDialogService dialogService,
        List<Document> opened)
    {
        return new WordEditorComparisonService(
            () => owner,
            dialogService,
            document =>
            {
                opened.Add(document);
                return new Window();
            });
    }

    private static Document CreateDocument(params ParagraphBlock[] paragraphs)
    {
        var document = new Document();
        document.Blocks.Clear();
        foreach (var paragraph in paragraphs)
        {
            document.Blocks.Add(paragraph);
        }

        return document;
    }

    private static string[] GetTexts(Document document) => document.Blocks
        .OfType<ParagraphBlock>()
        .Select(static p => DocumentEditHelpers.GetParagraphText(p))
        .ToArray();

    private sealed class FakeDialogService : IEditorDialogService
    {
        public bool ConfirmResult { get; set; }

        public List<string> Messages { get; } = new();

        public ValueTask ShowMessageAsync(string title, string message)
        {
            Messages.Add(message);
            return ValueTask.CompletedTask;
        }

        public ValueTask<string?> PromptAsync(string title, string prompt, string? initialValue = null)
        {
            return ValueTask.FromResult<string?>(null);
        }

        public ValueTask<bool> ConfirmAsync(string title, string message)
        {
            return ValueTask.FromResult(ConfirmResult);
        }
    }
}
