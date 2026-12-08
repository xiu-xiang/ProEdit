using System.Globalization;
using ProEdit.Documents;
using ProEdit.Editing;

namespace ProEdit.Word.Editor.MailMerge;

public enum MailMergeMissingFieldBehavior
{
    /// <summary>缺字段让该记录合并失败并返回诊断。</summary>
    Error,
    /// <summary>缺字段按空字符串输出，仅供显式选择。</summary>
    Empty
}

public sealed class MailMergeOptions
{
    public CultureInfo Culture { get; set; } = CultureInfo.CurrentCulture;
    public MailMergeMissingFieldBehavior MissingFieldBehavior { get; set; } = MailMergeMissingFieldBehavior.Error;
    /// <summary>覆盖日期字段默认短日期格式；为空时使用区域短日期。</summary>
    public string? DateFormat { get; set; }
    /// <summary>覆盖数值字段格式；为空时使用区域默认格式。</summary>
    public string? NumberFormat { get; set; }
}

public enum MailMergeDiagnosticKind
{
    MissingField,
    UnsupportedField,
    EvaluationFailed
}

public readonly record struct MailMergeDiagnostic(
    MailMergeDiagnosticKind Kind,
    string FieldName,
    string Message);

public sealed class MailMergeResult
{
    public Document? Document { get; init; }
    public IReadOnlyList<MailMergeDiagnostic> Diagnostics { get; init; } = Array.Empty<MailMergeDiagnostic>();
    public bool Succeeded => Document is not null;
}

/// <summary>
/// 在模板克隆上合并一条记录，不修改调用方文档；预览与批量输出共用同一求值规则。
/// </summary>
public static class MailMergeTemplateEngine
{
    public static MailMergeResult Merge(
        Document template,
        IReadOnlyDictionary<string, object?> record,
        MailMergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(record);
        options ??= new MailMergeOptions();

        var clone = DocumentClone.Clone(template);
        var diagnostics = new List<MailMergeDiagnostic>();
        var failed = false;
        foreach (var paragraph in EnumerateAllParagraphs(clone))
        {
            if (ReplaceFields(paragraph, record, options, diagnostics, ref failed))
            {
                paragraph.Text = DocumentEditHelpers.GetParagraphText(paragraph);
            }
        }

        if (failed)
        {
            return new MailMergeResult { Diagnostics = diagnostics };
        }

        return new MailMergeResult { Document = clone, Diagnostics = diagnostics };
    }

    private static bool ReplaceFields(
        ParagraphBlock paragraph,
        IReadOnlyDictionary<string, object?> record,
        MailMergeOptions options,
        List<MailMergeDiagnostic> diagnostics,
        ref bool failed)
    {
        var inlines = paragraph.Inlines;
        if (inlines.Count == 0)
        {
            return false;
        }

        var replaced = false;
        var index = 0;
        while (index < inlines.Count)
        {
            if (inlines[index] is not FieldStartInline start)
            {
                index++;
                continue;
            }

            start.Definition ??= FieldInstructionParser.Parse(start.Instruction);
            var definition = start.Definition;
            if (definition is null || !IsMergeFieldKind(definition.Kind))
            {
                index++;
                continue;
            }

            if (!TryFindFieldRange(inlines, index + 1, out var separatorIndex, out var endIndex))
            {
                index++;
                continue;
            }

            if (!TryResolveFieldText(definition, record, options, out var text, out var diagnostic))
            {
                diagnostics.Add(diagnostic);
                failed |= diagnostic.Kind == MailMergeDiagnosticKind.MissingField
                          && options.MissingFieldBehavior == MailMergeMissingFieldBehavior.Error;
                // 失败记录保留字段原文，便于诊断与重试。
                index = endIndex + 1;
                continue;
            }

            var resultStyle = FindResultStyle(inlines, separatorIndex + 1, endIndex);
            inlines.RemoveRange(index, endIndex - index + 1);
            inlines.Insert(index, new RunInline(text, resultStyle?.Style?.Clone()) { StyleId = resultStyle?.StyleId });
            index++;
            replaced = true;
        }

        return replaced;
    }

    private static bool IsMergeFieldKind(FieldKind kind)
    {
        return kind is FieldKind.MergeField or FieldKind.AddressBlock or FieldKind.GreetingLine;
    }

    private static bool TryResolveFieldText(
        FieldDefinition definition,
        IReadOnlyDictionary<string, object?> record,
        MailMergeOptions options,
        out string text,
        out MailMergeDiagnostic diagnostic)
    {
        text = string.Empty;
        diagnostic = default;
        switch (definition.Kind)
        {
            case FieldKind.MergeField:
            {
                var name = definition.Arguments.Count > 0 ? definition.Arguments[0].Value.Trim() : string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                {
                    diagnostic = new MailMergeDiagnostic(MailMergeDiagnosticKind.EvaluationFailed, string.Empty, "MERGEFIELD requires a field name.");
                    return false;
                }

                if (!record.TryGetValue(name, out var value))
                {
                    if (options.MissingFieldBehavior == MailMergeMissingFieldBehavior.Empty)
                    {
                        return true;
                    }

                    diagnostic = new MailMergeDiagnostic(MailMergeDiagnosticKind.MissingField, name, $"Record does not contain field '{name}'.");
                    return false;
                }

                text = FormatValue(value, options, definition);
                return true;
            }
            case FieldKind.AddressBlock:
                text = ComposeAddressBlock(record, options);
                return true;
            case FieldKind.GreetingLine:
                text = ComposeGreetingLine(record, options);
                return true;
            default:
                diagnostic = new MailMergeDiagnostic(MailMergeDiagnosticKind.UnsupportedField, definition.Name, $"Field '{definition.Name}' is not merged.");
                return false;
        }
    }

    private static string FormatValue(object? value, MailMergeOptions options)
    {
        return FormatValue(value, options, null);
    }

    private static string FormatValue(object? value, MailMergeOptions options, FieldDefinition? definition)
    {
        var dateFormat = ResolveSwitchValue(definition, "\\@") ?? options.DateFormat ?? "d";
        var numberFormat = ResolveSwitchValue(definition, "\\#") ?? options.NumberFormat;
        return value switch
        {
            null => string.Empty,
            DateTimeOffset date => date.ToString(dateFormat, options.Culture),
            DateTime date => date.ToString(dateFormat, options.Culture),
            bool boolean => boolean.ToString(),
            IFormattable formattable => formattable.ToString(numberFormat, options.Culture),
            _ => value.ToString() ?? string.Empty
        };
    }

    private static string? ResolveSwitchValue(FieldDefinition? definition, string name)
    {
        if (definition is null)
        {
            return null;
        }

        foreach (var fieldSwitch in definition.Switches)
        {
            if (string.Equals(fieldSwitch.Name, name, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(fieldSwitch.Value))
            {
                return fieldSwitch.Value;
            }
        }

        return null;
    }

    private static string ComposeAddressBlock(IReadOnlyDictionary<string, object?> record, MailMergeOptions options)
    {
        var name = Join(" ", Resolve(record, options, "FirstName", "First Name"), Resolve(record, options, "LastName", "Last Name"));
        var line1 = Join(", ", Resolve(record, options, "Company"), Resolve(record, options, "Address"));
        var line2 = Join(" ", Resolve(record, options, "City"), Resolve(record, options, "State"), Resolve(record, options, "Zip", "PostalCode", "Postal Code"));
        var line3 = Join(", ", line2, Resolve(record, options, "Country"));
        return Join(", ", name, line1, line3);
    }

    private static string ComposeGreetingLine(IReadOnlyDictionary<string, object?> record, MailMergeOptions options)
    {
        var name = Join(" ", Resolve(record, options, "Title"), Resolve(record, options, "FirstName", "First Name"), Resolve(record, options, "LastName", "Last Name"));
        return string.IsNullOrWhiteSpace(name) ? "Dear," : $"Dear {name},";
    }

    private static string Resolve(
        IReadOnlyDictionary<string, object?> record,
        MailMergeOptions options,
        params string[] keys)
    {
        foreach (var key in keys)
        {
            if (record.TryGetValue(key, out var value))
            {
                return FormatValue(value, options);
            }
        }

        return string.Empty;
    }

    private static string Join(string separator, params string[] values)
    {
        var parts = new List<string>();
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add(value.Trim());
            }
        }

        return string.Join(separator, parts);
    }

    private static RunInline? FindResultStyle(IReadOnlyList<Inline> inlines, int startIndex, int endIndex)
    {
        for (var index = Math.Max(0, startIndex); index < endIndex && index < inlines.Count; index++)
        {
            if (inlines[index] is RunInline run)
            {
                return run;
            }
        }

        return null;
    }

    private static bool TryFindFieldRange(
        IReadOnlyList<Inline> inlines,
        int startIndex,
        out int separatorIndex,
        out int endIndex)
    {
        separatorIndex = -1;
        endIndex = -1;
        for (var index = Math.Max(0, startIndex); index < inlines.Count; index++)
        {
            if (inlines[index] is FieldSeparatorInline && separatorIndex < 0)
            {
                separatorIndex = index;
                continue;
            }

            if (inlines[index] is FieldEndInline)
            {
                endIndex = index;
                break;
            }
        }

        return separatorIndex >= 0 && endIndex > separatorIndex;
    }

    private static IEnumerable<ParagraphBlock> EnumerateAllParagraphs(Document document)
    {
        foreach (var paragraph in EnumerateParagraphs(document.Blocks))
        {
            yield return paragraph;
        }

        foreach (var story in new[] { document.Header, document.Footer, document.FirstHeader, document.FirstFooter, document.EvenHeader, document.EvenFooter })
        {
            foreach (var paragraph in EnumerateParagraphs(story.Blocks))
            {
                yield return paragraph;
            }
        }
    }

    private static IEnumerable<ParagraphBlock> EnumerateParagraphs(IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    yield return paragraph;
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            foreach (var paragraph in cell.Paragraphs)
                            {
                                yield return paragraph;
                            }
                        }
                    }

                    break;
            }
        }
    }
}
