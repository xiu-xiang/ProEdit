using System.Text;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ProEdit.Word.Editor.Comparison;
using ProEdit.Word.Editor.Accessibility;
using ProEdit.Word.Editor.Language;

namespace ProEdit.Word.Editor.Editing;

public sealed class EditorReviewCommandMap
{
    private readonly EditorCommandRouterAdapter _router;
    private readonly IEditorMutableSession _session;
    private readonly EditorServices _services;
    private readonly DocumentComparisonService _comparisonService = new();
    private readonly DocumentMergeService _mergeService = new();
    private int _commentCounter;

    /// <summary>最近一次通过“比较文档”命令生成的结果，供宿主读取结果文档与诊断。</summary>
    public DocumentComparisonResult? LastComparisonResult { get; private set; }

    /// <summary>最近一次通过“合并文档”命令生成的合并结果。</summary>
    public DocumentMergeResult? LastMergeResult { get; private set; }

    /// <summary>最近一次限制编辑授权拒绝原因；成功或重置时为空。</summary>
    public string LastProtectionDenial { get; private set; } = string.Empty;

    /// <summary>最近一次无障碍规则检查结果（规则检查，不代表合规认证）。</summary>
    public AccessibilityReport? LastAccessibilityReport { get; private set; }

    /// <summary>最近一次无障碍修复结果。</summary>
    public AccessibilityFixResult? LastAccessibilityFixResult { get; private set; }

    /// <summary>最近一次翻译预览；未配置服务、取消或失败时为空。</summary>
    public TranslationPreview? LastTranslationPreview { get; private set; }

    /// <summary>最近一次翻译应用结果；过期版本会返回明确失败且不覆盖新输入。</summary>
    public TranslationApplyResult? LastTranslationApplyResult { get; private set; }

    /// <summary>最近一次朗读相关提示（无引擎、空选区或失败原因）。</summary>
    public string? LastSpeechMessage { get; private set; }

    public EditorReviewCommandMap(EditorCommandRouterAdapter router, IEditorMutableSession session, EditorServices services)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _commentCounter = FindNextCommentId(session.Document);
    }

    public void Register()
    {
        _router.RegisterAction(EditorReviewCommandIds.Proofing.SpellingGrammar, (_, __) => ShowSpellingGrammar(), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Proofing.Thesaurus, (_, __) => ShowThesaurus(), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Proofing.WordCount, (_, __) => ShowWordCount(), (context, _) => HasParagraphs(context), isUndoable: false);

        _router.RegisterAction(EditorReviewCommandIds.Proofing.ApplySuggestion, (_, payload) => ApplySuggestion(payload), (context, _) => HasParagraphs(context));
        _router.RegisterAction(EditorReviewCommandIds.Proofing.IgnoreWord, (_, __) => IgnoreWord(), (context, _) => HasParagraphs(context));
        _router.RegisterAction(EditorReviewCommandIds.Proofing.AddToDictionary, (_, __) => AddWordToDictionary(), (context, _) => HasParagraphs(context));

        _router.RegisterAction(EditorReviewCommandIds.Speech.ReadAloud, (_, __) => ReadAloud(), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Speech.Pause, (session, payload) => { _ = PauseSpeechAsync(); }, (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Speech.Resume, (session, payload) => { _ = ResumeSpeechAsync(); }, (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Speech.Stop, (session, payload) => { _ = StopSpeechAsync(); }, (context, _) => HasParagraphs(context), isUndoable: false);

        _router.RegisterAction(EditorReviewCommandIds.Accessibility.CheckAccessibility, (_, __) => CheckAccessibility(), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Accessibility.NavigateIssue, (_, payload) => NavigateAccessibilityIssue(payload), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Accessibility.ApplyFix, (_, payload) => ApplyAccessibilityFix(payload), (context, _) => HasParagraphs(context));

        _router.RegisterAction(EditorReviewCommandIds.Language.Translate, (_, payload) => Translate(payload), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(
            EditorReviewCommandIds.Language.ApplyTranslation,
            (_, payload) => ApplyTranslation(payload),
            (context, payload) => HasParagraphs(context) && CanApplyTranslation(payload));
        _router.RegisterAction(EditorReviewCommandIds.Language.SetLanguage, (_, payload) => SetLanguage(payload), (context, _) => HasParagraphs(context));

        _router.RegisterAction(EditorReviewCommandIds.Comments.NewComment, (_, payload) => InsertComment(payload), (context, _) => HasParagraphs(context));
        _router.RegisterAction(EditorReviewCommandIds.Comments.ReplyComment, (_, payload) => ReplyToComment(payload), (context, _) => HasComments(context));
        _router.RegisterAction(EditorReviewCommandIds.Comments.DeleteComment, (_, payload) => DeleteComment(payload), (context, _) => HasComments(context));
        _router.RegisterAction(EditorReviewCommandIds.Comments.ResolveComment, (_, payload) => ToggleCommentResolved(payload), (context, _) => HasComments(context));
        _router.RegisterAction(EditorReviewCommandIds.Comments.PreviousComment, (_, __) => NavigateComment(-1), (context, _) => HasComments(context));
        _router.RegisterAction(EditorReviewCommandIds.Comments.NextComment, (_, __) => NavigateComment(1), (context, _) => HasComments(context));

        _router.RegisterAction(EditorReviewCommandIds.Tracking.TrackChangesToggle, (_, payload) => ToggleTrackChanges(payload));
        _router.RegisterAction(EditorReviewCommandIds.Tracking.ShowMarkup, (_, payload) => SetMarkupMode(payload), (context, _) => CanToggleReviewPane(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Tracking.ReviewingPane, (_, __) => ToggleReviewingPane(), (context, _) => CanToggleReviewPane(context), isUndoable: false);

        _router.RegisterAction(EditorReviewCommandIds.Changes.Accept, (_, __) => ApplyRevision(true), (context, _) => HasRevisions(context));
        _router.RegisterAction(EditorReviewCommandIds.Changes.Reject, (_, __) => ApplyRevision(false), (context, _) => HasRevisions(context));
        _router.RegisterAction(EditorReviewCommandIds.Changes.AcceptAll, (_, __) => ApplyAllRevisions(true), (context, _) => HasRevisions(context));
        _router.RegisterAction(EditorReviewCommandIds.Changes.RejectAll, (_, __) => ApplyAllRevisions(false), (context, _) => HasRevisions(context));
        _router.RegisterAction(EditorReviewCommandIds.Changes.PreviousChange, (_, __) => NavigateRevision(-1), (context, _) => HasRevisions(context));
        _router.RegisterAction(EditorReviewCommandIds.Changes.NextChange, (_, __) => NavigateRevision(1), (context, _) => HasRevisions(context));

        _router.RegisterAction(EditorReviewCommandIds.Compare.CompareDocuments, (_, payload) => CompareDocuments(payload), (context, _) => HasParagraphs(context), isUndoable: false);
        _router.RegisterAction(EditorReviewCommandIds.Compare.Combine, (_, payload) => CombineDocuments(payload), (context, _) => HasParagraphs(context), isUndoable: false);

        _router.RegisterAction(EditorReviewCommandIds.Protect.RestrictEditing, (_, payload) => RestrictEditing(payload), (context, _) => HasParagraphs(context), isUndoable: false);
    }

    private bool HasParagraphs(RibbonContextSnapshot? context)
    {
        if (context.HasValue && context.Value.Selection.Kind == EditorSelectionKind.FloatingObject)
        {
            return false;
        }

        return _session.Document.ParagraphCount > 0;
    }

    private bool HasComments(RibbonContextSnapshot? context)
    {
        if (!HasParagraphs(context))
        {
            return false;
        }

        return _session.Document.Comments.Count > 0 || HasCommentMarkers();
    }

    private bool HasRevisions(RibbonContextSnapshot? context)
    {
        if (!HasParagraphs(context))
        {
            return false;
        }

        return HasRevisionMarkers();
    }

    private void ToggleTrackChanges(object? payload)
    {
        var enabled = payload is bool value ? value : !_session.Document.TrackChangesEnabled;
        _session.Document.TrackChangesEnabled = enabled;
    }

    private bool CanToggleReviewPane(RibbonContextSnapshot? context)
    {
        return TryGetReviewPaneService(out _);
    }

    private void ToggleReviewingPane()
    {
        if (TryGetReviewPaneService(out var service))
        {
            service.ToggleReviewingPane();
        }
    }

    private void SetMarkupMode(object? payload)
    {
        if (!TryGetReviewPaneService(out var service))
        {
            return;
        }

        if (payload is ReviewMarkupMode mode)
        {
            service.MarkupMode = mode;
            return;
        }

        if (payload is string label && TryParseMarkupMode(label, out mode))
        {
            service.MarkupMode = mode;
        }
    }

    private bool TryGetReviewPaneService(out IReviewPaneService service)
    {
        return _services.TryGet(out service);
    }

    private bool TryGetProofingService(out IProofingService service)
    {
        return _services.TryGet(out service);
    }

    private static bool TryParseMarkupMode(string label, out ReviewMarkupMode mode)
    {
        mode = ReviewMarkupMode.All;
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        if (string.Equals(label, "All", StringComparison.OrdinalIgnoreCase))
        {
            mode = ReviewMarkupMode.All;
            return true;
        }

        if (string.Equals(label, "Simple", StringComparison.OrdinalIgnoreCase))
        {
            mode = ReviewMarkupMode.Simple;
            return true;
        }

        if (string.Equals(label, "None", StringComparison.OrdinalIgnoreCase))
        {
            mode = ReviewMarkupMode.None;
            return true;
        }

        if (string.Equals(label, "Balloons", StringComparison.OrdinalIgnoreCase))
        {
            mode = ReviewMarkupMode.Balloons;
            return true;
        }

        return false;
    }

    private void CompareDocuments(object? payload)
    {
        if (payload is DocumentComparisonRequest request)
        {
            LastComparisonResult = _comparisonService.Compare(request.Source, request.Target, request.Options);
            return;
        }

        if (payload is Document target)
        {
            LastComparisonResult = _comparisonService.Compare(_session.Document, target);
            return;
        }

        if (_services.TryGet<IReviewComparisonDialogService>(out var comparisonDialog))
        {
            _ = comparisonDialog.CompareDocumentsAsync(_session.Document);
            return;
        }

        ShowNotImplemented("Compare Documents", "Provide a DocumentComparisonRequest payload to compare two documents.");
    }

    private void CombineDocuments(object? payload)
    {
        if (payload is DocumentMergeRequest mergeRequest)
        {
            LastMergeResult = _mergeService.Merge(mergeRequest);
            return;
        }

        if (_services.TryGet<IReviewComparisonDialogService>(out var comparisonDialog))
        {
            _ = comparisonDialog.CombineDocumentsAsync(_session.Document);
            return;
        }

        ShowNotImplemented("Combine Documents", "Provide a DocumentMergeRequest payload to combine documents.");
    }

    private void RestrictEditing(object? payload)
    {
        if (payload is RestrictEditingRequest request)
        {
            ApplyRestrictEditing(request);
            return;
        }

        if (_services.TryGet<IRestrictEditingDialogService>(out var dialog))
        {
            _ = ApplyRestrictEditingDialogAsync(dialog);
            return;
        }

        ShowNotImplemented("Restrict Editing", "Provide a RestrictEditingRequest payload to restrict editing.");
    }

    private async ValueTask ApplyRestrictEditingDialogAsync(IRestrictEditingDialogService dialog)
    {
        var request = await dialog.RequestRestrictEditingAsync(_session.Document);
        if (request is not null)
        {
            ApplyRestrictEditing(request);
        }
    }

    private void ApplyRestrictEditing(RestrictEditingRequest request)
    {
        var gate = _services.TryGet<EditAuthorizationGate>(out var authorizationGate) ? authorizationGate : null;
        var authorization = gate?.AuthorizeExplicit(new EditAuthorizationRequest(
            _session.Document,
            EditOperationKind.ProtectionChange,
            gate?.PrincipalProvider?.CurrentPrincipal,
            password: request.Password)) ?? EditAuthorizationResult.Allow;
        if (!authorization.Allowed)
        {
            LastProtectionDenial = authorization.Reason;
            ShowNotImplemented("限制编辑", authorization.Reason);
            return;
        }

        if (request.Mode != EditProtectionMode.None
            && !string.IsNullOrEmpty(request.Password)
            && !_services.TryGet<IEditProtectionCredentialService>(out _))
        {
            const string unsupported = "当前宿主未提供密码凭据服务，无法设置保护密码。";
            LastProtectionDenial = unsupported;
            ShowNotImplemented("限制编辑", unsupported);
            return;
        }

        LastProtectionDenial = string.Empty;
        var protection = _session.Document.Protection;
        if (request.Mode == EditProtectionMode.None)
        {
            protection.EditMode = null;
            protection.Enforcement = null;
            protection.Formatting = null;
            protection.CryptProviderType = null;
            protection.CryptAlgorithmClass = null;
            protection.CryptAlgorithmType = null;
            protection.CryptAlgorithmSid = null;
            protection.CryptSpinCount = null;
            protection.Hash = null;
            protection.Salt = null;
        }
        else
        {
            protection.EditMode = EditProtectionModeMapper.ToOpenXmlValue(request.Mode);
            protection.Enforcement = request.Enforce;
            protection.Formatting = false;
            if (!string.IsNullOrEmpty(request.Password)
                && _services.TryGet<IEditProtectionCredentialService>(out var credentialService))
            {
                credentialService.ApplyPassword(request.Password, protection);
            }

            if (request.Mode == EditProtectionMode.TrackedChanges && request.Enforce)
            {
                _session.Document.TrackChangesEnabled = true;
            }
        }

        if (request.ReplaceEditableRanges)
        {
            _session.Document.EditableRanges.Clear();
        }

        if (request.EditableRanges is not null)
        {
            foreach (var range in request.EditableRanges)
            {
                _session.Document.EditableRanges[range.Id] = range.Clone();
            }
        }

        if (_services.TryGet<IEditorDocumentState>(out var state))
        {
            state.MarkDirty();
        }
    }

    private void ShowNotImplemented(string title, string message)
    {
        if (!TryGetDialogService(out var dialog))
        {
            return;
        }

        _ = dialog.ShowMessageAsync(title, message);
    }


    private AccessibilityRuleService ResolveAccessibilityService()
    {
        return _services.TryGet<AccessibilityRuleService>(out var service) ? service : new AccessibilityRuleService();
    }

    private DocumentTranslationService ResolveTranslationService()
    {
        return _services.TryGet<DocumentTranslationService>(out var service) ? service : new DocumentTranslationService();
    }

    private void ReadAloud()
    {
        if (!_services.TryGet<ISpeechService>(out var speech) || !speech.IsAvailable)
        {
            LastSpeechMessage = "当前宿主未提供可用的语音朗读引擎，无法朗读。";
            ShowNotImplemented("朗读", LastSpeechMessage);
            return;
        }

        if (!_services.TryGet<SpeechPlaybackController>(out var controller))
        {
            controller = new SpeechPlaybackController(_session);
        }

        var range = _session.Selection.Normalize();
        if (range.IsEmpty)
        {
            LastSpeechMessage = "请先选择要朗读的文本。";
            ShowNotImplemented("朗读", LastSpeechMessage);
            return;
        }

        var text = ExtractDocumentText(range);
        if (string.IsNullOrWhiteSpace(text))
        {
            LastSpeechMessage = "所选范围没有可朗读的文本。";
            ShowNotImplemented("朗读", LastSpeechMessage);
            return;
        }

        var language = _session.Document.DefaultTextStyle.Language;
        _ = StartSpeechAsync(controller, speech, text, language, range);
    }

    private async Task StartSpeechAsync(
        SpeechPlaybackController controller,
        ISpeechService speech,
        string text,
        string? language,
        TextRange range)
    {
        var result = await controller.StartAsync(speech, text, language, range);
        LastSpeechMessage = result.ErrorMessage;
        if (!result.Succeeded)
        {
            ShowNotImplemented("朗读", result.ErrorMessage ?? "无法开始朗读。");
        }
    }

    private async Task PauseSpeechAsync()
    {
        if (!_services.TryGet<SpeechPlaybackController>(out var controller))
        {
            return;
        }

        var result = await controller.PauseAsync();
        if (!result.Succeeded)
        {
            LastSpeechMessage = result.ErrorMessage;
        }
    }

    private async Task ResumeSpeechAsync()
    {
        if (!_services.TryGet<SpeechPlaybackController>(out var controller))
        {
            return;
        }

        var result = await controller.ResumeAsync();
        if (!result.Succeeded)
        {
            LastSpeechMessage = result.ErrorMessage;
        }
    }

    private async Task StopSpeechAsync()
    {
        if (!_services.TryGet<SpeechPlaybackController>(out var controller))
        {
            return;
        }

        var result = await controller.StopAsync();
        if (!result.Succeeded)
        {
            LastSpeechMessage = result.ErrorMessage;
        }
    }

    private string ExtractDocumentText(TextRange range)
    {
        var normalized = range.Normalize();
        var builder = new StringBuilder();
        for (var paragraphIndex = normalized.Start.ParagraphIndex; paragraphIndex <= normalized.End.ParagraphIndex; paragraphIndex++)
        {
            var paragraph = _session.Document.GetParagraph(paragraphIndex);
            var paragraphText = DocumentEditHelpers.GetParagraphText(paragraph);
            if (paragraphIndex > normalized.Start.ParagraphIndex)
            {
                builder.Append('\n');
            }

            var from = paragraphIndex == normalized.Start.ParagraphIndex
                ? Math.Clamp(normalized.Start.Offset, 0, paragraphText.Length)
                : 0;
            var to = paragraphIndex == normalized.End.ParagraphIndex
                ? Math.Clamp(normalized.End.Offset, 0, paragraphText.Length)
                : paragraphText.Length;
            if (to > from)
            {
                builder.Append(paragraphText, from, to - from);
            }
        }

        return builder.ToString();
    }

    private void CheckAccessibility()
    {
        var report = ResolveAccessibilityService().Analyze(_session.Document);
        LastAccessibilityReport = report;
        if (!TryGetDialogService(out var dialog))
        {
            return;
        }

        if (!report.HasIssues)
        {
            _ = dialog.ShowMessageAsync(
                "无障碍检查",
                "未发现缺失替代文本、标题跳级或表头语义问题（仅为规则检查，不代表无障碍合规认证）。");
            return;
        }

        var lines = report.Issues.Take(10).Select(issue => "• " + issue.Message);
        var summary = $"发现 {report.Issues.Count} 个无障碍规则问题（仅为规则检查，不代表无障碍合规认证）：\n"
                      + string.Join("\n", lines);
        _ = dialog.ShowMessageAsync("无障碍检查", summary);
    }

    private void NavigateAccessibilityIssue(object? payload)
    {
        if (payload is not AccessibilityIssue issue)
        {
            LastAccessibilityFixResult = new AccessibilityFixResult(false, "提供 AccessibilityIssue 载荷以定位无障碍问题。");
            ShowNotImplemented("无障碍检查", LastAccessibilityFixResult.Message);
            return;
        }

        if (ResolveAccessibilityService().TryGetNavigationRange(_session.Document, issue, out var range))
        {
            _session.SetSelection(range);
            return;
        }

        LastAccessibilityFixResult = new AccessibilityFixResult(false, "无法定位该问题：目标段落可能已被删除。");
        ShowNotImplemented("无障碍检查", LastAccessibilityFixResult.Message);
    }

    private void ApplyAccessibilityFix(object? payload)
    {
        AccessibilityIssue? issue = payload switch
        {
            AccessibilityFixRequest request => request.Issue,
            AccessibilityIssue direct => direct,
            _ => null
        };
        if (issue is null)
        {
            LastAccessibilityFixResult = new AccessibilityFixResult(false, "提供 AccessibilityIssue 或 AccessibilityFixRequest 载荷以修复问题。");
            ShowNotImplemented("无障碍检查", LastAccessibilityFixResult.Message);
            return;
        }

        var alternativeText = payload is AccessibilityFixRequest requestPayload ? requestPayload.AlternativeText : null;
        var result = ResolveAccessibilityService().ApplyFix(_session.Document, issue, alternativeText);
        LastAccessibilityFixResult = result;
        if (!result.Succeeded)
        {
            ShowNotImplemented("无障碍检查", result.Message);
            return;
        }

        _session.RefreshLayout();
    }

    private void Translate(object? payload)
    {
        if (!_services.TryGet<ITranslationService>(out var translation))
        {
            LastSpeechMessage = "当前宿主未配置翻译服务，无法翻译。";
            ShowNotImplemented("翻译", LastSpeechMessage);
            return;
        }

        var translationService = ResolveTranslationService();
        if (payload is EditorTranslationRequest request)
        {
            _ = CreateTranslationPreviewAsync(translationService, translation, request.TargetLanguage, request.SourceLanguage);
            return;
        }

        if (!TryGetDialogService(out var dialog))
        {
            ShowNotImplemented("翻译", "提供 EditorTranslationRequest 载荷或宿主对话框服务以翻译文本。");
            return;
        }

        _ = TranslateInteractiveAsync(translationService, translation, dialog);
    }

    private async Task CreateTranslationPreviewAsync(
        DocumentTranslationService service,
        ITranslationService translation,
        string targetLanguage,
        string? sourceLanguage)
    {
        var state = _services.TryGet<IEditorDocumentState>(out var documentState) ? documentState : null;
        var result = await service.CreatePreviewAsync(_session, translation, targetLanguage, sourceLanguage, state);
        LastTranslationPreview = result.Preview;
        if (!result.Succeeded || result.Preview is null)
        {
            if (TryGetDialogService(out var dialog))
            {
                await dialog.ShowMessageAsync("翻译", result.ErrorMessage ?? "翻译失败，文档内容未修改。");
            }
        }
    }

    private async Task TranslateInteractiveAsync(
        DocumentTranslationService service,
        ITranslationService translation,
        IEditorDialogService dialog)
    {
        var target = await dialog.PromptAsync("翻译", "目标语言代码（例如 en-US）：", "en-US");
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        var state = _services.TryGet<IEditorDocumentState>(out var documentState) ? documentState : null;
        var result = await service.CreatePreviewAsync(_session, translation, target, sourceLanguage: null, state);
        if (!result.Succeeded || result.Preview is null)
        {
            await dialog.ShowMessageAsync("翻译", result.ErrorMessage ?? "翻译失败，文档内容未修改。");
            return;
        }

        LastTranslationPreview = result.Preview;
        var confirmed = await dialog.ConfirmAsync(
            "翻译预览",
            $"目标语言：{result.Preview.TargetLanguage}\n\n源文本：\n{result.Preview.SourceText}\n\n译文：\n{result.Preview.TranslatedText}\n\n是否用译文替换选中的文本？");
        if (!confirmed)
        {
            return;
        }

        var applied = await _router.ExecuteAsync(EditorReviewCommandIds.Language.ApplyTranslation, result.Preview);
        if (!applied)
        {
            await dialog.ShowMessageAsync("翻译", "文档内容已发生变化，翻译预览已过期，未覆盖新输入。");
        }
    }

    private bool CanApplyTranslation(object? payload)
    {
        if (payload is not TranslationPreview preview)
        {
            return false;
        }

        if (!_services.TryGet<IEditorDocumentState>(out var documentState))
        {
            return true;
        }

        return preview.DocumentStateId == documentState.ContentStateId
               && preview.DocumentVersion == documentState.Revision;
    }

    private void ApplyTranslation(object? payload)
    {
        if (payload is not TranslationPreview preview)
        {
            LastTranslationApplyResult = new TranslationApplyResult(
                false,
                TranslationFailure.InvalidRequest,
                "没有可应用的翻译预览。");
            ShowNotImplemented("翻译", LastTranslationApplyResult.ErrorMessage!);
            return;
        }

        var state = _services.TryGet<IEditorDocumentState>(out var documentState) ? documentState : null;
        var result = ResolveTranslationService().ApplyPreview(_session, preview, state);
        LastTranslationApplyResult = result;
        if (!result.Succeeded)
        {
            ShowNotImplemented("翻译", result.ErrorMessage ?? "无法应用翻译预览。");
            return;
        }

        _session.RefreshLayout();
    }

    private void ShowWordCount()
    {
        if (!TryGetDialogService(out var dialog))
        {
            return;
        }

        var totals = new WordCountTotals();
        AccumulateDocument(_session.Document, ref totals);
        var message = BuildWordCountMessage(totals);
        _ = dialog.ShowMessageAsync("Word Count", message);
    }

    private void ShowSpellingGrammar()
    {
        if (_services.TryGet<IProofingToggleService>(out var toggle))
        {
            toggle.SetEnabled(true);
            toggle.SetSpellingEnabled(true);
            toggle.SetGrammarEnabled(true);
        }

        if (_services.TryGet<IProofingDialogService>(out var proofingDialog))
        {
            _ = proofingDialog.ShowSpellingGrammarAsync();
            return;
        }

        if (!TryGetProofingService(out var proofing))
        {
            ShowNotImplemented("Spelling & Grammar", "Spelling and grammar checking is not available yet.");
            return;
        }

        proofing.RefreshAll();
        var total = proofing.GetTotalDiagnostics();
        if (!TryGetDialogService(out var dialog))
        {
            return;
        }

        var message = total == 0
            ? "No spelling issues found."
            : $"Found {total} spelling issue{(total == 1 ? string.Empty : "s")}.";
        _ = dialog.ShowMessageAsync("Spelling & Grammar", message);
    }

    private void ShowThesaurus()
    {
        if (_services.TryGet<IProofingDialogService>(out var proofingDialog))
        {
            _ = proofingDialog.ShowThesaurusAsync();
            return;
        }

        ShowNotImplemented("Thesaurus", "Thesaurus lookup is not available yet.");
    }

    private void ApplySuggestion(object? payload)
    {
        if (payload is not string suggestion || string.IsNullOrWhiteSpace(suggestion))
        {
            return;
        }

        if (!TryGetActiveWord(out _, out var range))
        {
            return;
        }

        _session.SetSelection(range);
        _session.InsertText(suggestion.AsSpan());
    }

    private void IgnoreWord()
    {
        if (!TryGetProofingService(out var proofing))
        {
            return;
        }

        if (!TryGetActiveWord(out var word, out _))
        {
            return;
        }

        proofing.IgnoreWord(word);
    }

    private void AddWordToDictionary()
    {
        if (!TryGetProofingService(out var proofing))
        {
            return;
        }

        if (!TryGetActiveWord(out var word, out _))
        {
            return;
        }

        proofing.AddToUserDictionary(word);
    }

    private bool TryGetActiveWord(out string word, out TextRange range)
    {
        word = string.Empty;
        range = default;

        var selection = _session.Selection;
        if (selection.Start.ParagraphIndex != selection.End.ParagraphIndex)
        {
            return false;
        }

        var paragraphIndex = selection.Start.ParagraphIndex;
        var paragraph = _session.Document.GetParagraph(paragraphIndex);
        var text = DocumentEditHelpers.GetParagraphText(paragraph);
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var start = Math.Clamp(selection.Start.Offset, 0, text.Length);
        var end = Math.Clamp(selection.End.Offset, 0, text.Length);
        if (end > start)
        {
            var selectionSpan = text.AsSpan(start, end - start);
            var trimmedStartOffset = 0;
            while (trimmedStartOffset < selectionSpan.Length && char.IsWhiteSpace(selectionSpan[trimmedStartOffset]))
            {
                trimmedStartOffset++;
            }

            var trimmedEndOffset = selectionSpan.Length;
            while (trimmedEndOffset > trimmedStartOffset && char.IsWhiteSpace(selectionSpan[trimmedEndOffset - 1]))
            {
                trimmedEndOffset--;
            }

            if (trimmedEndOffset > trimmedStartOffset)
            {
                var wordStart = start + trimmedStartOffset;
                var wordEnd = start + trimmedEndOffset;
                word = text.Substring(wordStart, wordEnd - wordStart);
                range = new TextRange(new TextPosition(paragraphIndex, wordStart), new TextPosition(paragraphIndex, wordEnd));
                return true;
            }
        }

        var caretOffset = Math.Clamp(_session.Caret.Offset, 0, text.Length - 1);
        if (!ProofingTokenizer.TryGetWordAtOffset(text.AsSpan(), caretOffset, out var span))
        {
            return false;
        }

        word = text.Substring(span.Start, span.Length);
        range = new TextRange(new TextPosition(paragraphIndex, span.Start), new TextPosition(paragraphIndex, span.Start + span.Length));
        return true;
    }

    private void SetLanguage(object? payload)
    {
        var language = payload as string;
        if (string.IsNullOrWhiteSpace(language))
        {
            ShowNotImplemented("Language", "Provide a language code to update the document language.");
            return;
        }

        _session.Document.DefaultTextStyle.Language = language.Trim();
        _session.RefreshLayout();
    }

    private bool TryGetDialogService(out IEditorDialogService dialogService)
    {
        return _services.TryGet(out dialogService);
    }

    private static void AccumulateDocument(Document document, ref WordCountTotals totals)
    {
        AccumulateBlocks(document.Blocks, ref totals);

        foreach (var footnote in document.Footnotes.Values)
        {
            AccumulateBlocks(footnote.Blocks, ref totals);
        }

        foreach (var endnote in document.Endnotes.Values)
        {
            AccumulateBlocks(endnote.Blocks, ref totals);
        }
    }

    private static void AccumulateBlocks(IReadOnlyList<Block> blocks, ref WordCountTotals totals)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    AccumulateParagraph(paragraph, ref totals);
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            foreach (var paragraph in cell.Paragraphs)
                            {
                                AccumulateParagraph(paragraph, ref totals);
                            }
                        }
                    }

                    break;
            }
        }
    }

    private static void AccumulateParagraph(ParagraphBlock paragraph, ref WordCountTotals totals)
    {
        DocumentEditHelpers.EnsureParagraphInlines(paragraph);
        var text = DocumentEditHelpers.GetParagraphText(paragraph);
        AddText(text, ref totals);
        totals.Paragraphs++;

        foreach (var inline in paragraph.Inlines)
        {
            if (inline is ShapeInline shape && shape.TextBox is { } textBox)
            {
                AccumulateBlocks(textBox.Blocks, ref totals);
            }
        }

        foreach (var floating in paragraph.FloatingObjects)
        {
            if (floating.Content is ShapeInline shape && shape.TextBox is { } textBox)
            {
                AccumulateBlocks(textBox.Blocks, ref totals);
            }
        }
    }

    private static void AddText(string text, ref WordCountTotals totals)
    {
        totals.Characters += text.Length;
        totals.Words += CountWords(text.AsSpan());

        foreach (var ch in text)
        {
            if (!char.IsWhiteSpace(ch))
            {
                totals.CharactersNoSpaces++;
            }
        }
    }

    private static int CountWords(ReadOnlySpan<char> text)
    {
        var count = 0;
        var inWord = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]))
            {
                if (!inWord)
                {
                    count++;
                    inWord = true;
                }
            }
            else
            {
                inWord = false;
            }
        }

        return count;
    }

    private static string BuildWordCountMessage(WordCountTotals totals)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"Words: {totals.Words}");
        builder.AppendLine($"Characters (with spaces): {totals.Characters}");
        builder.AppendLine($"Characters (no spaces): {totals.CharactersNoSpaces}");
        builder.AppendLine($"Paragraphs: {totals.Paragraphs}");
        return builder.ToString().TrimEnd();
    }

    private struct WordCountTotals
    {
        public int Words;
        public int Characters;
        public int CharactersNoSpaces;
        public int Paragraphs;
    }

    private void InsertComment(object? payload)
    {
        // 保留旧调用的默认文字，同时允许界面传入真实批注。
        var request = payload is EditorCommentInsertRequest supplied ? supplied : new EditorCommentInsertRequest("Comment");
        if (string.IsNullOrWhiteSpace(request.Text)) return;
        var range = ResolveCommentRange();
        var commentId = _commentCounter++;
        var definition = new CommentDefinition(commentId)
        {
            Author = string.IsNullOrWhiteSpace(request.Author) ? Environment.UserName : request.Author,
            Date = DateTime.UtcNow,
            ThreadId = commentId
        };
        definition.Blocks.Add(new ParagraphBlock(request.Text));
        _session.Document.Comments[commentId] = definition;

        InsertCommentMarkers(range, commentId);
        _session.RefreshLayout();
    }

    private void DeleteComment(object? payload)
    {
        if (!TryResolveCommentId(payload, out var commentId))
        {
            return;
        }

        var comments = _session.Document.Comments;
        if (!comments.TryGetValue(commentId, out var comment))
        {
            return;
        }

        var threadId = CommentThreading.ResolveThreadId(comment, comments);
        if (!comment.ParentId.HasValue || commentId == threadId)
        {
            var threadComments = CollectThreadCommentIds(threadId, comments);
            foreach (var id in threadComments)
            {
                comments.Remove(id);
            }

            RemoveCommentMarkers(threadId);
        }
        else
        {
            comments.Remove(commentId);
        }

        _session.RefreshLayout();
    }

    private void ReplyToComment(object? payload)
    {
        if (!TryResolveCommentId(payload, out var commentId))
        {
            return;
        }

        var comments = _session.Document.Comments;
        if (!comments.TryGetValue(commentId, out var comment))
        {
            return;
        }

        var threadId = CommentThreading.ResolveThreadId(comment, comments);
        var replyId = _commentCounter++;
        var definition = new CommentDefinition(replyId)
        {
            Author = Environment.UserName,
            Date = DateTime.UtcNow,
            ParentId = commentId,
            ThreadId = threadId
        };

        definition.Blocks.Add(new ParagraphBlock("Reply"));
        comments[replyId] = definition;

        if (comments.TryGetValue(threadId, out var root) && root.IsResolved)
        {
            root.IsResolved = false;
            root.ResolvedBy = null;
            root.ResolvedDate = null;
        }

        _session.RefreshLayout();
    }

    private void ToggleCommentResolved(object? payload)
    {
        if (!TryResolveCommentId(payload, out var commentId))
        {
            return;
        }

        var comments = _session.Document.Comments;
        if (!comments.TryGetValue(commentId, out var comment))
        {
            return;
        }

        var root = CommentThreading.ResolveRootComment(comment, comments);
        var resolved = !root.IsResolved;
        root.IsResolved = resolved;
        root.ResolvedBy = resolved ? Environment.UserName : null;
        root.ResolvedDate = resolved ? DateTime.UtcNow : null;
        _session.RefreshLayout();
    }

    private void NavigateComment(int direction)
    {
        var anchors = BuildCommentAnchors();
        if (anchors.Count == 0)
        {
            return;
        }

        anchors.Sort(CompareAnchors);
        var caret = _session.Caret;
        var nextIndex = FindAnchorIndex(anchors, caret, direction);
        if (nextIndex < 0)
        {
            return;
        }

        var anchor = anchors[nextIndex];
        _session.SetSelection(new TextRange(anchor.Position, anchor.Position));
    }

    private void ApplyRevision(bool accept)
    {
        if (!TryGetRevisionSpan(out var span))
        {
            return;
        }

        if (span.IsBlock)
        {
            ApplyBlockRevision(span.BlockSpan, accept);
            _session.RefreshLayout();
            return;
        }

        ApplyInlineRevision(span.InlineSpan, accept);
        _session.RefreshLayout();
    }

    private void ApplyAllRevisions(bool accept)
    {
        // 每次只处理一个修订并重新收集跨度，确保嵌套/重叠修订在删除后偏移仍有效。
        while (true)
        {
            var inlineSpans = CollectInlineRevisionSpans();
            if (inlineSpans.Count > 0)
            {
                ApplyInlineRevision(SelectRightmostInlineSpan(inlineSpans), accept);
                continue;
            }

            var blockSpans = CollectBlockRevisionSpans();
            if (blockSpans.Count == 0)
            {
                break;
            }

            ApplyBlockRevision(SelectRightmostBlockSpan(blockSpans), accept);
        }

        _session.RefreshLayout();
    }

    private static InlineRevisionSpan SelectRightmostInlineSpan(List<InlineRevisionSpan> spans)
    {
        var selected = spans[0];
        for (var i = 1; i < spans.Count; i++)
        {
            var candidate = spans[i];
            if (candidate.ParagraphIndex > selected.ParagraphIndex
                || (candidate.ParagraphIndex == selected.ParagraphIndex && candidate.StartOffset > selected.StartOffset)
                || (candidate.ParagraphIndex == selected.ParagraphIndex
                    && candidate.StartOffset == selected.StartOffset
                    && candidate.EndOffset < selected.EndOffset))
            {
                selected = candidate;
            }
        }

        return selected;
    }

    private static BlockRevisionSpan SelectRightmostBlockSpan(List<BlockRevisionSpan> spans)
    {
        var selected = spans[0];
        for (var i = 1; i < spans.Count; i++)
        {
            var candidate = spans[i];
            if (candidate.StartBlockIndex > selected.StartBlockIndex
                || (candidate.StartBlockIndex == selected.StartBlockIndex
                    && candidate.EndBlockIndex < selected.EndBlockIndex))
            {
                selected = candidate;
            }
        }

        return selected;
    }

    private void NavigateRevision(int direction)
    {
        var anchors = BuildRevisionAnchors();
        if (anchors.Count == 0)
        {
            return;
        }

        anchors.Sort(CompareAnchors);
        var caret = _session.Caret;
        var nextIndex = FindAnchorIndex(anchors, caret, direction);
        if (nextIndex < 0)
        {
            return;
        }

        var anchor = anchors[nextIndex];
        _session.SetSelection(new TextRange(anchor.Position, anchor.Position));
    }

    private TextRange ResolveCommentRange()
    {
        var selection = _session.Selection.Normalize();
        return selection.IsEmpty
            ? new TextRange(_session.Caret, _session.Caret)
            : selection;
    }

    private void InsertCommentMarkers(TextRange range, int commentId)
    {
        var normalized = range.Normalize();
        var endPosition = normalized.End;
        var startPosition = normalized.Start;

        InsertInlinesAtPosition(endPosition, new Inline[]
        {
            new CommentRangeEndInline(commentId),
            new CommentReferenceInline(commentId)
        });

        InsertInlinesAtPosition(startPosition, new Inline[]
        {
            new CommentRangeStartInline(commentId)
        });
    }

    private void InsertInlinesAtPosition(TextPosition position, IReadOnlyList<Inline> inlines)
    {
        _session.SetSelection(new TextRange(position, position));
        _session.InsertInlines(inlines);
    }

    private bool TryResolveCommentId(object? payload, out int commentId)
    {
        if (payload is int id)
        {
            commentId = id;
            return true;
        }

        return TryResolveCommentId(out commentId);
    }

    private bool TryResolveCommentId(out int commentId)
    {
        commentId = 0;
        var caret = _session.Caret;
        if (TryGetCommentIdAtPosition(caret, out commentId))
        {
            return true;
        }

        var selection = _session.Selection.Normalize();
        if (!selection.IsEmpty && TryGetCommentIdAtPosition(selection.Start, out commentId))
        {
            return true;
        }

        return false;
    }

    private bool TryGetCommentIdAtPosition(TextPosition position, out int commentId)
    {
        commentId = 0;
        if (_session.Layout.CommentHighlightsByParagraph.TryGetValue(position.ParagraphIndex, out var spans))
        {
            foreach (var span in spans)
            {
                if (position.Offset >= span.StartOffset && position.Offset <= span.EndOffset)
                {
                    commentId = span.Id;
                    return true;
                }
            }
        }

        if (TryGetInlineAtPosition(position, out var inline) && inline is CommentReferenceInline comment)
        {
            commentId = comment.Id;
            return true;
        }

        return false;
    }

    private void RemoveCommentMarkers(int commentId)
    {
        foreach (var (paragraph, _) in EnumerateParagraphs())
        {
            if (paragraph.Inlines.Count == 0)
            {
                continue;
            }

            var removed = false;
            for (var i = paragraph.Inlines.Count - 1; i >= 0; i--)
            {
                var inline = paragraph.Inlines[i];
                if (inline is CommentRangeStartInline start && start.Id == commentId)
                {
                    paragraph.Inlines.RemoveAt(i);
                    removed = true;
                }
                else if (inline is CommentRangeEndInline end && end.Id == commentId)
                {
                    paragraph.Inlines.RemoveAt(i);
                    removed = true;
                }
                else if (inline is CommentReferenceInline reference && reference.Id == commentId)
                {
                    paragraph.Inlines.RemoveAt(i);
                    removed = true;
                }
            }

            if (removed)
            {
                NormalizeParagraphInlines(paragraph);
            }
        }
    }

    private static List<int> CollectThreadCommentIds(int threadId, IReadOnlyDictionary<int, CommentDefinition> comments)
    {
        var ids = new List<int>();
        foreach (var pair in comments)
        {
            if (CommentThreading.ResolveThreadId(pair.Value, comments) == threadId)
            {
                ids.Add(pair.Key);
            }
        }

        return ids;
    }

    private bool HasCommentMarkers()
    {
        foreach (var (paragraph, _) in EnumerateParagraphs())
        {
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is CommentRangeStartInline or CommentRangeEndInline or CommentReferenceInline)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool HasRevisionMarkers()
    {
        foreach (var block in _session.Document.Blocks)
        {
            if (block is RevisionStartBlock or RevisionEndBlock)
            {
                return true;
            }
        }

        foreach (var (paragraph, _) in EnumerateParagraphs())
        {
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is RevisionStartInline or RevisionEndInline)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private List<CommentAnchor> BuildCommentAnchors()
    {
        var anchors = new List<CommentAnchor>();
        foreach (var (paragraph, paragraphIndex) in EnumerateParagraphs())
        {
            var position = 0;
            foreach (var inline in paragraph.Inlines)
            {
                switch (inline)
                {
                    case CommentRangeStartInline start:
                        anchors.Add(new CommentAnchor(start.Id, new TextPosition(paragraphIndex, position)));
                        break;
                    case CommentReferenceInline reference:
                        anchors.Add(new CommentAnchor(reference.Id, new TextPosition(paragraphIndex, position)));
                        break;
                }

                position += DocumentEditHelpers.GetInlineLength(inline);
            }
        }

        return anchors;
    }

    private List<CommentAnchor> BuildRevisionAnchors()
    {
        var anchors = new List<CommentAnchor>();
        foreach (var span in CollectInlineRevisionSpans())
        {
            anchors.Add(new CommentAnchor(span.RevisionId, new TextPosition(span.ParagraphIndex, span.StartOffset)));
        }

        foreach (var span in CollectBlockRevisionSpans())
        {
            anchors.Add(new CommentAnchor(span.RevisionId, new TextPosition(span.StartParagraphIndex, 0)));
        }

        return anchors;
    }

    private bool TryGetRevisionSpan(out RevisionSpan span)
    {
        span = default;
        var caret = _session.Caret;
        var inlineSpans = CollectInlineRevisionSpans();
        InlineRevisionSpan? bestInline = null;
        var bestLength = int.MaxValue;
        foreach (var candidate in inlineSpans)
        {
            if (candidate.ParagraphIndex != caret.ParagraphIndex
                || caret.Offset < candidate.StartOffset
                || caret.Offset > candidate.EndOffset)
            {
                continue;
            }

            // 嵌套修订取最内层，避免接受/拒绝外层时误删内层内容。
            var length = candidate.EndOffset - candidate.StartOffset;
            if (length < bestLength)
            {
                bestLength = length;
                bestInline = candidate;
            }
        }

        if (bestInline.HasValue)
        {
            span = RevisionSpan.FromInline(bestInline.Value);
            return true;
        }

        BlockRevisionSpan? bestBlock = null;
        var bestParagraphSpan = int.MaxValue;
        foreach (var candidate in CollectBlockRevisionSpans())
        {
            if (caret.ParagraphIndex < candidate.StartParagraphIndex
                || caret.ParagraphIndex > candidate.EndParagraphIndex)
            {
                continue;
            }

            var paragraphSpan = candidate.EndParagraphIndex - candidate.StartParagraphIndex;
            if (paragraphSpan < bestParagraphSpan)
            {
                bestParagraphSpan = paragraphSpan;
                bestBlock = candidate;
            }
        }

        if (bestBlock.HasValue)
        {
            span = RevisionSpan.FromBlock(bestBlock.Value);
            return true;
        }

        var anchors = BuildRevisionAnchors();
        if (anchors.Count == 0)
        {
            return false;
        }

        anchors.Sort(CompareAnchors);
        var nextIndex = FindAnchorIndex(anchors, caret, 1);
        if (nextIndex < 0)
        {
            return false;
        }

        var anchor = anchors[nextIndex];
        foreach (var candidate in inlineSpans)
        {
            if (candidate.RevisionId == anchor.Id && candidate.ParagraphIndex == anchor.Position.ParagraphIndex)
            {
                span = RevisionSpan.FromInline(candidate);
                return true;
            }
        }

        foreach (var candidate in CollectBlockRevisionSpans())
        {
            if (candidate.RevisionId == anchor.Id)
            {
                span = RevisionSpan.FromBlock(candidate);
                return true;
            }
        }

        return false;
    }

    private void ApplyInlineRevision(InlineRevisionSpan span, bool accept)
    {
        if (_session.Document.ParagraphCount <= 0)
        {
            return;
        }

        var paragraph = _session.Document.GetParagraph(span.ParagraphIndex);
        if (span.Kind == RevisionKind.FormatChange)
        {
            // 格式修订接受时保留当前格式；拒绝时恢复记录的原格式。
            if (!accept)
            {
                RestoreFormatSnapshots(paragraph, span);
            }

            RemoveInlineRevisionMarkers(paragraph, span.Kind, span.RevisionId);
            return;
        }

        var removeContent = ShouldRemoveContent(span.Kind, accept);
        if (removeContent)
        {
            DeleteRangeInParagraph(paragraph, span.StartOffset, span.EndOffset);
        }

        RemoveInlineRevisionMarkers(paragraph, span.Kind, span.RevisionId);
    }

    private void RestoreFormatSnapshots(ParagraphBlock paragraph, InlineRevisionSpan span)
    {
        var revision = FindRevision(span.Kind, span.RevisionId);
        if (revision is null || revision.FormatSnapshots.Count == 0)
        {
            return;
        }

        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(inline);
            var inlineStart = position;
            var inlineEnd = position + length;
            position = inlineEnd;
            if (inline is not RunInline run)
            {
                continue;
            }

            foreach (var snapshot in revision.FormatSnapshots)
            {
                var snapshotEnd = snapshot.StartOffset + snapshot.Length;
                if (inlineEnd <= snapshot.StartOffset || inlineStart >= snapshotEnd)
                {
                    continue;
                }

                run.Style = snapshot.Style?.Clone();
                run.StyleId = snapshot.StyleId;
                break;
            }
        }
    }

    private RevisionInfo? FindRevision(RevisionKind kind, int? id)
    {
        foreach (var revision in _session.Document.Revisions.Timeline)
        {
            if (revision.Kind == kind && revision.Id == id)
            {
                return revision;
            }
        }

        return null;
    }

    private void ApplyBlockRevision(BlockRevisionSpan span, bool accept)
    {
        var blocks = _session.Document.Blocks;
        if (span.Kind == RevisionKind.ParagraphChange)
        {
            if (!accept)
            {
                RestoreParagraphSnapshots(span);
            }

            RemoveBlockRevisionMarkers(blocks, span.StartBlockIndex, span.EndBlockIndex, span.Kind, span.RevisionId);
            return;
        }

        if (span.Kind == RevisionKind.SectionChange)
        {
            if (!accept)
            {
                RestoreSectionSnapshots(span);
            }

            RemoveBlockRevisionMarkers(blocks, span.StartBlockIndex, span.EndBlockIndex, span.Kind, span.RevisionId);
            return;
        }

        var removeBlocks = ShouldRemoveContent(span.Kind, accept);
        var affectedCommentIds = new HashSet<int>();
        var sectionIndices = new List<int>();
        for (var i = span.StartBlockIndex; i <= span.EndBlockIndex && i < blocks.Count; i++)
        {
            CollectCommentMarkerIds(blocks[i], affectedCommentIds);
            if (blocks[i] is SectionBreakBlock sectionBreak && sectionBreak.SectionIndex.HasValue)
            {
                sectionIndices.Add(sectionBreak.SectionIndex.Value);
            }
        }

        for (var i = span.EndBlockIndex; i >= span.StartBlockIndex; i--)
        {
            var block = blocks[i];
            if (removeBlocks)
            {
                blocks.RemoveAt(i);
                continue;
            }

            if (block is RevisionStartBlock or RevisionEndBlock)
            {
                blocks.RemoveAt(i);
            }
        }

        if (removeBlocks)
        {
            // 被删除块中的批注随内容消失，清理已无正文标记的线程。
            DocumentEditHelpers.RemoveOrphanCommentThreads(_session.Document, affectedCommentIds);
            if (sectionIndices.Count > 0)
            {
                RemoveSectionsAndRenumber(sectionIndices);
            }
        }
    }

    private static void RemoveBlockRevisionMarkers(
        List<Block> blocks,
        int startIndex,
        int endIndex,
        RevisionKind kind,
        int? id)
    {
        for (var i = Math.Min(endIndex, blocks.Count - 1); i >= Math.Max(0, startIndex); i--)
        {
            var block = blocks[i];
            if (block is RevisionStartBlock start && RevisionMatches(start.Revision, kind, id))
            {
                blocks.RemoveAt(i);
            }
            else if (block is RevisionEndBlock end && end.Kind == kind && end.Id == id)
            {
                blocks.RemoveAt(i);
            }
        }
    }

    private void RestoreParagraphSnapshots(BlockRevisionSpan span)
    {
        var revision = span.Revision;
        if (revision.ParagraphSnapshots.Count == 0)
        {
            return;
        }

        var snapshotIndex = 0;
        var blocks = _session.Document.Blocks;
        for (var i = Math.Max(0, span.StartBlockIndex); i <= span.EndBlockIndex && i < blocks.Count; i++)
        {
            if (blocks[i] is not ParagraphBlock paragraph || snapshotIndex >= revision.ParagraphSnapshots.Count)
            {
                continue;
            }

            var snapshot = revision.ParagraphSnapshots[snapshotIndex++];
            paragraph.StyleId = snapshot.StyleId;
            paragraph.ListInfo = snapshot.ListInfo?.Clone();
            if (snapshot.Properties is not null)
            {
                DocumentClone.CopyParagraphProperties(snapshot.Properties, paragraph.Properties);
            }
        }
    }

    private void RestoreSectionSnapshots(BlockRevisionSpan span)
    {
        var revision = span.Revision;
        var blocks = _session.Document.Blocks;
        foreach (var snapshot in revision.SectionSnapshots)
        {
            if (snapshot.Properties is not null
                && snapshot.SectionIndex >= 0
                && snapshot.SectionIndex < _session.Document.Sections.Count)
            {
                DocumentClone.CopySectionProperties(
                    snapshot.Properties,
                    _session.Document.Sections[snapshot.SectionIndex].Properties);
            }

            if (!snapshot.BreakSectionIndex.HasValue)
            {
                continue;
            }

            for (var i = Math.Max(0, span.StartBlockIndex); i <= span.EndBlockIndex && i < blocks.Count; i++)
            {
                if (blocks[i] is not SectionBreakBlock sectionBreak
                    || sectionBreak.SectionIndex != snapshot.BreakSectionIndex)
                {
                    continue;
                }

                if (snapshot.BreakType.HasValue)
                {
                    sectionBreak.BreakType = snapshot.BreakType.Value;
                }

                if (snapshot.BreakProperties is not null)
                {
                    sectionBreak.Properties = snapshot.BreakProperties.Clone();
                }
            }
        }
    }

    private void RemoveSectionsAndRenumber(List<int> sectionIndices)
    {
        var sections = _session.Document.Sections;
        sectionIndices.Sort();
        for (var index = sectionIndices.Count - 1; index >= 0; index--)
        {
            var sectionIndex = sectionIndices[index];
            if (index < sectionIndices.Count - 1 && sectionIndices[index] == sectionIndices[index + 1])
            {
                continue;
            }

            if (sectionIndex <= 0 || sectionIndex >= sections.Count)
            {
                continue;
            }

            sections.RemoveAt(sectionIndex);
            RenumberSectionBreakIndices(_session.Document.Blocks, sectionIndex);
        }

        if (sections.Count == 0)
        {
            sections.Add(new DocumentSection(
                _session.Document.SectionProperties,
                _session.Document.Header,
                _session.Document.Footer,
                _session.Document.FirstHeader,
                _session.Document.FirstFooter,
                _session.Document.EvenHeader,
                _session.Document.EvenFooter));
        }
    }

    private static void RenumberSectionBreakIndices(IReadOnlyList<Block> blocks, int removedIndex)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case SectionBreakBlock sectionBreak
                    when sectionBreak.SectionIndex.HasValue && sectionBreak.SectionIndex.Value > removedIndex:
                    sectionBreak.SectionIndex = sectionBreak.SectionIndex.Value - 1;
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            RenumberSectionBreakIndices(cell.Blocks, removedIndex);
                        }
                    }

                    break;
            }
        }
    }

    private static void CollectCommentMarkerIds(Block block, HashSet<int> ids)
    {
        switch (block)
        {
            case ParagraphBlock paragraph:
                CollectCommentMarkerIds(paragraph.Inlines, ids);
                break;
            case TableBlock table:
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row.Cells)
                    {
                        foreach (var paragraph in cell.Paragraphs)
                        {
                            CollectCommentMarkerIds(paragraph.Inlines, ids);
                        }
                    }
                }

                break;
        }
    }

    private static void CollectCommentMarkerIds(IReadOnlyList<Inline> inlines, HashSet<int> ids)
    {
        foreach (var inline in inlines)
        {
            switch (inline)
            {
                case CommentRangeStartInline start:
                    ids.Add(start.Id);
                    break;
                case CommentRangeEndInline end:
                    ids.Add(end.Id);
                    break;
                case CommentReferenceInline reference:
                    ids.Add(reference.Id);
                    break;
            }
        }
    }

    private static bool ShouldRemoveContent(RevisionKind kind, bool accept)
    {
        if (kind is RevisionKind.FormatChange or RevisionKind.ParagraphChange or RevisionKind.SectionChange)
        {
            return false;
        }

        var isInsert = kind is RevisionKind.Insert or RevisionKind.MoveTo;
        if (accept)
        {
            return !isInsert;
        }

        return isInsert;
    }

    private void RemoveInlineRevisionMarkers(ParagraphBlock paragraph, RevisionKind kind, int? id)
    {
        if (paragraph.Inlines.Count == 0)
        {
            return;
        }

        var removed = false;
        for (var i = paragraph.Inlines.Count - 1; i >= 0; i--)
        {
            var inline = paragraph.Inlines[i];
            if (inline is RevisionStartInline start && RevisionMatches(start.Revision, kind, id))
            {
                paragraph.Inlines.RemoveAt(i);
                removed = true;
            }
            else if (inline is RevisionEndInline end && end.Kind == kind && end.Id == id)
            {
                paragraph.Inlines.RemoveAt(i);
                removed = true;
            }
        }

        if (removed)
        {
            NormalizeParagraphInlines(paragraph);
        }
    }

    private static bool RevisionMatches(RevisionInfo revision, RevisionKind kind, int? id)
    {
        if (revision.Kind != kind)
        {
            return false;
        }

        if (!id.HasValue)
        {
            return revision.Id is null;
        }

        return revision.Id == id;
    }

    private void DeleteRangeInParagraph(ParagraphBlock paragraph, int startOffset, int endOffset)
    {
        var length = DocumentEditHelpers.GetParagraphLength(paragraph);
        var start = Math.Clamp(startOffset, 0, length);
        var end = Math.Clamp(endOffset, 0, length);
        if (end <= start)
        {
            return;
        }

        // 接受删除修订时，命中的批注引用随内容一起移除，避免孤立批注。
        DocumentEditHelpers.RemoveCommentThreadsAffectedByDeletion(
            _session.Document,
            paragraph,
            start,
            end);

        if (paragraph.Inlines.Count == 0)
        {
            // 清理批注引用后可能已无内联，按当前文本长度裁剪。
            var text = paragraph.Text ?? string.Empty;
            var textStart = Math.Clamp(start, 0, text.Length);
            var textEnd = Math.Clamp(end, 0, text.Length);
            if (textEnd > textStart)
            {
                paragraph.Text = text.Remove(textStart, textEnd - textStart);
            }

            return;
        }

        var newInlines = new List<Inline>(paragraph.Inlines.Count);
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var inlineLength = DocumentEditHelpers.GetInlineLength(inline);
            var inlineEnd = position + inlineLength;
            if (inline is BookmarkStartInline or BookmarkEndInline
                or CommentRangeStartInline or CommentRangeEndInline or CommentReferenceInline
                || inlineEnd <= start || position >= end)
            {
                newInlines.Add(inline);
            }
            else if (inline is RunInline run)
            {
                var runLength = run.Text.Length;
                var deleteStart = Math.Clamp(start - position, 0, runLength);
                var deleteEnd = Math.Clamp(end - position, 0, runLength);
                if (deleteStart > 0)
                {
                    newInlines.Add(new RunInline(run.Text.SliceBuffer(0, deleteStart), run.Style) { StyleId = run.StyleId });
                }

                var afterLength = runLength - deleteEnd;
                if (afterLength > 0)
                {
                    newInlines.Add(new RunInline(run.Text.SliceBuffer(deleteEnd, afterLength), run.Style) { StyleId = run.StyleId });
                }
            }

            position = inlineEnd;
        }

        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(newInlines);
        NormalizeParagraphInlines(paragraph);
    }

    private List<InlineRevisionSpan> CollectInlineRevisionSpans()
    {
        var spans = new List<InlineRevisionSpan>();
        foreach (var (paragraph, paragraphIndex) in EnumerateParagraphs())
        {
            if (paragraph.Inlines.Count == 0)
            {
                continue;
            }

            var open = new Dictionary<RevisionKey, int>();
            var position = 0;
            foreach (var inline in paragraph.Inlines)
            {
                switch (inline)
                {
                    case RevisionStartInline start:
                        if (!open.ContainsKey(new RevisionKey(start.Revision.Kind, start.Revision.Id)))
                        {
                            open[new RevisionKey(start.Revision.Kind, start.Revision.Id)] = position;
                        }

                        break;
                    case RevisionEndInline end:
                    {
                        var key = new RevisionKey(end.Kind, end.Id);
                        if (open.TryGetValue(key, out var startOffset))
                        {
                            spans.Add(new InlineRevisionSpan(end.Kind, end.Id, paragraphIndex, startOffset, position));
                            open.Remove(key);
                        }

                        break;
                    }
                }

                position += DocumentEditHelpers.GetInlineLength(inline);
            }
        }

        return spans;
    }

    private List<BlockRevisionSpan> CollectBlockRevisionSpans()
    {
        var spans = new List<BlockRevisionSpan>();
        var open = new Dictionary<RevisionKey, OpenBlockRevision>();
        var paragraphIndex = 0;
        var blocks = _session.Document.Blocks;

        for (var blockIndex = 0; blockIndex < blocks.Count; blockIndex++)
        {
            var block = blocks[blockIndex];
            switch (block)
            {
                case RevisionStartBlock start:
                {
                    var key = new RevisionKey(start.Revision.Kind, start.Revision.Id);
                    if (!open.ContainsKey(key))
                    {
                        open[key] = new OpenBlockRevision(start.Revision, blockIndex, paragraphIndex);
                    }

                    break;
                }
                case RevisionEndBlock end:
                {
                    var key = new RevisionKey(end.Kind, end.Id);
                    if (open.TryGetValue(key, out var openRevision))
                    {
                        spans.Add(new BlockRevisionSpan(openRevision.Revision, openRevision.StartBlockIndex, blockIndex, openRevision.StartParagraphIndex, paragraphIndex));
                        open.Remove(key);
                    }

                    break;
                }
                case ParagraphBlock:
                    paragraphIndex++;
                    break;
                case TableBlock table:
                    paragraphIndex += CountParagraphs(table);
                    break;
            }
        }

        return spans;
    }

    private static int CountParagraphs(TableBlock table)
    {
        var count = 0;
        foreach (var row in table.Rows)
        {
            foreach (var cell in row.Cells)
            {
                count += cell.Paragraphs.Count;
            }
        }

        return count;
    }

    private IEnumerable<(ParagraphBlock Paragraph, int ParagraphIndex)> EnumerateParagraphs()
    {
        var paragraphIndex = 0;
        foreach (var block in _session.Document.Blocks)
        {
            switch (block)
            {
                case ParagraphBlock paragraph:
                    yield return (paragraph, paragraphIndex++);
                    break;
                case TableBlock table:
                    foreach (var row in table.Rows)
                    {
                        foreach (var cell in row.Cells)
                        {
                            foreach (var paragraph in cell.Paragraphs)
                            {
                                yield return (paragraph, paragraphIndex++);
                            }
                        }
                    }

                    break;
            }
        }
    }

    private bool TryGetInlineAtPosition(TextPosition position, out Inline inline)
    {
        inline = null!;
        if (position.ParagraphIndex < 0 || position.ParagraphIndex >= _session.Document.ParagraphCount)
        {
            return false;
        }

        var paragraph = _session.Document.GetParagraph(position.ParagraphIndex);
        if (paragraph.Inlines.Count == 0)
        {
            return false;
        }

        var offset = Math.Clamp(position.Offset, 0, DocumentEditHelpers.GetParagraphLength(paragraph));
        var current = 0;
        foreach (var item in paragraph.Inlines)
        {
            var length = DocumentEditHelpers.GetInlineLength(item);
            var end = current + length;
            if (length == 0 && offset == current)
            {
                inline = item;
                return true;
            }

            if (offset < end)
            {
                inline = item;
                return true;
            }

            current = end;
        }

        return false;
    }

    private static int CompareAnchors(CommentAnchor left, CommentAnchor right)
    {
        var paragraphComparison = left.Position.ParagraphIndex.CompareTo(right.Position.ParagraphIndex);
        if (paragraphComparison != 0)
        {
            return paragraphComparison;
        }

        return left.Position.Offset.CompareTo(right.Position.Offset);
    }

    private static int FindAnchorIndex(List<CommentAnchor> anchors, TextPosition caret, int direction)
    {
        if (anchors.Count == 0)
        {
            return -1;
        }

        if (direction >= 0)
        {
            for (var i = 0; i < anchors.Count; i++)
            {
                var anchor = anchors[i];
                if (ComparePosition(anchor.Position, caret) > 0)
                {
                    return i;
                }
            }

            return 0;
        }

        for (var i = anchors.Count - 1; i >= 0; i--)
        {
            var anchor = anchors[i];
            if (ComparePosition(anchor.Position, caret) < 0)
            {
                return i;
            }
        }

        return anchors.Count - 1;
    }

    private static int ComparePosition(TextPosition left, TextPosition right)
    {
        if (left.ParagraphIndex != right.ParagraphIndex)
        {
            return left.ParagraphIndex.CompareTo(right.ParagraphIndex);
        }

        return left.Offset.CompareTo(right.Offset);
    }

    private static int FindNextCommentId(Document document)
    {
        var nextId = 1;
        foreach (var id in document.Comments.Keys)
        {
            if (id >= nextId)
            {
                nextId = id + 1;
            }
        }

        foreach (var block in document.Blocks)
        {
            if (block is ParagraphBlock paragraphBlock)
            {
                UpdateCommentIdFromInlines(paragraphBlock.Inlines, ref nextId);
            }
            else if (block is TableBlock table)
            {
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row.Cells)
                    {
                        foreach (var paragraph in cell.Paragraphs)
                        {
                            UpdateCommentIdFromInlines(paragraph.Inlines, ref nextId);
                        }
                    }
                }
            }
        }

        return nextId;
    }

    private static void UpdateCommentIdFromInlines(IReadOnlyList<Inline> inlines, ref int nextId)
    {
        foreach (var inline in inlines)
        {
            var id = inline switch
            {
                CommentRangeStartInline start => start.Id,
                CommentRangeEndInline end => end.Id,
                CommentReferenceInline reference => reference.Id,
                _ => 0
            };

            if (id >= nextId)
            {
                nextId = id + 1;
            }
        }
    }

    private static void NormalizeParagraphInlines(ParagraphBlock paragraph)
    {
        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Text = paragraph.Text ?? string.Empty;
            return;
        }

        var normalized = new List<Inline>(paragraph.Inlines.Count);
        RunInline? lastRun = null;

        foreach (var inline in paragraph.Inlines)
        {
            if (inline is RunInline run)
            {
                if (run.Text.Length == 0)
                {
                    continue;
                }

                if (lastRun is not null && AreRunsMergeable(lastRun, run))
                {
                    lastRun.Text.Append(run.Text);
                }
                else
                {
                    normalized.Add(run);
                    lastRun = run;
                }
            }
            else
            {
                normalized.Add(inline);
                lastRun = null;
            }
        }

        paragraph.Inlines.Clear();
        paragraph.Inlines.AddRange(normalized);
        paragraph.Text = DocumentEditHelpers.GetParagraphText(paragraph);
    }

    private static bool AreRunsMergeable(RunInline left, RunInline right)
    {
        if (!string.Equals(left.StyleId, right.StyleId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (left.Style is null && right.Style is null)
        {
            return true;
        }

        if (left.Style is null || right.Style is null)
        {
            return false;
        }

        return left.Style.IsEquivalentTo(right.Style);
    }

    private readonly record struct CommentAnchor(int? Id, TextPosition Position);

    private readonly record struct RevisionKey(RevisionKind Kind, int? Id);

    private readonly record struct InlineRevisionSpan(
        RevisionKind Kind,
        int? RevisionId,
        int ParagraphIndex,
        int StartOffset,
        int EndOffset);

    private readonly record struct OpenBlockRevision(RevisionInfo Revision, int StartBlockIndex, int StartParagraphIndex);

    private readonly record struct BlockRevisionSpan(
        RevisionInfo Revision,
        int StartBlockIndex,
        int EndBlockIndex,
        int StartParagraphIndex,
        int EndParagraphIndex)
    {
        public RevisionKind Kind => Revision.Kind;
        public int? RevisionId => Revision.Id;
    }

    private readonly record struct RevisionSpan(bool IsBlock, InlineRevisionSpan InlineSpan, BlockRevisionSpan BlockSpan)
    {
        public static RevisionSpan FromInline(InlineRevisionSpan span)
            => new RevisionSpan(false, span, default);

        public static RevisionSpan FromBlock(BlockRevisionSpan span)
            => new RevisionSpan(true, default, span);
    }
}
