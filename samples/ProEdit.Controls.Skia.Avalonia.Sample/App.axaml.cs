using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ReactiveUI;
using ReactiveUI.Avalonia;

namespace ProEdit.Controls.Skia.Avalonia.Sample;

public sealed partial class App : Application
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
            // 在应用入口组合平台服务与示例状态。
            var window = new MainWindow();
            var platform = new SamplePlatformService(() => window, new AvaloniaSampleDocumentStorage(() => window));
            window.DataContext = new SampleEditorViewModel(platform);
            desktop.Exit += (_, _) => platform.ResetSaveTarget();
            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
