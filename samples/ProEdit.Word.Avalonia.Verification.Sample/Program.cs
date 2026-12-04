using Avalonia;
using ReactiveUI.Avalonia;

namespace ProEdit.Word.Avalonia.Verification.Sample;

internal static class Program
{
    // 桌面与 Headless 分别配置 Avalonia，避免自动化测试启动真实窗口。
    [STAThread]
    public static void Main(string[] args)
    {
        AppBuilder.Configure<DesktopVerificationApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .UseReactiveUI(static _ => { })
            .LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }
}
