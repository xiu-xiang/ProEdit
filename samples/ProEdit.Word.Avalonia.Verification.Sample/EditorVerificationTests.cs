using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Storage;
using Xunit;

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// 正式 Avalonia 组件验证示例：输入/撤销重做、DOCX 原子保存与重新打开、宿主控件装配。
/// 使用 Headless 运行，不代表真机 IME、剪贴板或打印已验证。
/// </summary>
public sealed class EditorVerificationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "proedit-verify-" + Guid.NewGuid().ToString("N"));

    public EditorVerificationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [AvaloniaFact]
    public async Task DocumentView_TypingUndoRedo_WorksThroughFormalControl()
    {
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        await Dispatcher.UIThread.InvokeAsync(() => { });

        Assert.True(view.HandleHostedTextInput("验证文本"));
        await Dispatcher.UIThread.InvokeAsync(() => { });

        Assert.Equal("验证文本", GetText(view.Document));
        Assert.True(view.TryGetService<IUndoRedoService>(out var undoRedo));
        Assert.NotNull(undoRedo);
        Assert.True(undoRedo!.CanUndo);

        // 保存点语义：编辑后为脏，标记保存后变干净，再次编辑重新变脏。
        Assert.True(view.TryGetService<IEditorDocumentState>(out var documentState));
        Assert.NotNull(documentState);
        Assert.True(documentState!.IsDirty);

        documentState.MarkSaved();
        Assert.False(documentState.IsDirty);

        await undoRedo.UndoAsync();
        Assert.Equal(string.Empty, GetText(view.Document));
        Assert.True(documentState.IsDirty);

        await undoRedo.RedoAsync();
        Assert.Equal("验证文本", GetText(view.Document));
        Assert.False(documentState.IsDirty);

        window.Close();
    }

    [AvaloniaFact]
    public async Task SaveDocxAtomically_ThenReopen_PreservesTextAndRejectsStaleVersion()
    {
        var view = new DocumentView();
        var window = new Window { Width = 900, Height = 700, Content = view };
        window.Show();
        await Dispatcher.UIThread.InvokeAsync(() => { });

        Assert.True(view.HandleHostedTextInput("原子保存验证"));

        var path = Path.Combine(_directory, "文档 验证.docx");
        var storage = new FileDocumentStorage();
        StorageVersion version;
        await using (var session = await storage.BeginWriteAsync(
                         new DocumentLocation(path),
                         expectedVersion: null,
                         CancellationToken.None))
        {
            new DocxExporter().Save(view.Document, session.Content);
            version = await session.CommitAsync(CancellationToken.None);
        }

        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

        using (var stream = await storage.OpenReadAsync(new DocumentLocation(path), CancellationToken.None))
        {
            var reopened = new DocxImporter().Load(stream);
            Assert.Contains("原子保存验证", GetText(reopened));
        }

        Assert.True(storage.TryGetVersion(path, out var currentVersion));
        Assert.Equal(version, currentVersion);

        // 模拟外部改写后，携带旧版本的写入必须被拒绝且不清除原文件。
        await File.WriteAllTextAsync(path, "external");

        await Assert.ThrowsAsync<DocumentStorageConflictException>(async () =>
            await storage.BeginWriteAsync(new DocumentLocation(path), version, CancellationToken.None));

        Assert.Equal("external", await File.ReadAllTextAsync(path));

        window.Close();
    }

    [AvaloniaFact]
    public async Task WordEditorControl_HostsDocumentViewAndAcceptsInput()
    {
        var control = new WordEditorControl();
        var window = new Window { Width = 1000, Height = 800, Content = control };
        window.Show();
        await Dispatcher.UIThread.InvokeAsync(() => { });

        var view = window.GetVisualDescendants().OfType<DocumentView>().FirstOrDefault();
        Assert.NotNull(view);

        Assert.True(view!.HandleHostedTextInput("控件验证"));
        await Dispatcher.UIThread.InvokeAsync(() => { });

        Assert.Contains("控件验证", GetText(view.Document));

        window.Close();
    }

    [AvaloniaFact]
    public async Task RecoveredDocument_IsDirtyAndHasNoPath()
    {
        var control = new WordEditorControl();
        var window = new Window { Width = 1000, Height = 800, Content = control };
        window.Show();
        await Dispatcher.UIThread.InvokeAsync(() => { });

        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Text = "恢复内容";
        document.Blocks.Add(paragraph);

        control.SetInitialDocument(document, null, markSaved: false);

        var view = window.GetVisualDescendants().OfType<DocumentView>().FirstOrDefault();
        Assert.NotNull(view);
        Assert.True(view!.TryGetService<IEditorDocumentState>(out var state));
        Assert.True(state!.IsDirty);
        Assert.Contains("恢复内容", GetText(view.Document));

        window.Close();
        await Task.CompletedTask;
    }

    private static string GetText(Document document)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < document.ParagraphCount; index++)
        {
            builder.Append(DocumentEditHelpers.GetParagraphText(document.GetParagraph(index)));
        }

        return builder.ToString();
    }
}
