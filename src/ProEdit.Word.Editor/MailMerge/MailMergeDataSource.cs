using System.Globalization;
using System.Linq;
using System.Text.Json;
using ProEdit.Documents;

namespace ProEdit.Word.Editor.MailMerge;

/// <summary>
/// 邮件合并数据源契约：核心只消费不可变记录，不保存连接字符串或宿主路径。
/// </summary>
public interface IMailMergeDataSource
{
    IReadOnlyList<string> FieldNames { get; }
    int RecordCount { get; }

    bool TryGetRecord(int index, out IReadOnlyDictionary<string, object?> values);
}

/// <summary>内存记录数据源，值可为 null、string、number、date 或 bool。</summary>
public sealed class InMemoryMailMergeDataSource : IMailMergeDataSource
{
    private readonly List<IReadOnlyDictionary<string, object?>> _records;
    private readonly List<string> _fieldNames;

    public InMemoryMailMergeDataSource(
        IEnumerable<IReadOnlyDictionary<string, object?>> records,
        IEnumerable<string>? fieldNames = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = new List<IReadOnlyDictionary<string, object?>>(records);
        _fieldNames = new List<string>();
        if (fieldNames is not null)
        {
            _fieldNames.AddRange(fieldNames);
        }

        foreach (var record in _records)
        {
            foreach (var key in record.Keys)
            {
                if (!_fieldNames.Contains(key, StringComparer.OrdinalIgnoreCase))
                {
                    _fieldNames.Add(key);
                }
            }
        }
    }

    public IReadOnlyList<string> FieldNames => _fieldNames;

    public int RecordCount => _records.Count;

    public bool TryGetRecord(int index, out IReadOnlyDictionary<string, object?> values)
    {
        if (index < 0 || index >= _records.Count)
        {
            values = null!;
            return false;
        }

        values = _records[index];
        return true;
    }
}

/// <summary>把现有 MailMergeData（全部为字符串值）适配为数据源。</summary>
public sealed class MailMergeDataDataSource : IMailMergeDataSource
{
    private readonly MailMergeData _data;

    public MailMergeDataDataSource(MailMergeData data)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
    }

    public IReadOnlyList<string> FieldNames => _data.FieldNames;

    public int RecordCount => _data.Records.Count;

    public bool TryGetRecord(int index, out IReadOnlyDictionary<string, object?> values)
    {
        if (index < 0 || index >= _data.Records.Count)
        {
            values = null!;
            return false;
        }

        var record = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in _data.Records[index].Fields)
        {
            record[pair.Key] = pair.Value;
        }

        values = record;
        return true;
    }
}

/// <summary>CSV 数据源；编码由调用方通过 StreamReader 明确指定，首行可选表头。</summary>
public sealed class CsvMailMergeDataSource : IMailMergeDataSource
{
    private readonly List<Dictionary<string, object?>> _records = new();
    private readonly List<string> _fieldNames = new();

    public CsvMailMergeDataSource(TextReader reader, bool hasHeader = true, char delimiter = ',')
    {
        ArgumentNullException.ThrowIfNull(reader);
        var rows = ParseRows(reader, delimiter);
        if (rows.Count == 0)
        {
            return;
        }

        var start = 0;
        if (hasHeader)
        {
            foreach (var column in rows[0])
            {
                _fieldNames.Add(column.Trim());
            }

            start = 1;
        }
        else
        {
            for (var index = 0; index < rows[0].Count; index++)
            {
                _fieldNames.Add($"Column{index + 1}");
            }
        }

        for (var rowIndex = start; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var record = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var columnIndex = 0; columnIndex < _fieldNames.Count; columnIndex++)
            {
                record[_fieldNames[columnIndex]] = columnIndex < row.Count ? row[columnIndex] : null;
            }

            _records.Add(record);
        }
    }

    public IReadOnlyList<string> FieldNames => _fieldNames;

    public int RecordCount => _records.Count;

    public bool TryGetRecord(int index, out IReadOnlyDictionary<string, object?> values)
    {
        if (index < 0 || index >= _records.Count)
        {
            values = null!;
            return false;
        }

        values = _records[index];
        return true;
    }

    private static List<List<string>> ParseRows(TextReader reader, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new System.Text.StringBuilder();
        var inQuotes = false;
        var hasContent = false;
        while (true)
        {
            var value = reader.Read();
            if (value < 0)
            {
                break;
            }

            var character = (char)value;
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        field.Append('"');
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            if (character == '"' && field.Length == 0)
            {
                inQuotes = true;
                hasContent = true;
                continue;
            }

            if (character == delimiter)
            {
                row.Add(field.ToString());
                field.Clear();
                hasContent = true;
                continue;
            }

            if (character is '\r' or '\n')
            {
                if (character == '\r' && reader.Peek() == '\n')
                {
                    reader.Read();
                }

                if (hasContent || field.Length > 0 || row.Count > 0)
                {
                    row.Add(field.ToString());
                    rows.Add(row);
                }

                row = new List<string>();
                field.Clear();
                hasContent = false;
                continue;
            }

            field.Append(character);
            hasContent = true;
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}

/// <summary>JSON 数组数据源；数字、布尔、字符串与 ISO 日期保持类型化。</summary>
public sealed class JsonMailMergeDataSource : IMailMergeDataSource
{
    private readonly List<Dictionary<string, object?>> _records = new();
    private readonly List<string> _fieldNames = new();

    public JsonMailMergeDataSource(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Mail merge JSON root must be an array.");
        }

        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var record = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                record[property.Name] = ConvertElement(property.Value);
                if (!_fieldNames.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
                {
                    _fieldNames.Add(property.Name);
                }
            }

            _records.Add(record);
        }
    }

    public IReadOnlyList<string> FieldNames => _fieldNames;

    public int RecordCount => _records.Count;

    public bool TryGetRecord(int index, out IReadOnlyDictionary<string, object?> values)
    {
        if (index < 0 || index >= _records.Count)
        {
            values = null!;
            return false;
        }

        values = _records[index];
        return true;
    }

    private static object? ConvertElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => ConvertString(element.GetString()),
            JsonValueKind.Number => element.TryGetInt64(out var integer)
                ? integer
                : element.TryGetDecimal(out var decimalValue)
                    ? decimalValue
                    : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => element.GetRawText()
        };
    }

    private static object? ConvertString(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        return value;
    }
}
