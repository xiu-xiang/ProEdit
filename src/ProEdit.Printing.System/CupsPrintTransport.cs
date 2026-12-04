using System.Globalization;
using System.Text.RegularExpressions;

namespace ProEdit.Printing.System;

/// <summary>CUPS 打印传输：使用 lp 命令，校验退出码与 stderr，并解析作业标识。</summary>
public sealed class CupsPrintTransport : IPrintTransport
{
    public const string DefaultLpCommand = "lp";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly Regex JobIdPattern = new(
        @"request id is\s+(?<id>[^\s]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly IProcessRunner _processRunner;
    private readonly string _lpCommand;
    private readonly TimeSpan _timeout;

    public CupsPrintTransport(IProcessRunner processRunner, string lpCommand = DefaultLpCommand, TimeSpan? timeout = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _lpCommand = string.IsNullOrWhiteSpace(lpCommand) ? DefaultLpCommand : lpCommand;
        _timeout = timeout ?? DefaultTimeout;
        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
    }

    public async ValueTask<PrintJobResult> SendToPrinterAsync(
        string pdfPath,
        PrintSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pdfPath);
        ArgumentNullException.ThrowIfNull(settings);
        var arguments = BuildArguments(pdfPath, settings);

        ProcessRunResult result;
        try
        {
            result = await _processRunner.RunAsync(_lpCommand, arguments, _timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return PrintJobResult.Failed("打印已取消。");
        }

        if (result.TimedOut)
        {
            return PrintJobResult.Failed($"打印命令超时（{_timeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture)} 秒）。");
        }

        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;
            detail = detail.Trim();
            return PrintJobResult.Failed(string.IsNullOrWhiteSpace(detail)
                ? $"打印命令失败（退出码 {result.ExitCode}）。"
                : $"打印命令失败（退出码 {result.ExitCode}）：{detail}");
        }

        return PrintJobResult.Success(jobId: ParseJobId(result.StandardOutput));
    }

    /// <summary>构造 lp 参数；只加入受支持的选项，不拼接 shell 字符串。</summary>
    public static IReadOnlyList<string> BuildArguments(string pdfPath, PrintSettings settings)
    {
        var arguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.PrinterName))
        {
            arguments.Add("-d");
            arguments.Add(settings.PrinterName!);
        }

        if (settings.Copies > 1)
        {
            arguments.Add("-n");
            arguments.Add(settings.Copies.ToString(CultureInfo.InvariantCulture));
        }

        switch (settings.Duplex)
        {
            case PrintDuplexMode.TwoSidedLongEdge:
                arguments.Add("-o");
                arguments.Add("sides=two-sided-long-edge");
                break;
            case PrintDuplexMode.TwoSidedShortEdge:
                arguments.Add("-o");
                arguments.Add("sides=two-sided-short-edge");
                break;
            case PrintDuplexMode.OneSided:
                arguments.Add("-o");
                arguments.Add("sides=one-sided");
                break;
        }

        if (settings.ColorMode == PrintColorMode.Grayscale)
        {
            arguments.Add("-o");
            arguments.Add("ColorModel=Gray");
        }

        if (settings.RangeKind is PrintRangeKind.CustomPages or PrintRangeKind.Selection
            && settings.CustomRanges.Count > 0)
        {
            var ranges = string.Join(
                ",",
                settings.CustomRanges.Select(range => range.Start == range.End
                    ? range.Start.ToString(CultureInfo.InvariantCulture)
                    : $"{range.Start.ToString(CultureInfo.InvariantCulture)}-{range.End.ToString(CultureInfo.InvariantCulture)}"));
            arguments.Add("-o");
            arguments.Add("page-ranges=" + ranges);
        }

        arguments.Add(pdfPath);
        return arguments;
    }

    /// <summary>从 lp 输出解析作业 ID；未找到时返回 null，不把提交成功说成已输出。</summary>
    public static string? ParseJobId(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var match = JobIdPattern.Match(output);
        return match.Success ? match.Groups["id"].Value : null;
    }
}
