namespace ProEdit.Printing;

public sealed class PrintJobResult
{
    private PrintJobResult(bool succeeded, string? message, string? outputPath, string? jobId)
    {
        Succeeded = succeeded;
        Message = message;
        OutputPath = outputPath;
        JobId = jobId;
    }

    public bool Succeeded { get; }
    public string? Message { get; }
    public string? OutputPath { get; }

    /// <summary>打印子系统返回的作业标识；未知时为 null。</summary>
    public string? JobId { get; }

    public static PrintJobResult Success(string? outputPath = null, string? jobId = null)
    {
        return new PrintJobResult(true, null, outputPath, jobId);
    }

    public static PrintJobResult Failed(string message)
    {
        return new PrintJobResult(false, message, null, null);
    }
}
