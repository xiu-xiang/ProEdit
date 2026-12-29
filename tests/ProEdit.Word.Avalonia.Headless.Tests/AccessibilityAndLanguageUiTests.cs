using System;
using System.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ProEdit.Documents;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F30 界面接入：审阅菜单暴露朗读/翻译/无障碍检查命令，编辑区与菜单提供自动化名称，
/// 未配置翻译服务时给出明确不可用提示。
/// </summary>
public sealed class AccessibilityAndLanguageUiTests
{
    [AvaloniaFact]
    public void DocumentMenuAndEditorView_ExposeReviewCommandsAndAutomationNames()
    {
        var (window, control, view, menu) = CreateHost();
        try
        {
            var reviewMenu = control.DocumentMenuItems.Single().Children.Single(item => item.Id == "menu.review");
            Assert.Contains(reviewMenu.Children, item => item.Id == "menu.review.readAloud"
                && item.CommandId == ProEdit.Editing.EditorReviewCommandIds.Speech.ReadAloud
                && item.Command is not null);
            Assert.Contains(reviewMenu.Children, item => item.Id == "menu.review.stopSpeech"
                && item.CommandId == ProEdit.Editing.EditorReviewCommandIds.Speech.Stop
                && item.Command is not null);
            Assert.Contains(reviewMenu.Children, item => item.Id == "menu.review.translate"
                && item.CommandId == ProEdit.Editing.EditorReviewCommandIds.Language.Translate
                && item.Command is not null);
            Assert.Contains(reviewMenu.Children, item => item.Id == "menu.review.accessibility"
                && item.CommandId == ProEdit.Editing.EditorReviewCommandIds.Accessibility.CheckAccessibility
                && item.Command is not null);

            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(view)));
            Assert.Contains("文档", AutomationProperties.GetHelpText(view));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(menu)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TranslateWithoutConfiguredService_ShowsExplicitUnavailableMessage()
    {
        var (window, control, _, _) = CreateHost();
        try
        {
            var translate = control.DocumentMenuItems.Single()
                .Children.Single(item => item.Id == "menu.review")
                .Children.Single(item => item.Id == "menu.review.translate");
            var pending = translate.Command!.Execute().ToTask();
            await WaitForAsync(() => window.OwnedWindows.Count > 0);

            var prompt = Assert.Single(window.OwnedWindows);
            Assert.Equal("翻译", prompt.Title);
            prompt.Close();
            await pending;
        }
        finally
        {
            window.Close();
        }
    }

    private static (Window Window, WordEditorControl Control, DocumentView View, WordDocumentMenu Menu) CreateHost()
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
        document.Blocks.Add(new ParagraphBlock("F30 Intro"));
        control.SetInitialDocument(document, null);
        Pump();
        var view = control.FindControl<DocumentView>("EditorView");
        Assert.NotNull(view);
        view!.RefreshLayout();
        Pump();
        return (window, control, view, menu);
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

    private static void Pump()
    {
        for (var i = 0; i < 6; i++)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }
}
