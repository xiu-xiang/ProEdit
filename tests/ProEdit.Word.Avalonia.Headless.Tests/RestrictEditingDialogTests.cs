using System.Linq;
using System.Reactive;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>F27 限制编辑：桌面对话框、宿主服务与菜单入口的 Headless 测试。</summary>
public sealed class RestrictEditingDialogTests
{
    [AvaloniaFact]
    public async Task RestrictEditingDialog_ViewModelCreatesModeRequest()
    {
        var viewModel = new RestrictEditingDialogViewModel(new Document());
        var closes = 0;
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            closes++;
            context.SetOutput(Unit.Default);
        });

        viewModel.SelectedModeIndex = 1;
        viewModel.Password = "secret";
        await viewModel.ConfirmCommand.Execute().ToTask();

        Assert.True(viewModel.Confirmed);
        Assert.Equal(1, closes);
        var request = viewModel.CreateRequest();
        Assert.Equal(EditProtectionMode.ReadOnly, request.Mode);
        Assert.True(request.Enforce);
        Assert.Equal("secret", request.Password);
    }

    [AvaloniaFact]
    public async Task RestrictEditingDialogService_ConfirmReturnsSelectedMode()
    {
        var owner = new Window();
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var service = new WordEditorRestrictEditingDialogService(() => owner);
            var document = new Document();
            var pending = service.RequestRestrictEditingAsync(document).AsTask();
            Dispatcher.UIThread.RunJobs();

            var dialog = Assert.Single(owner.OwnedWindows.OfType<RestrictEditingDialog>());
            var viewModel = Assert.IsType<RestrictEditingDialogViewModel>(dialog.DataContext);
            viewModel.SelectedModeIndex = 3;
            await viewModel.ConfirmCommand.Execute().ToTask();

            var request = await pending;
            Assert.NotNull(request);
            Assert.Equal(EditProtectionMode.Forms, request!.Mode);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task RestrictEditingDialogService_PasswordProtectedDocument_AllowsPasswordEntry()
    {
        var owner = new Window();
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var service = new WordEditorRestrictEditingDialogService(() => owner);
            var document = new Document();
            document.Protection.EditMode = "readOnly";
            document.Protection.Enforcement = true;
            document.Protection.Hash = "SGFzaA==";

            var pending = service.RequestRestrictEditingAsync(document).AsTask();
            Dispatcher.UIThread.RunJobs();

            var dialog = Assert.Single(owner.OwnedWindows.OfType<RestrictEditingDialog>());
            var viewModel = Assert.IsType<RestrictEditingDialogViewModel>(dialog.DataContext);
            Assert.Contains("密码", viewModel.Note);
            viewModel.SelectedModeIndex = 0;
            viewModel.Password = "secret";
            await viewModel.ConfirmCommand.Execute().ToTask();

            var request = await pending;
            Assert.NotNull(request);
            Assert.Equal(EditProtectionMode.None, request!.Mode);
            Assert.Equal("secret", request.Password);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task DocumentMenu_RestrictEditing_AppliesProtectionThroughHost()
    {
        var control = new WordEditorControl();
        var menu = new WordDocumentMenu { ItemsSource = control.DocumentMenuItems };
        DockPanel.SetDock(menu, Dock.Top);
        var owner = new Window { Width = 1000, Height = 800, Content = new DockPanel { Children = { menu, control } } };
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var document = new Document();
            document.Blocks.Clear();
            document.Blocks.Add(new ParagraphBlock("Alpha"));
            control.SetInitialDocument(document, null);
            Dispatcher.UIThread.RunJobs();

            var protectItem = control.DocumentMenuItems.Single()
                .Children.Single(item => item.Id == "menu.review")
                .Children.Single(item => item.Id == "menu.review.protect");
            Assert.NotNull(protectItem.Command);
            var pending = protectItem.Command!.Execute().ToTask();
            Dispatcher.UIThread.RunJobs();

            var dialog = Assert.Single(owner.OwnedWindows.OfType<RestrictEditingDialog>());
            var viewModel = Assert.IsType<RestrictEditingDialogViewModel>(dialog.DataContext);
            viewModel.SelectedModeIndex = 1;
            await viewModel.ConfirmCommand.Execute().ToTask();
            await pending;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(EditProtectionMode.ReadOnly, document.Protection.Mode);
            Assert.True(document.Protection.IsEnforced);
        }
        finally
        {
            owner.Close();
        }
    }
}
