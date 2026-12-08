using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProEdit.Documents;
using ProEdit.OpenXml;

namespace ProEdit.Word.Editor.MailMerge;

public sealed record MailMergeOutputOptions(
    string Directory,
    string FileNamePattern = "merged-{0}",
    bool OverwriteExisting = false);

/// <summary>命令路由可携带的批量合并请求，宿主负责选择数据源与输出目录。</summary>
public sealed record MailMergeBatchRequest(
    IMailMergeDataSource Source,
    MailMergeOptions Options,
    MailMergeOutputOptions Output);

public sealed record MailMergeRecordFailure(
    int RecordIndex,
    string FileName,
    IReadOnlyList<MailMergeDiagnostic> Diagnostics);

public sealed class MailMergeBatchResult
{
    public List<string> WrittenFiles { get; } = new();
    public List<MailMergeRecordFailure> Failures { get; } = new();
    public bool Cancelled { get; set; }
    public bool Completed => !Cancelled && Failures.Count == 0;
}

/// <summary>
/// 逐记录生成独立 DOCX：先写任务临时文件，成功后再原子发布；
/// 失败或取消保留已完成项并标记未完整成功。
/// </summary>
public sealed class MailMergeBatchExporter
{
    private static readonly Regex TokenRegex = new(@"\{([^{}]+)\}", RegexOptions.Compiled);

    public MailMergeBatchResult Export(
        Document template,
        IMailMergeDataSource source,
        MailMergeOptions options,
        MailMergeOutputOptions output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);

        var result = new MailMergeBatchResult();
        if (string.IsNullOrWhiteSpace(output.Directory))
        {
            throw new ArgumentException("Output directory is required.", nameof(output));
        }

        var directory = Path.GetFullPath(output.Directory);
        Directory.CreateDirectory(directory);
        for (var index = 0; index < source.RecordCount; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                result.Cancelled = true;
                break;
            }

            if (!source.TryGetRecord(index, out var record))
            {
                continue;
            }

            var merged = MailMergeTemplateEngine.Merge(template, record, options);
            var fileName = BuildFileName(output.FileNamePattern, index, record, options);
            if (!merged.Succeeded || merged.Document is null)
            {
                result.Failures.Add(new MailMergeRecordFailure(index, fileName, merged.Diagnostics));
                continue;
            }

            var targetPath = ResolveTargetPath(directory, fileName, output.OverwriteExisting);
            var tempPath = Path.Combine(directory, $".proedit-merge-{Guid.NewGuid():N}.tmp");
            try
            {
                new DocxExporter().Save(merged.Document, tempPath);
                // 同一目录内移动，避免跨卷非原子复制。
                File.Move(tempPath, targetPath, output.OverwriteExisting);
                result.WrittenFiles.Add(targetPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                TryDelete(tempPath);
                result.Failures.Add(new MailMergeRecordFailure(
                    index,
                    fileName,
                    new[] { new MailMergeDiagnostic(MailMergeDiagnosticKind.EvaluationFailed, string.Empty, exception.Message) }));
            }
        }

        return result;
    }

    private static string BuildFileName(
        string pattern,
        int recordIndex,
        IReadOnlyDictionary<string, object?> record,
        MailMergeOptions options)
    {
        var effectivePattern = string.IsNullOrWhiteSpace(pattern) ? "merged-{0}" : pattern;
        var value = TokenRegex.Replace(effectivePattern, match =>
        {
            var token = match.Groups[1].Value.Trim();
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                return (recordIndex + 1).ToString(CultureInfo.InvariantCulture);
            }

            if (record.TryGetValue(token, out var fieldValue))
            {
                return fieldValue switch
                {
                    null => string.Empty,
                    DateTimeOffset date => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                    DateTime date => date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => fieldValue.ToString() ?? string.Empty
                };
            }

            return string.Empty;
        });

        var fileName = SanitizeFileName(value);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = $"merged-{recordIndex + 1}";
        }

        return Path.HasExtension(fileName) ? fileName : fileName + ".docx";
    }

    /// <summary>去除目录分隔符与非法字符，防止数据值逃逸目标目录。</summary>
    private static string SanitizeFileName(string value)
    {
        var builder = new StringBuilder(value.Length);
        var invalid = Path.GetInvalidFileNameChars();
        foreach (var character in value)
        {
            if (character is '/' or '\\' || Array.IndexOf(invalid, character) >= 0)
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString().Trim().TrimStart('.').Trim();
    }

    private static string ResolveTargetPath(string directory, string fileName, bool overwriteExisting)
    {
        var candidate = Path.Combine(directory, fileName);
        if (overwriteExisting || !File.Exists(candidate))
        {
            return candidate;
        }

        var name = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var sequence = 2; sequence < 10000; sequence++)
        {
            var numbered = Path.Combine(directory, $"{name} ({sequence}){extension}");
            if (!File.Exists(numbered))
            {
                return numbered;
            }
        }

        throw new IOException("Unable to allocate a unique output file name.");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
