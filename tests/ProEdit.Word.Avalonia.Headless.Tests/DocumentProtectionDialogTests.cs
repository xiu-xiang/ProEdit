using System;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.OpenXml;
using ProEdit.OpenXml.Encryption;
using ProEdit.OpenXml.Signatures;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F28 界面层：密码对话框校验、数字签名对话框状态展示，
/// 以及正式编辑器中加密文档打开/错误密码重试/取消/签名菜单/加密保存的 Headless 流程。
/// </summary>
public sealed class DocumentProtectionDialogTests
{
    [AvaloniaFact]
    public async Task PasswordPromptDialogViewModel_ValidatesEmptyAndMismatch()
    {
        var viewModel = new PasswordPromptDialogViewModel("输入密码", "请输入", requireConfirmation: true);
        var closes = 0;
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            closes++;
            context.SetOutput(Unit.Default);
        });

        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.False(viewModel.Confirmed);
        Assert.Equal("请输入密码。", viewModel.ErrorMessage);
        Assert.Equal(0, closes);

        viewModel.Password = "abc";
        viewModel.ConfirmPassword = "abd";
        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.False(viewModel.Confirmed);
        Assert.Contains("不一致", viewModel.ErrorMessage);

        viewModel.ConfirmPassword = "abc";
        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.True(viewModel.Confirmed);
        Assert.Equal(string.Empty, viewModel.ErrorMessage);
        Assert.Equal(1, closes);

        var allowEmpty = new PasswordPromptDialogViewModel("证书密码", "可留空", allowEmpty: true);
        allowEmpty.CloseRequested.RegisterHandler(context => context.SetOutput(Unit.Default));
        await allowEmpty.ConfirmCommand.Execute().ToTask();
        Assert.True(allowEmpty.Confirmed);
        Assert.Equal(string.Empty, allowEmpty.Password);
    }

    [AvaloniaFact]
    public async Task DocumentPasswordDialogViewModel_ValidatesAndSupportsRemovalOnlyWhenEncrypted()
    {
        var viewModel = new DocumentPasswordDialogViewModel(isCurrentlyEncrypted: false);
        var closes = 0;
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            closes++;
            context.SetOutput(Unit.Default);
        });

        Assert.False(await viewModel.RemoveCommand.CanExecute.FirstAsync());
        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.False(viewModel.Confirmed);
        Assert.Equal("请输入新密码。", viewModel.ErrorMessage);
        Assert.Null(viewModel.Result);

        viewModel.Password = "secret";
        viewModel.ConfirmPassword = "other";
        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.False(viewModel.Confirmed);
        Assert.Contains("不一致", viewModel.ErrorMessage);

        viewModel.ConfirmPassword = "secret";
        await viewModel.ConfirmCommand.Execute().ToTask();
        Assert.True(viewModel.Confirmed);
        Assert.Equal(1, closes);
        Assert.NotNull(viewModel.Result);
        Assert.False(viewModel.Result!.RemovePassword);
        Assert.Equal("secret", viewModel.Result.Password);

        var encrypted = new DocumentPasswordDialogViewModel(isCurrentlyEncrypted: true);
        var encryptedCloses = 0;
        encrypted.CloseRequested.RegisterHandler(context =>
        {
            encryptedCloses++;
            context.SetOutput(Unit.Default);
        });
        Assert.True(await encrypted.RemoveCommand.CanExecute.FirstAsync());
        await encrypted.RemoveCommand.Execute().ToTask();
        Assert.True(encrypted.Confirmed);
        Assert.Equal(1, encryptedCloses);
        Assert.NotNull(encrypted.Result);
        Assert.True(encrypted.Result!.RemovePassword);
        Assert.Null(encrypted.Result.Password);
    }

    [AvaloniaFact]
    public async Task DigitalSignatureDialogViewModel_ShowsStatusAndRequestsSigning()
    {
        var document = new Document();
        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        var info = DocxPackageSignatures.Verify(new MemoryStream(stream.ToArray()));
        Assert.Equal(PackageSignatureStatus.NotSigned, info.Status);

        var viewModel = new DigitalSignatureDialogViewModel("sample.docx", info, isDocumentEncrypted: false, signatureInvalidated: false);
        var closes = 0;
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            closes++;
            context.SetOutput(Unit.Default);
        });

        Assert.Contains("未签名", viewModel.StatusText);
        Assert.Contains("无覆盖部件", viewModel.DetailText);
        Assert.True(viewModel.CanSign);
        Assert.True(await viewModel.SignCommand.CanExecute.FirstAsync());
        await viewModel.SignCommand.Execute().ToTask();
        Assert.True(viewModel.SignRequested);
        Assert.Equal(1, closes);

        var encrypted = new DigitalSignatureDialogViewModel(
            "encrypted.docx",
            PackageSignatureInfo.Unsupported("加密文档的数字签名无法在未解密状态下验证；请先输入密码打开文档。"),
            isDocumentEncrypted: true,
            signatureInvalidated: false);
        Assert.False(encrypted.CanSign);
        Assert.False(await encrypted.SignCommand.CanExecute.FirstAsync());
        Assert.Contains("加密", encrypted.Note);
        Assert.Contains("无法验证", encrypted.StatusText);
    }

    [AvaloniaFact]
    public void DocumentMenu_ExposesPasswordAndSignatureItems()
    {
        var (window, control, _) = CreateEditor();
        try
        {
            var fileMenu = control.DocumentMenuItems.Single().Children.Single(item => item.Id == "menu.file");
            var password = fileMenu.Children.Single(item => item.Id == "menu.file.password");
            var signature = fileMenu.Children.Single(item => item.Id == "menu.file.signature");
            Assert.Equal(WordDocumentMenuViewModel.HostCommands.DocumentPassword, password.CommandId);
            Assert.Equal(WordDocumentMenuViewModel.HostCommands.DigitalSignature, signature.CommandId);
            Assert.NotNull(password.Command);
            Assert.NotNull(signature.Command);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LoadDocument_EncryptedFile_PromptsPasswordRetriesAndSavesEncrypted()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proedit-ui-encrypted-{Guid.NewGuid():N}.docx");
        var (window, control, view) = CreateEditor();
        try
        {
            CreateEncryptedFile(path, "密文正文", "secret");

            var loadTask = control.LoadDocumentAsync(path);
            await WaitForAsync(() => window.OwnedWindows.OfType<PasswordPromptDialog>().Any());
            var firstDialog = Assert.Single(window.OwnedWindows.OfType<PasswordPromptDialog>());
            var firstViewModel = Assert.IsType<PasswordPromptDialogViewModel>(firstDialog.DataContext);
            firstViewModel.Password = "wrong";
            await firstViewModel.ConfirmCommand.Execute().ToTask();
            await WaitForAsync(() => window.OwnedWindows.OfType<PasswordPromptDialog>().Any(dialog => !ReferenceEquals(dialog, firstDialog)));

            var secondDialog = Assert.Single(window.OwnedWindows.OfType<PasswordPromptDialog>());
            var secondViewModel = Assert.IsType<PasswordPromptDialogViewModel>(secondDialog.DataContext);
            Assert.Contains("密码不正确", secondViewModel.ErrorMessage);
            secondViewModel.Password = "secret";
            await secondViewModel.ConfirmCommand.Execute().ToTask();
            await loadTask;
            Pump();

            Assert.Contains("密文正文", string.Join("\n", view.Document.Blocks.OfType<ParagraphBlock>().Select(block => block.Text)));
            Assert.DoesNotContain(window.OwnedWindows, owned => owned is PasswordPromptDialog);

            // 加密文档的数字签名对话框明确禁用签名并说明需要先移除密码。
            var signatureItem = FindMenuItem(control, "menu.file.signature");
            var signatureTask = signatureItem.Command!.Execute().ToTask();
            await WaitForAsync(() => window.OwnedWindows.OfType<DigitalSignatureDialog>().Any());
            var signatureDialog = Assert.Single(window.OwnedWindows.OfType<DigitalSignatureDialog>());
            var signatureViewModel = Assert.IsType<DigitalSignatureDialogViewModel>(signatureDialog.DataContext);
            Assert.Equal(PackageSignatureStatus.Unsupported, signatureViewModel.Info.Status);
            Assert.False(signatureViewModel.CanSign);
            Assert.Contains("加密", signatureViewModel.Note);
            await signatureViewModel.CloseCommand.Execute().ToTask();
            await signatureTask;

            // 保存时应沿用打开时输入的密码继续加密写入。
            var saveTask = FindMenuItem(control, "menu.file.save").Command!.Execute().ToTask();
            await saveTask;
            Pump();

            var savedBytes = await File.ReadAllBytesAsync(path);
            using var detect = new MemoryStream(savedBytes);
            Assert.True(DocxEncryptedPackage.IsEncrypted(detect));
            using var decrypted = new MemoryStream();
            DocxEncryptedPackage.Decrypt(new MemoryStream(savedBytes), decrypted, "secret");
            using var importStream = new MemoryStream(decrypted.ToArray());
            var imported = new DocxImporter().Load(importStream);
            Assert.Contains("密文正文", string.Join("\n", imported.Blocks.OfType<ParagraphBlock>().Select(block => block.Text)));
        }
        finally
        {
            window.Close();
            await TryDeleteAsync(path);
        }
    }

    [AvaloniaFact]
    public async Task LoadDocument_EncryptedFile_CancelPassword_KeepsCurrentDocument()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proedit-ui-encrypted-cancel-{Guid.NewGuid():N}.docx");
        var (window, control, view) = CreateEditor();
        try
        {
            CreateEncryptedFile(path, "不应打开", "secret");
            var loadTask = control.LoadDocumentAsync(path);
            await WaitForAsync(() => window.OwnedWindows.OfType<PasswordPromptDialog>().Any());
            var dialog = Assert.Single(window.OwnedWindows.OfType<PasswordPromptDialog>());
            var viewModel = Assert.IsType<PasswordPromptDialogViewModel>(dialog.DataContext);
            await viewModel.CancelCommand.Execute().ToTask();
            await loadTask;
            Pump();

            Assert.Contains("Intro", string.Join("\n", view.Document.Blocks.OfType<ParagraphBlock>().Select(block => block.Text)));
            Assert.DoesNotContain("不应打开", string.Join("\n", view.Document.Blocks.OfType<ParagraphBlock>().Select(block => block.Text)));
            Assert.DoesNotContain(window.OwnedWindows, owned => owned is PasswordPromptDialog);
        }
        finally
        {
            window.Close();
            await TryDeleteAsync(path);
        }
    }

    [AvaloniaFact]
    public async Task DocumentMenu_DigitalSignature_ShowsVerificationDialogForSavedDocument()
    {
        var path = Path.Combine(Path.GetTempPath(), $"proedit-ui-signature-{Guid.NewGuid():N}.docx");
        var (window, control, _) = CreateEditor();
        try
        {
            var document = new Document();
            document.Blocks.Clear();
            document.Blocks.Add(new ParagraphBlock("签名测试"));
            new DocxExporter().Save(document, path);
            await control.LoadDocumentAsync(path);
            Pump();

            var signatureItem = FindMenuItem(control, "menu.file.signature");
            var pending = signatureItem.Command!.Execute().ToTask();
            await WaitForAsync(() => window.OwnedWindows.OfType<DigitalSignatureDialog>().Any());
            var dialog = Assert.Single(window.OwnedWindows.OfType<DigitalSignatureDialog>());
            var viewModel = Assert.IsType<DigitalSignatureDialogViewModel>(dialog.DataContext);
            Assert.Equal(PackageSignatureStatus.NotSigned, viewModel.Info.Status);
            Assert.True(viewModel.CanSign);
            await viewModel.CloseCommand.Execute().ToTask();
            await pending;
        }
        finally
        {
            window.Close();
            await TryDeleteAsync(path);
        }
    }

    [AvaloniaFact]
    public async Task DocumentMenu_DigitalSignature_UnsavedDocumentShowsPrompt()
    {
        var (window, control, _) = CreateEditor();
        try
        {
            var signatureItem = FindMenuItem(control, "menu.file.signature");
            var pending = signatureItem.Command!.Execute().ToTask();
            Pump();

            var prompt = Assert.Single(window.OwnedWindows);
            Assert.Equal("数字签名", prompt.Title);
            prompt.Close();
            await pending;
        }
        finally
        {
            window.Close();
        }
    }

    private static WordMenuItemViewModel FindMenuItem(WordEditorControl control, string id)
    {
        return control.DocumentMenuItems.Single()
            .Children.Single(item => item.Id == "menu.file")
            .Children.Single(item => item.Id == id);
    }

    private static (Window Window, WordEditorControl Control, DocumentView View) CreateEditor()
    {
        var control = new WordEditorControl();
        var menu = new WordDocumentMenu { ItemsSource = control.DocumentMenuItems };
        DockPanel.SetDock(menu, Dock.Top);
        var host = new DockPanel { Children = { menu, control } };
        var window = new Window { Width = 1000, Height = 800, Content = host };
        window.Show();
        Pump();

        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock("Intro"));
        control.SetInitialDocument(document, null);
        Pump();

        var view = control.FindControl<DocumentView>("EditorView");
        Assert.NotNull(view);
        view!.RefreshLayout();
        Pump();
        return (window, control, view);
    }

    private static void CreateEncryptedFile(string path, string text, string password)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        using var docx = new MemoryStream();
        new DocxExporter().Save(document, docx);
        docx.Position = 0;
        using var encrypted = new MemoryStream();
        DocxEncryptedPackage.Encrypt(docx, encrypted, password, new DocxEncryptionOptions(spinCount: 1000));
        File.WriteAllBytes(path, encrypted.ToArray());
    }

    private static void Pump()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(15);
        }

        Pump();
    }

    private static async Task TryDeleteAsync(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }

                return;
            }
            catch (IOException) when (attempt < 9)
            {
                await Task.Delay(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 9)
            {
                await Task.Delay(50);
            }
        }
    }
}
