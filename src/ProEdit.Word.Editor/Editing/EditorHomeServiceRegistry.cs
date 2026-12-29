using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Macros;
using ProEdit.Vba.Runtime;
using ProEdit.Word.Editor.Accessibility;
using ProEdit.Word.Editor.Language;

namespace ProEdit.Word.Editor.Editing;

public static class EditorHomeServiceRegistry
{
    public static EditorCommandRouterAdapter Register(
        EditorServices services,
        EditorCommandDispatcher commands,
        IEditorMutableSession session,
        IFontService? fontService = null,
        IClipboardService? clipboardService = null,
        IEditorViewOptionsService? viewOptionsService = null,
        Func<Document>? documentFactory = null,
        IEditorCommandExecutionObserver? executionObserver = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(session);

        var textNormalizer = new TextContainerNormalizer();
        textNormalizer.EnsureDocumentInlines(session.Document);

        var selectionState = new EditorSelectionStateAdapter(session);
        var formattingState = new EditorFormattingStateAdapter(session);
        var paragraphState = new EditorParagraphServiceAdapter(session);
        var styleService = new EditorStyleServiceAdapter(session);
        var tableStyleService = new EditorTableStyleServiceAdapter(session);
        var tableSelectionProvider = new EditorTableSelectionSnapshotProvider(session);
        fontService ??= new EditorFontServiceAdapter(session);
        clipboardService ??= new EditorClipboardServiceAdapter(session);
        var formatPainter = new EditorFormatPainter(session, new EditorTextFormattingApplier(session, textNormalizer), formattingState);
        var undoRedoService = new EditorCommandHistory(session);
        var principalProvider = services.TryGet<IEditPrincipalProvider>(out var hostPrincipalProvider)
            ? hostPrincipalProvider
            : new EnvironmentEditPrincipalProvider();
        var credentialService = services.TryGet<IEditProtectionCredentialService>(out var hostCredentialService)
            ? hostCredentialService
            : new WordDocumentProtectionCredentialService();
        var authorization = new DocumentEditAuthorization(principalProvider, credentialService);
        var selectionRangeProvider = session is IEditSelectionRangeProvider sessionRangeProvider
            ? sessionRangeProvider
            : new SessionSelectionRangeProvider(session);
        var operationClassifier = new WordEditOperationClassifier();
        var authorizationGate = new EditAuthorizationGate
        {
            Authorization = authorization,
            PrincipalProvider = principalProvider,
            SelectionRangeProvider = selectionRangeProvider,
            OperationNormalizer = static (mutSession, operation) =>
            {
                if (operation == EditOperationKind.TextEdit
                    && mutSession.Document.Protection.IsEnforced
                    && mutSession is IContentControlInteractionSession contentSession
                    && contentSession.TryGetContentControlAtCaret(out _))
                {
                    return EditOperationKind.ContentControlFill;
                }

                return operation;
            }
        };
        commands.Authorization = authorizationGate;
        commands.OperationClassifier = operationClassifier;
        undoRedoService.Authorization = authorizationGate;
        undoRedoService.OperationClassifier = operationClassifier;
        var historySnapshotService = new EditorHistorySnapshotService(session, undoRedoService);
        // 传入文档状态，使查找替换查询可携带并校验 Revision，避免过期结果覆盖当前文档。
        var findReplaceService = new EditorFindReplaceService(session, undoRedoService);
        var selectionTextService = new EditorSelectionTextServiceAdapter(session);
        var vbaHost = new WordVbaHost(session, selectionTextService, documentFactory: documentFactory);
        var vbaRuntime = new VbaRuntime(vbaHost);
        vbaHost.SetRuntime(vbaRuntime);
        var macroEngine = new MacroEngine(session.Document, vbaRuntime: vbaRuntime);
        var formatProfileService = new EditorFormatProfileService();
        var commandRouter = new EditorCommandRouterAdapter(
            commands,
            session,
            macroEngine,
            formatProfileService,
            authorizationGate,
            operationClassifier);
        commands.History = undoRedoService;
        if (executionObserver is not null)
        {
            commands.ExecutionObserver = executionObserver;
        }
        var ribbonSnapshotProvider = new RibbonContextSnapshotBuilder(
            selectionState,
            formattingState,
            paragraphState,
            styleService,
            fontService,
            clipboardService,
            undoRedoService,
            findReplaceService,
            session);

        var spellRegistry = SpellDictionaryRegistry.CreateDefault();
        var languageDetector = new ScriptLanguageDetector("en-US");
        var proofingOptionsStore = new ProofingOptionsStore();
        var proofingOptions = proofingOptionsStore.Load();
        var engineRegistry = new ProofingEngineRegistry(spellRegistry, new EditorServicesAdapter(services));
        engineRegistry.RegisterBuiltIn(new HunspellSpellEngineFactory());
        engineRegistry.RegisterBuiltIn(new LanguageToolEngineFactory());
        var profileManager = new ProofingProfileManager(engineRegistry, spellRegistry, proofingOptions);
        var proofingService = new EditorProofingService(session, profileManager, session as IEditorLayoutRefreshService, languageDetector);
        var autoCorrectService = AutoCorrectService.CreateDefault();

        services.Register<ISelectionState>(selectionState);
        services.Register<IFormattingState>(formattingState);
        services.Register<IParagraphService>(paragraphState);
        services.Register<IStyleService>(styleService);
        services.Register<IStyleManagerService>(styleService);
        services.Register<ITableStyleService>(tableStyleService);
        services.Register<ITableSelectionSnapshotProvider>(tableSelectionProvider);
        services.Register<IFontService>(fontService);
        services.Register<IClipboardService>(clipboardService);
        services.Register<IFormatPainterService>(formatPainter);
        services.Register<ITextContainerNormalizer>(textNormalizer);
        services.Register<IEditorHistorySnapshotService>(historySnapshotService);
        services.Register<IUndoRedoService>(undoRedoService);
        services.Register<IEditorDocumentState>(undoRedoService);
        if (session is IEditorPositionMapSource positionMaps)
        {
            // 正文与子故事各自注册，宿主在当前活动故事中取得变换。
            services.Register<IEditorPositionMapSource>(positionMaps);
            services.Register(new EditableRangeAnchorUpdater(session.Document, positionMaps));
        }
        services.Register<IFindReplaceService>(findReplaceService);
        // 插入图片前统一做格式与像素预算检查，避免损坏或超大媒体进入模型。
        services.Register<IImageAssetInspector>(new ImageAssetInspector());
        services.Register<ISelectionTextService>(selectionTextService);
        // F30：朗读播放控制、无障碍规则检查与翻译编排服务随编辑会话注册。
        services.Register(new SpeechPlaybackController(session));
        services.Register(new AccessibilityRuleService());
        services.Register(new DocumentTranslationService());
        services.Register<IVbaRuntime>(vbaRuntime);
        services.Register<IMacroEngine>(macroEngine);
        services.Register<IEditorCommandObserver>(macroEngine);
        // 宿主（如 WordEditorControl）可能已注册带 UI 的视图选项服务；
        // 文档重新加载时保留已有实现，避免标尺/导航窗格命令只改状态而不更新界面。
        if (viewOptionsService is not null && !services.TryGet<IEditorViewOptionsService>(out _))
        {
            services.Register<IEditorViewOptionsService>(viewOptionsService);
        }
        services.Register<IProofingService>(proofingService);
        services.Register<IProofingToggleService>(proofingService);
        services.Register<IProofingProfileRegistry>(profileManager);
        services.Register<IProofingProfileManager>(profileManager);
        services.Register<IProofingEngineRegistry>(engineRegistry);
        services.Register<IProofingOptionsStore>(proofingOptionsStore);
        services.Register<ISpellDictionaryRegistry>(spellRegistry);
        services.Register<ILanguageDetector>(languageDetector);
        services.Register<IAutoCorrectService>(autoCorrectService);
        services.Register<IEditorCommandRouter>(commandRouter);
        services.Register<IRibbonContextSnapshotProvider>(ribbonSnapshotProvider);
        services.Register<IEditorFormatProfileService>(formatProfileService);
        if (!services.TryGet<IEditPrincipalProvider>(out _))
        {
            services.Register<IEditPrincipalProvider>(principalProvider);
        }

        if (!services.TryGet<IEditProtectionCredentialService>(out _))
        {
            services.Register<IEditProtectionCredentialService>(credentialService);
        }

        services.Register<IEditAuthorization>(authorization);
        services.Register<IEditSelectionRangeProvider>(selectionRangeProvider);
        services.Register<IEditOperationClassifier>(operationClassifier);
        services.Register<EditAuthorizationGate>(authorizationGate);
        if (session is IEditorBatchEdit batchEdit)
        {
            services.Register<IEditorBatchEdit>(batchEdit);
        }

        if (session is IEditorChangeInfo changeInfo)
        {
            services.Register<IEditorChangeInfo>(changeInfo);
        }

        if (session is IProofingSpanProviderHost proofingHost)
        {
            proofingHost.SetProofingSpanProvider(proofingService);
        }

        var commandMap = new EditorHomeCommandMap(
            commandRouter,
            session,
            services,
            selectionState,
            formattingState,
            styleService,
            clipboardService,
            findReplaceService,
            formatPainter,
            textNormalizer);
        commandMap.Register();

        var insertCommandMap = new EditorInsertCommandMap(commandRouter, session, services);
        insertCommandMap.Register();

        var tableCommandMap = new EditorTableCommandMap(commandRouter, session);
        tableCommandMap.Register();

        var layoutCommandMap = new EditorLayoutCommandMap(commandRouter, session);
        layoutCommandMap.Register();

        var referencesCommandMap = new EditorReferencesCommandMap(commandRouter, session, services);
        referencesCommandMap.Register();

        var reviewCommandMap = new EditorReviewCommandMap(commandRouter, session, services);
        reviewCommandMap.Register();

        var designCommandMap = new EditorDesignCommandMap(commandRouter, session, services);
        designCommandMap.Register();

        var mailingsCommandMap = new EditorMailingsCommandMap(commandRouter, session, services);
        mailingsCommandMap.Register();

        var drawCommandMap = new EditorDrawCommandMap(commandRouter, session, services);
        drawCommandMap.Register();

        var viewCommandMap = new EditorViewCommandMap(commandRouter, services);
        viewCommandMap.Register();

        return commandRouter;
    }

    private sealed class EditorServicesAdapter : IServiceProvider
    {
        private readonly EditorServices _services;

        public EditorServicesAdapter(EditorServices services)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
        }

        public object? GetService(Type serviceType)
        {
            return _services.TryGet(serviceType, out var service) ? service : null;
        }
    }
}
