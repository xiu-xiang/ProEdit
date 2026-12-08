using System.Globalization;
using System.Linq;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Editing;
using ProEdit.Word.Editor.MailMerge;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class MailMergeBatchTests
{
    [Fact]
    public void Merge_DoesNotMutateTemplate_AndFormatsTypedValues()
    {
        var template = CreateTemplate();
        var originalText = DocumentEditHelpers.GetParagraphText(template.GetParagraph(0));
        var record = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Name"] = "Alice",
            ["Date"] = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            ["Amount"] = 1234.5m
        };
        var options = new MailMergeOptions
        {
            Culture = CultureInfo.GetCultureInfo("de-DE"),
            DateFormat = "d",
            NumberFormat = "N2"
        };

        var result = MailMergeTemplateEngine.Merge(template, record, options);

        Assert.True(result.Succeeded);
        var text = DocumentEditHelpers.GetParagraphText(result.Document!.GetParagraph(0));
        Assert.Equal("Dear Alice on 07.12.2026, amount 1.234,50.", text);
        Assert.Equal(originalText, DocumentEditHelpers.GetParagraphText(template.GetParagraph(0)));
        Assert.Contains(template.GetParagraph(0).Inlines, static inline => inline is FieldStartInline);
    }

    [Fact]
    public void Merge_MissingField_FailsByDefault_AndCanBeExplicitlyEmpty()
    {
        var template = CreateTemplate();
        var record = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Date"] = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            ["Amount"] = 1m
        };

        var failed = MailMergeTemplateEngine.Merge(template, record, new MailMergeOptions());

        Assert.False(failed.Succeeded);
        Assert.Contains(failed.Diagnostics, static diagnostic =>
            diagnostic.Kind == MailMergeDiagnosticKind.MissingField && diagnostic.FieldName == "Name");

        var empty = MailMergeTemplateEngine.Merge(
            template,
            record,
            new MailMergeOptions { MissingFieldBehavior = MailMergeMissingFieldBehavior.Empty });
        Assert.True(empty.Succeeded);
        Assert.StartsWith("Dear  on ", DocumentEditHelpers.GetParagraphText(empty.Document!.GetParagraph(0)));
    }

    [Fact]
    public void Merge_FieldFormatSwitches_OverrideDefaultFormatting()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        AddField(paragraph, "MERGEFIELD \"Date\" \\@ \"yyyy-MM-dd\"", "Date");
        paragraph.Inlines.Add(new RunInline(" | "));
        AddField(paragraph, "MERGEFIELD \"Amount\" \\# \"0.00\"", "Amount");
        document.Blocks.Add(paragraph);
        var record = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Date"] = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            ["Amount"] = 1234.5m
        };

        var result = MailMergeTemplateEngine.Merge(
            document,
            record,
            new MailMergeOptions { Culture = CultureInfo.GetCultureInfo("de-DE") });

        Assert.True(result.Succeeded);
        Assert.Equal(
            "2026-12-07 | 1234,50",
            DocumentEditHelpers.GetParagraphText(result.Document!.GetParagraph(0)));
    }

    [Fact]
    public void JsonDataSource_PreservesTypes()
    {
        const string json = """
        [
          {"Name":"Alice","Age":30,"Active":true,"Birthday":"2026-12-07","Note":null}
        ]
        """;
        var source = new JsonMailMergeDataSource(json);

        Assert.Equal(1, source.RecordCount);
        Assert.True(source.TryGetRecord(0, out var record));
        Assert.Equal("Alice", record["Name"]);
        Assert.Equal(30L, record["Age"]);
        Assert.Equal(true, record["Active"]);
        Assert.IsType<DateTimeOffset>(record["Birthday"]);
        Assert.Null(record["Note"]);
    }

    [Fact]
    public void CsvDataSource_ParsesQuotedFieldsAndHeader()
    {
        const string csv = "Name,City\n\"Doe, John\",Berlin\nJane,Paris\n";
        var source = new CsvMailMergeDataSource(new StringReader(csv));

        Assert.Equal(2, source.RecordCount);
        Assert.True(source.TryGetRecord(0, out var first));
        Assert.Equal("Doe, John", first["Name"]);
        Assert.Equal("Berlin", first["City"]);
    }

    [Fact]
    public void Batch_ZeroRecords_ProducesNoFiles()
    {
        using var temp = new TempDirectory();
        var source = new InMemoryMailMergeDataSource(Array.Empty<IReadOnlyDictionary<string, object?>>());

        var result = new MailMergeBatchExporter().Export(
            CreateTemplate(),
            source,
            new MailMergeOptions(),
            new MailMergeOutputOptions(temp.Path, "letter-{0}"));

        Assert.True(result.Completed);
        Assert.Empty(result.WrittenFiles);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.docx"));
    }

    [Fact]
    public void Batch_MultipleRecords_WritesDeduplicatedDocuments()
    {
        using var temp = new TempDirectory();
        var source = new InMemoryMailMergeDataSource(new[]
        {
            CreateRecord("A/B"),
            CreateRecord("A:B")
        });

        var result = new MailMergeBatchExporter().Export(
            CreateTemplate(),
            source,
            new MailMergeOptions(),
            new MailMergeOutputOptions(temp.Path, "{Name}"));

        Assert.True(result.Completed);
        Assert.Equal(2, result.WrittenFiles.Count);
        Assert.All(result.WrittenFiles, static file => Assert.True(File.Exists(file)));
        Assert.All(result.WrittenFiles, file => Assert.Equal(temp.Path, Path.GetDirectoryName(file)));
        Assert.Equal(2, result.WrittenFiles.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        using var stream = File.OpenRead(result.WrittenFiles[0]);
        var reopened = new DocxImporter().Load(stream);
        Assert.Contains("Dear A", DocumentEditHelpers.GetParagraphText(reopened.GetParagraph(0)));
    }

    [Fact]
    public void Batch_MissingField_ReportsFailureAndKeepsCompletedFiles()
    {
        using var temp = new TempDirectory();
        var source = new InMemoryMailMergeDataSource(new[]
        {
            CreateRecord("Alice"),
            new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Date"] = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
                ["Amount"] = 1m
            }
        });

        var result = new MailMergeBatchExporter().Export(
            CreateTemplate(),
            source,
            new MailMergeOptions(),
            new MailMergeOutputOptions(temp.Path, "letter-{0}"));

        Assert.False(result.Completed);
        Assert.Single(result.WrittenFiles);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(1, failure.RecordIndex);
        Assert.Contains(failure.Diagnostics, static diagnostic => diagnostic.Kind == MailMergeDiagnosticKind.MissingField);
    }

    [Fact]
    public void Batch_Cancelled_KeepsCompletedFilesAndMarksPartial()
    {
        using var temp = new TempDirectory();
        var source = new InMemoryMailMergeDataSource(new[]
        {
            CreateRecord("Alice"),
            CreateRecord("Bob")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = new MailMergeBatchExporter().Export(
            CreateTemplate(),
            source,
            new MailMergeOptions(),
            new MailMergeOutputOptions(temp.Path, "letter-{0}"),
            cancellation.Token);

        Assert.True(result.Cancelled);
        Assert.False(result.Completed);
        Assert.Empty(result.WrittenFiles);
    }

    [Fact]
    public async Task CommandRoute_BatchMerge_WritesFilesAndReportsSummary()
    {
        using var temp = new TempDirectory();
        var document = CreateTemplate();
        var editor = new EditorController(new EditorTestTextMeasurer(), document);
        editor.UpdateLayout(800, 600);
        var history = new EditorCommandHistory(editor);
        var router = new EditorCommandRouterAdapter(new EditorCommandDispatcher { History = history }, editor);
        var mailings = new EditorMailingsCommandMap(router, editor, new EditorServices());
        mailings.Register();
        var request = new MailMergeBatchRequest(
            new InMemoryMailMergeDataSource(new[] { CreateRecord("Alice") }),
            new MailMergeOptions(),
            new MailMergeOutputOptions(temp.Path, "letter-{0}"));

        Assert.True(await router.ExecuteAsync(EditorMailingsCommandIds.Finish.FinishAndMerge, request));

        Assert.NotNull(mailings.LastBatchResult);
        Assert.Single(mailings.LastBatchResult!.WrittenFiles);
        var texts = new List<string>();
        for (var index = 0; index < editor.Document.ParagraphCount; index++)
        {
            texts.Add(DocumentEditHelpers.GetParagraphText(editor.Document.GetParagraph(index)));
        }

        Assert.Contains(texts, static text => text.Contains("1 files, 0 failures", StringComparison.Ordinal));
    }

    private static Dictionary<string, object?> CreateRecord(string name)
    {
        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Name"] = name,
            ["Date"] = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
            ["Amount"] = 12.5m
        };
    }

    private static Document CreateTemplate()
    {
        var document = new Document();
        document.Blocks.Clear();
        var paragraph = new ParagraphBlock();
        paragraph.Inlines.Add(new RunInline("Dear "));
        AddField(paragraph, "MERGEFIELD \"Name\"", "Name");
        paragraph.Inlines.Add(new RunInline(" on "));
        AddField(paragraph, "MERGEFIELD \"Date\"", "Date");
        paragraph.Inlines.Add(new RunInline(", amount "));
        AddField(paragraph, "MERGEFIELD \"Amount\"", "Amount");
        paragraph.Inlines.Add(new RunInline("."));
        document.Blocks.Add(paragraph);
        return document;
    }

    private static void AddField(ParagraphBlock paragraph, string instruction, string placeholder)
    {
        paragraph.Inlines.Add(new FieldStartInline(instruction));
        paragraph.Inlines.Add(new FieldSeparatorInline());
        paragraph.Inlines.Add(new RunInline(placeholder));
        paragraph.Inlines.Add(new FieldEndInline());
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proedit-merge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
