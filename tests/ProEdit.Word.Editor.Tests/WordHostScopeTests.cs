using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.OpenXml.Encryption;
using ProEdit.Word.Editor.Hosting;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

/// <summary>
/// F31 宿主嵌入验收 H01：两个独立文档 scope 从不同流打开、分别编辑/撤销、
/// 保存到两个输出流并独立重开；释放一个 scope 后另一个继续正常，无跨实例状态串扰。
/// </summary>
public sealed class WordHostScopeTests
{
    [Fact]
    public async Task H01_TwoScopes_OpenEditUndoSaveReopenAndDisposeIndependently()
    {
        var inputA = CreateDocxStream("Document A");
        var inputB = CreateDocxStream("Document B");
        var options = new WordDocumentScopeOptions { TextMeasurer = new EditorTestTextMeasurer() };

        await using var scopeA = await WordDocumentScope.OpenAsync(inputA, options);
        await using var scopeB = await WordDocumentScope.OpenAsync(inputB, options);
        var stateEventsA = 0;
        var stateEventsB = 0;
        scopeA.StateChanged += (_, _) => stateEventsA++;
        scopeB.StateChanged += (_, _) => stateEventsB++;

        scopeA.SetSelection(EndOf(scopeA));
        scopeA.InsertText(" edited-A");
        scopeB.SetSelection(EndOf(scopeB));
        scopeB.InsertText(" edited-B");
        Assert.Equal("Document A edited-A", TextOf(scopeA));
        Assert.Equal("Document B edited-B", TextOf(scopeB));
        Assert.True(scopeA.IsDirty);
        Assert.True(scopeB.IsDirty);

        await scopeA.UndoAsync();
        Assert.Equal("Document A", TextOf(scopeA));
        Assert.Equal("Document B edited-B", TextOf(scopeB));
        await scopeA.RedoAsync();
        Assert.Equal("Document A edited-A", TextOf(scopeA));

        using var outputA = new MemoryStream();
        using var outputB = new MemoryStream();
        await scopeA.SaveAsync(outputA);
        await scopeB.SaveAsync(outputB);
        Assert.False(scopeA.IsDirty);
        Assert.False(scopeB.IsDirty);
        Assert.True(stateEventsA > 0);
        Assert.True(stateEventsB > 0);

        outputA.Position = 0;
        outputB.Position = 0;
        await using var reopenedA = await WordDocumentScope.OpenAsync(outputA, options);
        await using var reopenedB = await WordDocumentScope.OpenAsync(outputB, options);
        Assert.Equal("Document A edited-A", TextOf(reopenedA));
        Assert.Equal("Document B edited-B", TextOf(reopenedB));

        // 释放一个 scope：另一个仍可继续编辑、撤销并保存。
        await scopeA.DisposeAsync();
        Assert.True(scopeA.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => scopeA.InsertText("after dispose"));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await scopeA.ExecuteCommandAsync(EditorReviewCommandIds.Language.SetLanguage, "en-US"));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await scopeA.SaveAsync(new MemoryStream()));

        scopeB.SetSelection(EndOf(scopeB));
        scopeB.InsertText(" still-alive");
        await scopeB.UndoAsync();
        Assert.Equal("Document B edited-B", TextOf(scopeB));
        using var outputB2 = new MemoryStream();
        await scopeB.SaveAsync(outputB2);
        outputB2.Position = 0;
        await using var reopenedB2 = await WordDocumentScope.OpenAsync(outputB2, options);
        Assert.Equal("Document B edited-B", TextOf(reopenedB2));

        // 两个文档模型互不影响。
        Assert.Equal("Document A edited-A", TextOf(reopenedA));
        Assert.Equal("Document B edited-B", TextOf(reopenedB));
    }

    [Fact]
    public async Task Scope_EncryptedOpenRequiresPasswordAndPreservesEncryptionOnSave()
    {
        var plain = CreateDocxStream("Secret scope").ToArray();
        using var encrypted = new MemoryStream();
        DocxEncryptedPackage.Encrypt(new MemoryStream(plain), encrypted, "p@ss", new DocxEncryptionOptions(spinCount: 5));
        encrypted.Position = 0;

        var options = new WordDocumentScopeOptions { TextMeasurer = new EditorTestTextMeasurer() };
        var error = await Assert.ThrowsAsync<DocxEncryptionException>(async () =>
        {
            await using var _ = await WordDocumentScope.OpenAsync(new MemoryStream(encrypted.ToArray()), options);
        });
        Assert.Equal(DocxEncryptionError.PasswordRequired, error.Error);

        encrypted.Position = 0;
        await using var scope = await WordDocumentScope.OpenAsync(
            new MemoryStream(encrypted.ToArray()),
            new WordDocumentScopeOptions
            {
                TextMeasurer = options.TextMeasurer,
                Password = "p@ss"
            });
        Assert.Equal("Secret scope", TextOf(scope));

        using var saved = new MemoryStream();
        await scope.SaveAsync(saved);
        var savedBytes = saved.ToArray();
        using var detect = new MemoryStream(savedBytes);
        Assert.True(DocxEncryptedPackage.IsEncrypted(detect));
        using var decrypted = new MemoryStream();
        DocxEncryptedPackage.Decrypt(new MemoryStream(savedBytes), decrypted, "p@ss");
        using var imported = new MemoryStream(decrypted.ToArray());
        var document = new DocxImporter().Load(imported);
        Assert.Equal("Secret scope", DocumentEditHelpers.GetParagraphText(document.GetParagraph(0)));
    }

    private static MemoryStream CreateDocxStream(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        stream.Position = 0;
        return stream;
    }

    private static TextRange EndOf(WordDocumentScope scope)
    {
        var length = DocumentEditHelpers.GetParagraphText(scope.Document.GetParagraph(0)).Length;
        var position = new TextPosition(0, length);
        return new TextRange(position, position);
    }

    private static string TextOf(WordDocumentScope scope)
    {
        return DocumentEditHelpers.GetParagraphText(scope.Document.GetParagraph(0));
    }
}
