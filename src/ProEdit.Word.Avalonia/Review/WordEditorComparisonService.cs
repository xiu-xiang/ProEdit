using System.Globalization;
using System.Reactive;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.OpenXml;
using ProEdit.Word.Editor.Comparison;

namespace ProEdit.Word.Avalonia;

internal sealed class WordEditorComparisonService : IReviewComparisonDialogService
{
    private readonly Func<Window?> _ownerProvider;
    private readonly IEditorDialogService _dialogService;
    private readonly Func<Document, Window?> _windowFactory;
    private readonly DocumentComparisonService _comparisonService = new();
    private readonly DocumentMergeService _mergeService = new();

    public WordEditorComparisonService(
        Func<Window?> ownerProvider,
        IEditorDialogService dialogService,
        Func<Document, Window?> windowFactory)
    {
        _ownerProvider = ownerProvider ?? throw new ArgumentNullException(nameof(ownerProvider));
        _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        _windowFactory = windowFactory ?? throw new ArgumentNullException(nameof(windowFactory));
    }

    public async ValueTask<bool> CompareDocumentsAsync(Document currentDocument)
    {
        ArgumentNullException.ThrowIfNull(currentDocument);
        var owner = _ownerProvider();
        if (owner is null)
        {
            return false;
        }

        var target = await PickDocumentAsync(owner, "选择要比较的文档");
        if (target is null)
        {
            return false;
        }

        var result = _comparisonService.Compare(currentDocument, target, new DocumentComparisonOptions());
        var window = _windowFactory(result.Document);
        if (window is null)
        {
            await _dialogService.ShowMessageAsync(
                "比较文档",
                $"比较完成：{result.Document.Revisions.Timeline.Count} 处修订，{result.Diagnostics.Count} 条诊断。");
            return true;
        }

        window.Show(owner);
        window.Activate();
        return true;
    }

    public async ValueTask<bool> CombineDocumentsAsync(Document currentDocument)
    {
        ArgumentNullException.ThrowIfNull(currentDocument);
        var owner = _ownerProvider();
        if (owner is null)
        {
            return false;
        }

        var baseline = await PickDocumentAsync(owner, "选择双方的共同基线文档");
        if (baseline is null)
        {
            return false;
        }

        var remote = await PickDocumentAsync(owner, "选择要合并的对方文档");
        if (remote is null)
        {
            return false;
        }

        return await CombineLoadedDocumentsAsync(currentDocument, baseline, remote);
    }

    /// <summary>在已加载三份文档的前提下执行基线确认、冲突解决与结果打开。</summary>
    internal async ValueTask<bool> CombineLoadedDocumentsAsync(Document local, Document baseline, Document remote)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(remote);

        var fingerprint = DocumentMergeService.ComputeBaselineFingerprint(baseline);
        var confirmed = await _dialogService.ConfirmAsync(
            "合并文档",
            "请确认所选文档是本地与对方修改的共同基线。\n" +
            $"基线指纹：{fingerprint}");
        if (!confirmed)
        {
            return false;
        }

        var initial = _mergeService.Merge(new DocumentMergeRequest(
            baseline,
            local,
            remote,
            expectedBaselineFingerprint: fingerprint));

        if (initial.Succeeded)
        {
            return await OpenMergedResultAsync(initial.MergedDocument!, initial.Statistics, initial.Diagnostics.Count);
        }

        if (initial.Diagnostics.Any(static d => d.Kind == DocumentMergeDiagnosticKind.BaselineNotConfirmed
            || d.Kind == DocumentMergeDiagnosticKind.BaselineFingerprintMismatch))
        {
            await _dialogService.ShowMessageAsync(
                "合并文档",
                string.Join("\n", initial.Diagnostics.Select(static d => d.Message)));
            return false;
        }

        if (!initial.HasUnresolvedConflicts || initial.Conflicts.Count == 0)
        {
            await _dialogService.ShowMessageAsync(
                "合并文档",
                "当前差异无法自动合并，也未产生可解决的冲突。请检查诊断信息。");
            return false;
        }

        var resolutions = await PickConflictResolutionsAsync(initial.Conflicts);
        if (resolutions is null)
        {
            return false;
        }

        var resolved = _mergeService.Merge(new DocumentMergeRequest(
            baseline,
            local,
            remote,
            expectedBaselineFingerprint: fingerprint,
            resolutions: resolutions));

        if (!resolved.Succeeded)
        {
            await _dialogService.ShowMessageAsync("合并文档", "冲突解决后仍未能生成合并文档，请重试。");
            return false;
        }

        return await OpenMergedResultAsync(resolved.MergedDocument!, resolved.Statistics, resolved.Diagnostics.Count);
    }

    private async ValueTask<IReadOnlyDictionary<string, DocumentMergeResolutionKind>?> PickConflictResolutionsAsync(
        IReadOnlyList<DocumentMergeConflict> conflicts)
    {
        var owner = _ownerProvider();
        if (owner is null)
        {
            return null;
        }

        var viewModel = new DocumentMergeConflictDialogViewModel(conflicts);
        var dialog = new DocumentMergeConflictDialog { DataContext = viewModel };
        viewModel.CloseRequested.RegisterHandler(context =>
        {
            context.SetOutput(Unit.Default);
            dialog.Close(viewModel);
        });

        var result = await dialog.ShowDialog<DocumentMergeConflictDialogViewModel?>(owner);
        return result is { Confirmed: true } ? result.Resolutions : null;
    }

    private async ValueTask<bool> OpenMergedResultAsync(
        Document merged,
        DocumentMergeStatistics statistics,
        int diagnosticCount)
    {
        var summary = string.Format(
            CultureInfo.CurrentCulture,
            "合并完成：自动合并 {0} 块，采用本地 {1} 处，采用对方 {2} 处，已解决冲突 {3} 处，诊断 {4} 条。",
            statistics.AutoMergedBlocks,
            statistics.AppliedLocalChanges,
            statistics.AppliedRemoteChanges,
            statistics.ConflictCount,
            diagnosticCount);

        var window = _windowFactory(merged);
        if (window is null)
        {
            await _dialogService.ShowMessageAsync("合并文档", summary);
            return true;
        }

        var owner = _ownerProvider();
        if (owner is null)
        {
            window.Show();
        }
        else
        {
            window.Show(owner);
        }

        window.Activate();
        return true;
    }

    private async ValueTask<Document?> PickDocumentAsync(Window owner, string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Word 文档")
                {
                    Patterns = new[] { "*.docx" }
                }
            }
        });

        if (files.Count == 0)
        {
            return null;
        }

        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return new DocxImporter().Load(stream);
        }
        catch (Exception ex)
        {
            await _dialogService.ShowMessageAsync("合并文档", $"无法打开文档：{ex.Message}");
            return null;
        }
    }
}
