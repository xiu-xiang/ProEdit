using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ProEdit.Documents;
using ReactiveUI;
using ReactiveUI.Avalonia;

namespace ProEdit.Word.Avalonia.Verification.Sample;

internal sealed class DesktopVerificationApp : Application
{
    public override void Initialize()
    {
        RxSchedulers.MainThreadScheduler = AvaloniaScheduler.Instance;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = CreateWindow(null, desktop.Args?.FirstOrDefault());
        }

        base.OnFrameworkInitializationCompleted();
    }

    // 通过正式编辑器的入口装配窗口及初始文档。
    private static VerificationWindow CreateWindow(Document? document, string? path)
    {
        var window = new VerificationWindow();
        var editor = window.FindControl<WordEditorControl>("EditorControl")!;
        editor.OwnerWindow = window;
        editor.WindowFactory = childDocument => CreateWindow(childDocument, null);
        editor.SetInitialDocument(document, path);
        return window;
    }
}
