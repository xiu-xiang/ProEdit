using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.OpenXml;
using ProEdit.Rendering.Skia;
using ProEdit.Word.Editor;
using ProEdit.Word.Editor.Hosting;

namespace ProEdit.Word.Perf;

/// <summary>
/// F32 性能基线控制台工具：生成确定性合成文档样本，测量打开/布局/输入/保存/内存/重复开关，
/// 输出带硬件、样本哈希与门槛对照的 JSON。普通 CI 不应依赖其绝对耗时。
/// </summary>
internal static class Program
{
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Wl2nXQAAAAASUVORK5CYII=");

    public static async Task<int> Main(string[] args)
    {
        var options = PerfOptions.Parse(args);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.OutputPath))!);
        var measurer = new SkiaTextMeasurer();
        var report = new PerformanceReport
        {
            StartedAtUtc = DateTimeOffset.UtcNow,
            Machine = CollectMachineInfo(),
            Parameters = options
        };

        var samples = new Dictionary<int, SampleRun>();
        foreach (var pages in options.Pages)
        {
            var sample = BuildSample(pages, options.Seed);
            var run = MeasureSample(sample, measurer, options);
            samples[pages] = run;
            report.Samples.Add(run);
            Console.WriteLine($"[sample {pages}p] actualPages={run.ActualPages} chars={run.Characters} " +
                              $"open={run.OpenMs:F1}ms layout={run.LayoutMs:F1}ms save={run.SaveMs:F1}ms " +
                              $"editP95={run.Edit?.P95Ms:F1}ms edits={run.Edit?.CompletedEdits}/{run.Edit?.RequestedEdits}");
        }

        if (options.Cycles > 0 && samples.Count > 0)
        {
            var cyclePages = samples.Keys.OrderBy(value => value).First();
            var cycleSample = BuildSample(cyclePages, options.Seed);
            report.CycleRun = await MeasureCyclesAsync(cycleSample, measurer, options);
            Console.WriteLine($"[cycles] completed={report.CycleRun.CompletedCycles}/{options.Cycles} " +
                              $"firstHeap={report.CycleRun.ManagedHeapStartBytes} lastHeap={report.CycleRun.ManagedHeapEndBytes}");
        }

        report.Evaluations = Evaluate(report, options);
        report.FinishedAtUtc = DateTimeOffset.UtcNow;

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        await File.WriteAllTextAsync(options.OutputPath, json);
        Console.WriteLine($"Wrote {options.OutputPath}");
        return 0;
    }

    private static SampleRun MeasureSample(SampleDocument sample, SkiaTextMeasurer measurer, PerfOptions options)
    {
        var run = new SampleRun
        {
            TargetPages = sample.TargetPages,
            Seed = sample.Seed,
            InputBytes = sample.DocxBytes.Length,
            InputSha256 = Convert.ToHexString(SHA256.HashData(sample.DocxBytes)),
            Paragraphs = sample.ParagraphCount,
            Characters = sample.CharacterCount,
            Tables = sample.TableCount,
            Images = sample.ImageCount,
            EstimatedPages = sample.EstimatedPages
        };

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var heapBefore = GC.GetTotalMemory(true);
        using var process = Process.GetCurrentProcess();

        var openWatch = Stopwatch.StartNew();
        var imported = new DocxImporter().LoadWithDiagnostics(new MemoryStream(sample.DocxBytes));
        openWatch.Stop();
        run.OpenMs = openWatch.Elapsed.TotalMilliseconds;
        run.Diagnostics = imported.Diagnostics.Count;
        var document = imported.Document ?? throw new InvalidOperationException("基准样本无法导入。");
        run.ImportedCharacters = CountCharacters(document);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var layoutWatch = Stopwatch.StartNew();
        var layout = new DocumentLayouter().Layout(document, new LayoutSettings(), measurer);
        layoutWatch.Stop();
        run.LayoutMs = layoutWatch.Elapsed.TotalMilliseconds;
        run.ActualPages = layout.Pages.Count;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var saveWatch = Stopwatch.StartNew();
        using (var output = new MemoryStream())
        {
            new DocxExporter().Save(document, output);
            run.SavedBytes = output.Length;
        }

        saveWatch.Stop();
        run.SaveMs = saveWatch.Elapsed.TotalMilliseconds;

        if (sample.TargetPages == 100 || (samplesWithout100(options) && sample.TargetPages == options.Pages.Max()))
        {
            run.Edit = MeasureEdits(sample.DocxBytes, measurer, options);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        run.ManagedHeapBeforeBytes = heapBefore;
        run.ManagedHeapAfterBytes = GC.GetTotalMemory(true);
        run.WorkingSetBytes = process.WorkingSet64;
        run.PeakWorkingSetBytes = process.PeakWorkingSet64;
        return run;
    }

    private static bool samplesWithout100(PerfOptions options)
    {
        return !options.Pages.Contains(100);
    }

    private static EditRun MeasureEdits(byte[] docxBytes, SkiaTextMeasurer measurer, PerfOptions options)
    {
        var run = new EditRun { RequestedEdits = options.Edits };
        var document = new DocxImporter().Load(new MemoryStream(docxBytes));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var controller = new EditorController(measurer, document);
        controller.UpdateLayout(800f, 600f);
        var middleParagraph = Math.Max(1, document.ParagraphCount / 2);
        var paragraphIndex = Math.Min(middleParagraph, Math.Max(0, document.ParagraphCount - 1));
        var paragraph = document.GetParagraph(paragraphIndex);
        var textLength = ProEdit.Editing.DocumentEditHelpers.GetParagraphText(paragraph).Length;
        var caret = new TextPosition(paragraphIndex, textLength);
        controller.SetSelection(new TextRange(caret, caret));

        var samples = new List<double>(Math.Min(options.Edits, 4096));
        var totalWatch = Stopwatch.StartNew();
        for (var i = 0; i < options.Edits; i++)
        {
            if (totalWatch.ElapsedMilliseconds >= options.EditBudgetMs)
            {
                break;
            }

            var watch = Stopwatch.StartNew();
            controller.InsertText("a");
            watch.Stop();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }

        totalWatch.Stop();
        run.CompletedEdits = samples.Count;
        run.TotalMs = totalWatch.Elapsed.TotalMilliseconds;
        if (samples.Count > 0)
        {
            var sorted = samples.OrderBy(value => value).ToArray();
            run.P50Ms = Percentile(sorted, 0.50);
            run.P95Ms = Percentile(sorted, 0.95);
            run.MaxMs = sorted[^1];
            run.MeanMs = sorted.Average();
        }

        return run;
    }

    private static async Task<CycleRun> MeasureCyclesAsync(SampleDocument sample, SkiaTextMeasurer measurer, PerfOptions options)
    {
        var run = new CycleRun { RequestedCycles = options.Cycles, SamplePages = sample.TargetPages };
        var heaps = new List<long>();
        var handles = new List<long>();
        var totalWatch = Stopwatch.StartNew();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var handleStart = TryGetHandleCount(process);
        run.ManagedHeapStartBytes = GC.GetTotalMemory(true);

        for (var i = 0; i < options.Cycles; i++)
        {
            if (totalWatch.ElapsedMilliseconds >= options.CycleBudgetMs)
            {
                break;
            }

            await using var scope = await WordDocumentScope.OpenAsync(
                new MemoryStream(sample.DocxBytes),
                new WordDocumentScopeOptions { TextMeasurer = measurer });
            var textLength = ProEdit.Editing.DocumentEditHelpers.GetParagraphText(scope.Document.GetParagraph(0)).Length;
            var position = new TextPosition(0, textLength);
            scope.SetSelection(new TextRange(position, position));
            scope.InsertText("x");
            await scope.UndoAsync();
            await scope.DisposeAsync();
            run.CompletedCycles++;
            if ((i + 1) % 10 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                heaps.Add(GC.GetTotalMemory(true));
                handles.Add(TryGetHandleCount(process));
            }
        }

        totalWatch.Stop();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        run.TotalMs = totalWatch.Elapsed.TotalMilliseconds;
        run.ManagedHeapEndBytes = GC.GetTotalMemory(true);
        run.ManagedHeapSamples = heaps;
        run.HandleSamples = handles;
        run.HandleStart = handleStart;
        run.HandleEnd = TryGetHandleCount(process);
        return run;
    }

    private static SampleDocument BuildSample(int targetPages, int seed)
    {
        var random = new Random(seed + targetPages);
        var document = new Document();
        document.Blocks.Clear();
        var imageBudget = Math.Min(30, Math.Max(3, (int)Math.Ceiling(targetPages * 0.3)));
        var imagesAdded = 0;
        var paragraphs = 0;
        var characters = 0;
        var tables = 0;
        const int paragraphsPerPage = 20;
        const int charsPerParagraph = 50;

        for (var page = 0; page < targetPages; page++)
        {
            var heading = new ParagraphBlock($"Section {page + 1}") { StyleId = "Heading1" };
            document.Blocks.Add(heading);
            paragraphs++;
            characters += heading.Text?.Length ?? 0;

            for (var line = 0; line < paragraphsPerPage; line++)
            {
                var paragraph = new ParagraphBlock(BuildLine(random, page, line, charsPerParagraph));
                document.Blocks.Add(paragraph);
                paragraphs++;
                characters += charsPerParagraph;
            }

            if (page % 10 == 0)
            {
                var table = new TableBlock();
                for (var rowIndex = 0; rowIndex < 3; rowIndex++)
                {
                    var row = new TableRow();
                    for (var column = 0; column < 3; column++)
                    {
                        var cell = new TableCell();
                        cell.Blocks.Add(new ParagraphBlock($"P{page + 1}-R{rowIndex}-C{column}"));
                        row.Cells.Add(cell);
                    }

                    table.Rows.Add(row);
                }

                document.Blocks.Add(table);
                tables++;
            }

            if (imagesAdded < imageBudget && page % Math.Max(1, targetPages / Math.Max(1, imageBudget)) == 0)
            {
                var paragraph = new ParagraphBlock();
                paragraph.Inlines.Add(new ImageInline((byte[])TinyPng.Clone(), 80f, 60f, "image/png")
                {
                    AlternativeText = "性能样本图片"
                });
                document.Blocks.Add(paragraph);
                paragraphs++;
                imagesAdded++;
            }
        }

        using var stream = new MemoryStream();
        new DocxExporter().Save(document, stream);
        return new SampleDocument
        {
            TargetPages = targetPages,
            Seed = seed,
            DocxBytes = stream.ToArray(),
            ParagraphCount = paragraphs,
            CharacterCount = characters,
            TableCount = tables,
            ImageCount = imagesAdded,
            EstimatedPages = targetPages
        };
    }

    private static string BuildLine(Random random, int page, int line, int length)
    {
        const string alphabet = "文档编辑性能基线测试，包含中英文MixedText与数字1234567890。";
        var builder = new StringBuilder(length);
        var offset = random.Next(alphabet.Length);
        for (var i = 0; i < length; i++)
        {
            builder.Append(alphabet[(offset + page + line + i) % alphabet.Length]);
        }

        return builder.ToString();
    }

    private static int CountCharacters(Document document)
    {
        var count = 0;
        foreach (var block in document.Blocks)
        {
            if (block is ParagraphBlock paragraph)
            {
                count += ProEdit.Editing.DocumentEditHelpers.GetParagraphText(paragraph).Length;
            }
        }

        return count;
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        var index = (int)Math.Ceiling(percentile * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static long TryGetHandleCount(Process process)
    {
        try
        {
            return process.HandleCount;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static MachineInfo CollectMachineInfo()
    {
        var gcInfo = GC.GetGCMemoryInfo();
        return new MachineInfo
        {
            OperatingSystem = RuntimeInformation.OSDescription,
            OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            Framework = RuntimeInformation.FrameworkDescription,
            ProcessorCount = Environment.ProcessorCount,
            ProcessorIdentifier = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? string.Empty,
            MemoryLimitBytes = gcInfo.TotalAvailableMemoryBytes,
            MachineName = Environment.MachineName,
            Is64BitProcess = Environment.Is64BitProcess,
            Culture = CultureInfo.CurrentCulture.Name,
            WorkingSetBytes = Process.GetCurrentProcess().WorkingSet64
        };
    }

    private static List<Evaluation> Evaluate(PerformanceReport report, PerfOptions options)
    {
        var evaluations = new List<Evaluation>();
        void Add(string id, string target, string status, string observed)
        {
            evaluations.Add(new Evaluation { Id = id, Target = target, Status = status, Observed = observed });
        }

        var sample20 = report.Samples.FirstOrDefault(sample => sample.TargetPages == 20);
        if (sample20 is not null)
        {
            Add(
                "20p_first_interactive",
                "冷启动后首屏可交互 ≤ 3000ms",
                "未完整评估",
                $"进程内热缓存 import+layout={sample20.OpenMs + sample20.LayoutMs:F1}ms（非真实 UI 冷启动；" +
                $"实际布局页数 {sample20.ActualPages}）");
        }

        var sample100 = report.Samples.FirstOrDefault(sample => sample.TargetPages == 100);
        if (sample100 is not null)
        {
            if (sample100.Edit is { } edit)
            {
                var complete = edit.CompletedEdits >= edit.RequestedEdits;
                var status = !complete ? "部分测量" : edit.P95Ms <= 50d ? "目标内" : "超出目标";
                Add(
                    "100p_input_p95",
                    "连续输入 1000 次，可见更新 p95 ≤ 50ms",
                    status,
                    $"{edit.CompletedEdits}/{edit.RequestedEdits} 次，p50={edit.P50Ms:F1}ms，p95={edit.P95Ms:F1}ms，" +
                    $"max={edit.MaxMs:F1}ms，总耗时={edit.TotalMs:F1}ms（单次 InsertText 含 Reflow）");
                Add(
                    "100p_input_max",
                    "单次输入 ≤ 200ms",
                    edit.CompletedEdits > 0 && edit.MaxMs <= 200d ? "目标内" : "超出目标",
                    $"max={edit.MaxMs:F1}ms");
            }

            Add(
                "100p_open_save",
                "打开/保存各 ≤ 10000ms",
                sample100.OpenMs <= 10000d && sample100.SaveMs <= 10000d ? "目标内" : "超出目标",
                $"open={sample100.OpenMs:F1}ms，save={sample100.SaveMs:F1}ms，layout={sample100.LayoutMs:F1}ms");
            Add(
                "100p_cancel_feedback",
                "取消反馈 ≤ 500ms",
                "未测量",
                "当前 DocxImporter/DocxExporter 为同步 API，尚未暴露阶段级取消；WordDocumentScope 仅在打开前与保存克隆前检查 CancellationToken。");
        }

        var sample500 = report.Samples.FirstOrDefault(sample => sample.TargetPages == 500);
        if (sample500 is not null)
        {
            var memoryLimit = 1.5d * 1024 * 1024 * 1024;
            Add(
                "500p_memory_peak",
                "内存峰值 ≤ 1.5 GiB，可取消打开，UI 无持续无响应",
                "仅测量同步内存/耗时",
                $"peakWorkingSet={sample500.PeakWorkingSetBytes / (1024d * 1024d):F1} MiB，" +
                $"managedHeapAfter={sample500.ManagedHeapAfterBytes / (1024d * 1024d):F1} MiB，" +
                $"import={sample500.OpenMs:F1}ms，layout={sample500.LayoutMs:F1}ms，save={sample500.SaveMs:F1}ms，" +
                $"pages={sample500.ActualPages}；可取消打开与 UI 响应性未验证");
            if (sample500.PeakWorkingSetBytes > memoryLimit)
            {
                evaluations[^1].Status = "超出目标";
            }
        }

        if (report.CycleRun is { } cycles)
        {
            var growth = cycles.ManagedHeapEndBytes - cycles.ManagedHeapStartBytes;
            Add(
                "100_cycles_resource_stability",
                "反复打开关闭 100 次，GC/原生资源无持续线性增长",
                cycles.CompletedCycles < cycles.RequestedCycles ? "部分测量" : "需人工审阅",
                $"{cycles.CompletedCycles}/{cycles.RequestedCycles} 次，managedHeapStart={cycles.ManagedHeapStartBytes}，" +
                $"managedHeapEnd={cycles.ManagedHeapEndBytes}，delta={growth}，" +
                $"handles={cycles.HandleStart}->{cycles.HandleEnd}");
        }

        Add(
            "reference_machine",
            "F00 固定 4 核/16 GiB/SSD 基准机；冷/热缓存、构建模式与样本哈希记录",
            "本机非指定基准机",
            $"{report.Machine.ProcessorCount} 核，可用内存限制 {report.Machine.MemoryLimitBytes / (1024d * 1024d * 1024d):F1} GiB，" +
            $"OS={report.Machine.OperatingSystem}，构建=Release，样本哈希见各 sample；需在指定基准机复测并补冷启动与 UI 帧计时。");
        return evaluations;
    }

    private sealed class PerfOptions
    {
        public List<int> Pages { get; init; } = new() { 20, 100, 500 };
        public int Edits { get; init; } = 1000;
        public int EditBudgetMs { get; init; } = 30000;
        public int Cycles { get; init; } = 100;
        public int CycleBudgetMs { get; init; } = 30000;
        public int Seed { get; init; } = 20261229;
        public string OutputPath { get; init; } = "artifacts/word-perf/win-x64-perf.json";

        public static PerfOptions Parse(string[] args)
        {
            var pages = new List<int> { 20, 100, 500 };
            var edits = 1000;
            var editBudget = 30000;
            var cycles = 100;
            var cycleBudget = 30000;
            var seed = 20261229;
            var output = "artifacts/word-perf/win-x64-perf.json";
            for (var i = 0; i < args.Length; i++)
            {
                var value = i + 1 < args.Length ? args[i + 1] : string.Empty;
                switch (args[i])
                {
                    case "--pages":
                        pages = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                            .Select(item => int.Parse(item, CultureInfo.InvariantCulture)).ToList();
                        i++;
                        break;
                    case "--edits":
                        edits = int.Parse(value, CultureInfo.InvariantCulture);
                        i++;
                        break;
                    case "--edit-budget-ms":
                        editBudget = int.Parse(value, CultureInfo.InvariantCulture);
                        i++;
                        break;
                    case "--cycles":
                        cycles = int.Parse(value, CultureInfo.InvariantCulture);
                        i++;
                        break;
                    case "--cycle-budget-ms":
                        cycleBudget = int.Parse(value, CultureInfo.InvariantCulture);
                        i++;
                        break;
                    case "--seed":
                        seed = int.Parse(value, CultureInfo.InvariantCulture);
                        i++;
                        break;
                    case "--out":
                        output = value;
                        i++;
                        break;
                }
            }

            return new PerfOptions
            {
                Pages = pages,
                Edits = edits,
                EditBudgetMs = editBudget,
                Cycles = cycles,
                CycleBudgetMs = cycleBudget,
                Seed = seed,
                OutputPath = output
            };
        }
    }

    private sealed class SampleDocument
    {
        public int TargetPages { get; init; }
        public int Seed { get; init; }
        public byte[] DocxBytes { get; init; } = Array.Empty<byte>();
        public int ParagraphCount { get; init; }
        public int CharacterCount { get; init; }
        public int TableCount { get; init; }
        public int ImageCount { get; init; }
        public int EstimatedPages { get; init; }
    }

    private sealed class PerformanceReport
    {
        public DateTimeOffset StartedAtUtc { get; set; }
        public DateTimeOffset FinishedAtUtc { get; set; }
        public MachineInfo Machine { get; set; } = new();
        public object Parameters { get; set; } = new();
        public List<SampleRun> Samples { get; set; } = new();
        public CycleRun? CycleRun { get; set; }
        public List<Evaluation> Evaluations { get; set; } = new();
    }

    private sealed class MachineInfo
    {
        public string OperatingSystem { get; set; } = string.Empty;
        public string OsArchitecture { get; set; } = string.Empty;
        public string ProcessArchitecture { get; set; } = string.Empty;
        public string Framework { get; set; } = string.Empty;
        public int ProcessorCount { get; set; }
        public string ProcessorIdentifier { get; set; } = string.Empty;
        public long MemoryLimitBytes { get; set; }
        public string MachineName { get; set; } = string.Empty;
        public bool Is64BitProcess { get; set; }
        public string Culture { get; set; } = string.Empty;
        public long WorkingSetBytes { get; set; }
    }

    private sealed class SampleRun
    {
        public int TargetPages { get; set; }
        public int Seed { get; set; }
        public int InputBytes { get; set; }
        public string InputSha256 { get; set; } = string.Empty;
        public int Paragraphs { get; set; }
        public int Characters { get; set; }
        public int Tables { get; set; }
        public int Images { get; set; }
        public int EstimatedPages { get; set; }
        public int ActualPages { get; set; }
        public int Diagnostics { get; set; }
        public int ImportedCharacters { get; set; }
        public double OpenMs { get; set; }
        public double LayoutMs { get; set; }
        public double SaveMs { get; set; }
        public long SavedBytes { get; set; }
        public EditRun? Edit { get; set; }
        public long ManagedHeapBeforeBytes { get; set; }
        public long ManagedHeapAfterBytes { get; set; }
        public long WorkingSetBytes { get; set; }
        public long PeakWorkingSetBytes { get; set; }
    }

    private sealed class EditRun
    {
        public int RequestedEdits { get; set; }
        public int CompletedEdits { get; set; }
        public double TotalMs { get; set; }
        public double MeanMs { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
    }

    private sealed class CycleRun
    {
        public int RequestedCycles { get; set; }
        public int CompletedCycles { get; set; }
        public int SamplePages { get; set; }
        public double TotalMs { get; set; }
        public long ManagedHeapStartBytes { get; set; }
        public long ManagedHeapEndBytes { get; set; }
        public List<long> ManagedHeapSamples { get; set; } = new();
        public long HandleStart { get; set; }
        public long HandleEnd { get; set; }
        public List<long> HandleSamples { get; set; } = new();
    }

    private sealed class Evaluation
    {
        public string Id { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Observed { get; set; } = string.Empty;
    }
}
