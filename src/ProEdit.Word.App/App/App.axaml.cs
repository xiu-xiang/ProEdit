using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using ReactiveUI;
using ReactiveUI.Avalonia;
using System.IO;
using ProEdit.Word.Avalonia;
namespace ProEdit.Word.App;

public partial class App : Application
{
    public override void Initialize()
    {
        RxSchedulers.MainThreadScheduler = AvaloniaScheduler.Instance;
        AvaloniaXamlLoader.Load(this);
        Resources.MergedDictionaries.Add(new ResourceInclude(new Uri("avares://ProEdit.Word.Avalonia/"))
        {
            Source = new Uri("avares://ProEdit.Word.Avalonia/WordEditorResources.axaml")
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? path = null;
            if (desktop.Args is { Length: > 0 })
            {
                var candidate = desktop.Args[0];
                if (File.Exists(candidate))
                {
                    var extension = Path.GetExtension(candidate);
                    if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".docm", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".md", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".rtf", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".pdx", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".ps", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".eps", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".xps", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".oxps", StringComparison.OrdinalIgnoreCase))
                    {
                        path = candidate;
                    }
                }
            }

            var window = new MainWindow(null, path);
            desktop.MainWindow = window;

            // 未指定启动文件时，尝试恢复上次异常退出留下的完整快照。
            if (path is null)
            {
                window.Opened += async (_, _) =>
                {
                    try
                    {
                        var editor = window.FindControl<WordEditorControl>("EditorControl");
                        if (editor is not null)
                        {
                            await editor.TryRestoreLatestRecoveryAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Recovery prompt failed: {ex.Message}");
                    }
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
