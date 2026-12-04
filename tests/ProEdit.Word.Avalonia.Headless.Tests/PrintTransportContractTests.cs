using ProEdit.Printing;
using ProEdit.Printing.System;
using Xunit;

namespace ProEdit.Word.Avalonia.Headless.Tests;

/// <summary>
/// F16 打印传输契约：参数构造、退出码/stderr、超时、取消与作业 ID 解析。
/// </summary>
public sealed class PrintTransportContractTests
{
    [Fact]
    public async Task CupsTransport_BuildsArgumentsAndParsesJobId()
    {
        var runner = new FakeProcessRunner
        {
            Result = new ProcessRunResult(0, "request id is Office_Printer-42 (1 file(s))", string.Empty, false)
        };
        var transport = new CupsPrintTransport(runner);
        var settings = new PrintSettings
        {
            PrinterName = "Office Printer",
            Copies = 2,
            Duplex = PrintDuplexMode.TwoSidedLongEdge,
            ColorMode = PrintColorMode.Grayscale,
            RangeKind = PrintRangeKind.CustomPages,
            CustomRanges = new[] { new PrintPageRange(1, 2), new PrintPageRange(4, 4) }
        };

        var result = await transport.SendToPrinterAsync("/tmp/a b.pdf", settings);

        Assert.True(result.Succeeded);
        Assert.Equal("Office_Printer-42", result.JobId);
        Assert.Equal("lp", runner.FileName);
        Assert.Equal(
            new[]
            {
                "-d", "Office Printer",
                "-n", "2",
                "-o", "sides=two-sided-long-edge",
                "-o", "ColorModel=Gray",
                "-o", "page-ranges=1-2,4",
                "/tmp/a b.pdf"
            },
            runner.Arguments!.ToArray());
    }

    [Fact]
    public async Task CupsTransport_NonZeroExit_ReturnsFailureWithStderr()
    {
        var runner = new FakeProcessRunner
        {
            Result = new ProcessRunResult(1, string.Empty, "lp: Error - no such printer", false)
        };
        var transport = new CupsPrintTransport(runner);

        var result = await transport.SendToPrinterAsync("doc.pdf", new PrintSettings { PrinterName = "Missing" });

        Assert.False(result.Succeeded);
        Assert.Contains("退出码 1", result.Message, StringComparison.Ordinal);
        Assert.Contains("no such printer", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CupsTransport_Timeout_IsNotReportedAsSuccess()
    {
        var runner = new FakeProcessRunner
        {
            Result = new ProcessRunResult(-1, string.Empty, string.Empty, true)
        };
        var transport = new CupsPrintTransport(runner, timeout: TimeSpan.FromSeconds(2));

        var result = await transport.SendToPrinterAsync("doc.pdf", new PrintSettings());

        Assert.False(result.Succeeded);
        Assert.Contains("超时", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CupsTransport_Cancellation_ReturnsCancelledResult()
    {
        var runner = new FakeProcessRunner
        {
            Exception = new OperationCanceledException()
        };
        var transport = new CupsPrintTransport(runner);

        var result = await transport.SendToPrinterAsync("doc.pdf", new PrintSettings());

        Assert.False(result.Succeeded);
        Assert.Contains("取消", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseJobId_ReturnsNullWhenUnknown()
    {
        Assert.Null(CupsPrintTransport.ParseJobId(string.Empty));
        Assert.Null(CupsPrintTransport.ParseJobId("lp: Error"));
        Assert.Equal("Printer-7", CupsPrintTransport.ParseJobId("request id is Printer-7 (1 file(s))"));
    }

    [Fact]
    public async Task ProcessRunner_RunsRealCommandAndCapturesOutput()
    {
        var runner = new ProcessRunner();

        var result = await runner.RunAsync("dotnet", new[] { "--version" }, TimeSpan.FromSeconds(30));

        Assert.True(result.Succeeded, result.StandardError);
        Assert.False(string.IsNullOrWhiteSpace(result.StandardOutput));
    }

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public ProcessRunResult Result { get; set; }
        public Exception? Exception { get; set; }
        public string? FileName { get; private set; }
        public IReadOnlyList<string>? Arguments { get; private set; }
        public TimeSpan Timeout { get; private set; }

        public Task<ProcessRunResult> RunAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            FileName = fileName;
            Arguments = arguments;
            Timeout = timeout;
            return Exception is null
                ? Task.FromResult(Result)
                : Task.FromException<ProcessRunResult>(Exception);
        }
    }
}
