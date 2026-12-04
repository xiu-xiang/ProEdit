using Avalonia;
using Avalonia.Headless;
using ReactiveUI.Avalonia;
using Xunit;

[assembly: AvaloniaTestApplication(
    typeof(ProEdit.Word.Avalonia.Verification.Sample.VerificationSampleAppBuilder))]

// Avalonia 的全局生命周期不适合并行，验证用例串行执行。
[assembly: CollectionBehavior(DisableTestParallelization = true, MaxParallelThreads = 1)]

namespace ProEdit.Word.Avalonia.Verification.Sample;

/// <summary>
/// 验证示例使用的 Avalonia Headless 宿主：不加载桌面主题，
/// 只提供控件运行、输入与布局所需的最小环境。
/// </summary>
public sealed class VerificationSampleApp : Application
{
}

/// <summary>构建 Headless 应用，供 AvaloniaFact 使用。</summary>
public static class VerificationSampleAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<VerificationSampleApp>()
            .UseReactiveUI(static _ => { })
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
