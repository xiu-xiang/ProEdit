using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class WordDocumentProtectionCredentialTests
{
    [Theory]
    [InlineData("Example", "7EEDCE64")]
    [InlineData("secret", "A7DA4D01")]
    public void ComputeLegacyHex_MatchesKnownWordVectors(string password, string expected)
    {
        Assert.Equal(expected, WordDocumentProtectionCredentialService.ComputeLegacyHex(password));
    }

    [Fact]
    public void ComputeHash_Sha512_MatchesKnownWordVector()
    {
        var salt = Convert.FromBase64String("V4hMlT5ctr9w9wpUWhIHwg==");
        var hash = WordDocumentProtectionCredentialService.ComputeHash(
            "secret", HashAlgorithmName.SHA512, salt, 100_000);

        Assert.Equal(
            "lHSWYm7xlRXHKBrKtEnTcCOB+r3ZxNvnQ1cBeaumnBx1qdAlEOFT39EcTLOHK+pj3SNVZzx2T9mtHG/epYA+kw==",
            Convert.ToBase64String(hash));
    }

    [Fact]
    public void ApplyPassword_AndVerifyPassword_AcceptsCorrectRejectsWrong()
    {
        var service = new WordDocumentProtectionCredentialService();
        var settings = new DocumentProtectionSettings();
        service.ApplyPassword("secret", settings);

        Assert.Equal(14, settings.CryptAlgorithmSid);
        Assert.Equal("rsaAES", settings.CryptProviderType);
        Assert.Equal(100_000, settings.CryptSpinCount);
        Assert.False(string.IsNullOrWhiteSpace(settings.Hash));
        Assert.False(string.IsNullOrWhiteSpace(settings.Salt));
        Assert.True(service.VerifyPassword("secret", settings));
        Assert.False(service.VerifyPassword("wrong", settings));
        Assert.False(service.VerifyPassword(string.Empty, settings));
    }

    [Theory]
    [InlineData(4, "SHA1")]
    [InlineData(12, "SHA256")]
    [InlineData(13, "SHA384")]
    [InlineData(14, "SHA512")]
    public void VerifyPassword_SupportsStandardAlgorithmIds(int sid, string algorithmName)
    {
        var algorithm = new HashAlgorithmName(algorithmName);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = WordDocumentProtectionCredentialService.ComputeHash("p@ss", algorithm, salt, 2);
        var settings = new DocumentProtectionSettings
        {
            EditMode = "readOnly",
            Enforcement = true,
            CryptAlgorithmSid = sid,
            CryptSpinCount = 2,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(hash)
        };

        var service = new WordDocumentProtectionCredentialService();
        Assert.True(service.VerifyPassword("p@ss", settings));
        Assert.False(service.VerifyPassword("other", settings));
    }

    [Fact]
    public void VerifyPassword_RejectsUnsupportedSidOrExcessiveSpinCount()
    {
        var service = new WordDocumentProtectionCredentialService();
        var settings = new DocumentProtectionSettings
        {
            Hash = "SGFzaA==",
            Salt = "U2FsdA==",
            CryptAlgorithmSid = 99,
            CryptSpinCount = 100
        };
        Assert.False(service.VerifyPassword("secret", settings));

        settings.CryptAlgorithmSid = 14;
        settings.CryptSpinCount = 20_000_000;
        Assert.False(service.VerifyPassword("secret", settings));
    }

    [Fact]
    public async Task PasswordProtection_RoundTripsThroughDocxAndGatesEdits()
    {
        var document = CreateDocument();
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var services = new EditorServices();
        var dispatcher = new EditorCommandDispatcher();
        var router = EditorHomeServiceRegistry.Register(services, dispatcher, editor);

        Assert.True(await router.ExecuteAsync(
            EditorReviewCommandIds.Protect.RestrictEditing,
            new RestrictEditingRequest(EditProtectionMode.ReadOnly, password: "secret")));
        Assert.True(document.Protection.HasPassword);
        Assert.Equal(14, document.Protection.CryptAlgorithmSid);

        editor.SetSelection(new TextRange(new TextPosition(0, 0), new TextPosition(0, 5)));
        dispatcher.Dispatch(new InsertTextCommand("X"), editor);
        Assert.Equal("Alpha", DocumentEditHelpers.GetParagraphText(document.GetParagraph(0)));

        var path = Path.Combine(Path.GetTempPath(), $"proedit-protected-{Guid.NewGuid():N}.docx");
        try
        {
            new DocxExporter().Save(document, path);
            var reopened = new DocxImporter().Load(path);
            Assert.Equal(EditProtectionMode.ReadOnly, reopened.Protection.Mode);
            Assert.True(reopened.Protection.HasPassword);
            Assert.Equal(document.Protection.Hash, reopened.Protection.Hash);
            Assert.Equal(document.Protection.Salt, reopened.Protection.Salt);

            var credential = new WordDocumentProtectionCredentialService();
            Assert.True(credential.VerifyPassword("secret", reopened.Protection));
            Assert.False(credential.VerifyPassword("nope", reopened.Protection));

            var reopenedEditor = new EditorController(new EditorTestTextMeasurer(), reopened);
            reopenedEditor.UpdateLayout(800, 600);
            var reopenedServices = new EditorServices();
            var reopenedRouter = EditorHomeServiceRegistry.Register(
                reopenedServices, new EditorCommandDispatcher(), reopenedEditor);
            await reopenedRouter.ExecuteAsync(
                EditorReviewCommandIds.Protect.RestrictEditing,
                new RestrictEditingRequest(EditProtectionMode.None, password: "wrong"));
            Assert.Equal(EditProtectionMode.ReadOnly, reopened.Protection.Mode);

            Assert.True(await reopenedRouter.ExecuteAsync(
                EditorReviewCommandIds.Protect.RestrictEditing,
                new RestrictEditingRequest(EditProtectionMode.None, password: "secret")));
            Assert.Null(reopened.Protection.EditMode);
            Assert.False(reopened.Protection.HasPassword);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static Document CreateDocument()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("Alpha"));
        document.Blocks.Add(new ParagraphBlock("Beta"));
        return document;
    }
}
