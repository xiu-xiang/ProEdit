using ProEdit.Documents;
using ProEdit.Editing;
using Xunit;

namespace ProEdit.Word.Editor.Tests;

public sealed class ProofingVersionTests
{
    [Fact]
    public void UserDictionary_PersistsAcrossRegistryInstances()
    {
        using var temp = new TempDirectory();
        var defaultRegistry = SpellDictionaryRegistry.CreateDefault();
        Assert.True(defaultRegistry.TryGetDictionary("en-US", out var dictionary));

        var store = new UserDictionaryStore(temp.Path);
        var first = new SpellDictionaryRegistry(store);
        first.Register("en-US", dictionary);
        Assert.True(first.AddUserWord("en-US", "Traecustom"));

        var second = new SpellDictionaryRegistry(store);
        second.Register("en-US", dictionary);
        Assert.True(second.TryGetDictionary("en-US", out var reloaded));
        Assert.True(reloaded.Check("Traecustom".AsSpan()));
        Assert.True(File.Exists(Path.Combine(temp.Path, "en-US.userdic")));
    }

    [Fact]
    public void IgnoredWords_PersistAcrossRegistryInstances()
    {
        using var temp = new TempDirectory();
        var defaultRegistry = SpellDictionaryRegistry.CreateDefault();
        Assert.True(defaultRegistry.TryGetDictionary("en-US", out var dictionary));
        var store = new UserDictionaryStore(temp.Path);
        var first = new SpellDictionaryRegistry(store);
        first.Register("en-US", dictionary);
        Assert.True(first.IgnoreWord("en-US", "Traeignored"));

        var second = new SpellDictionaryRegistry(store);
        second.Register("en-US", dictionary);
        Assert.True(second.TryGetDictionary("en-US", out var reloaded));
        Assert.True(reloaded.Check("Traeignored".AsSpan()));
        Assert.True(File.Exists(Path.Combine(temp.Path, "en-US.ignore")));
    }

    [Fact]
    public void UserDictionaryStore_SaveKeepsSingleFileAndNoTempLeftovers()
    {
        using var temp = new TempDirectory();
        var store = new UserDictionaryStore(temp.Path);

        store.Save("de-DE", new[] { "Wort" });
        store.Save("de-DE", new[] { "Wort", "Zweite" });

        var file = Assert.Single(Directory.GetFiles(temp.Path));
        Assert.EndsWith("de-DE.userdic", file, StringComparison.Ordinal);
        Assert.Equal(new[] { "Wort", "Zweite" }, File.ReadAllLines(file));
    }

    [Fact]
    public void Capability_ReportsOnlyLanguagesWithDictionaries()
    {
        var document = new Document();
        var session = new EditorController(new EditorTestTextMeasurer(), document);

        var emptyRegistry = new SpellDictionaryRegistry();
        var emptyProfile = new ProofingProfileRegistry(
            new ProofingProfile("Default", new HunspellSpellEngine(emptyRegistry), emptyRegistry, "en-US"));
        using (var unavailable = new EditorProofingService(session, emptyProfile))
        {
            Assert.False(unavailable.IsSpellingAvailable("en-US"));
            Assert.False(unavailable.IsSpellingAvailable("zh-CN"));
            Assert.Empty(unavailable.GetSpellingLanguages());
        }

        var defaultRegistry = SpellDictionaryRegistry.CreateDefault();
        var configuredProfile = new ProofingProfileRegistry(
            new ProofingProfile("Default", new HunspellSpellEngine(defaultRegistry), defaultRegistry, "en-US"));
        using var available = new EditorProofingService(session, configuredProfile);
        Assert.True(available.IsSpellingAvailable("en-US"));
        Assert.False(available.IsSpellingAvailable("zh-CN"));
        Assert.Contains("en-US", available.GetSpellingLanguages());
    }

    [Fact]
    public async Task AutoCorrect_UndoRestoresOriginalInputInOneStep()
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock());
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        var history = new EditorCommandHistory(session);
        var router = new EditorCommandInputRouter(
            new EditorCommandDispatcher { History = history },
            session,
            undoRedo: history,
            autoCorrect: AutoCorrectService.CreateDefault());

        Assert.True(router.HandleTextInput("teh ".AsSpan(), EditorModifiers.None));
        Assert.Equal("the ", DocumentEditHelpers.GetParagraphText(document.GetParagraph(0)));

        // 输入与更正共用一个撤销单元：一次撤销回到输入前，而不是先回退成 "teh "。
        await history.UndoAsync();
        Assert.Equal(string.Empty, DocumentEditHelpers.GetParagraphText(document.GetParagraph(0)));
        Assert.False(history.CanUndo);

        await history.RedoAsync();
        Assert.Equal("the ", DocumentEditHelpers.GetParagraphText(document.GetParagraph(0)));
    }

    [Fact]
    public async Task GrammarResult_IsApplied_WhenTextIsUnchanged()
    {
        var (service, engine, _) = CreateGatedGrammarService("abc");
        try
        {
            service.SetGrammarEnabled(true);
            await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            engine.Release();

            var diagnostic = await WaitForDiagnosticAsync(service, expectedCount: 1);
            Assert.Equal(0, diagnostic.StartOffset);
            Assert.Equal(3, diagnostic.Length);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task GrammarResult_IsDiscarded_WhenTextChangesWhileEngineRuns()
    {
        var (service, engine, session) = CreateGatedGrammarService("abc");
        try
        {
            service.SetGrammarEnabled(true);
            await engine.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

            session.SetSelection(new TextRange(new TextPosition(0, 3), new TextPosition(0, 3)));
            session.InsertText("def");
            engine.Release();
            await engine.Finished.Task.WaitAsync(TimeSpan.FromSeconds(2));

            // 给后台任务留出合并结果的窗口，过期诊断必须被丢弃。
            await Task.Delay(300);
            Assert.Empty(service.GetParagraphDiagnostics(0));
        }
        finally
        {
            service.Dispose();
        }
    }

    private static (EditorProofingService Service, GatedGrammarEngine Engine, EditorController Session)
        CreateGatedGrammarService(string text)
    {
        var document = new Document();
        document.Blocks.Clear();
        document.Blocks.Add(new ParagraphBlock(text));
        document.DefaultTextStyle.Language = "en-US";
        var session = new EditorController(new EditorTestTextMeasurer(), document);
        var registry = new SpellDictionaryRegistry();
        var engine = new GatedGrammarEngine();
        var profile = new ProofingProfile(
            "Default",
            new AcceptAllSpellEngine(),
            registry,
            "en-US",
            grammarEngine: engine);
        // 使用同步上下文走异步语法刷新路径，避免测试线程阻塞。
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        var service = new EditorProofingService(session, new ProofingProfileRegistry(profile));
        return (service, engine, session);
    }

    private static async Task<ProofingDiagnostic> WaitForDiagnosticAsync(
        EditorProofingService service,
        int expectedCount)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var diagnostics = service.GetParagraphDiagnostics(0);
            if (diagnostics.Count == expectedCount)
            {
                return diagnostics[0];
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Expected {expectedCount} diagnostics.");
    }

    private sealed class AcceptAllSpellEngine : ISpellEngine
    {
        public bool Check(ReadOnlySpan<char> word, string language) => true;

        public IReadOnlyList<string> Suggest(ReadOnlySpan<char> word, string language, int maxSuggestions = 5)
            => Array.Empty<string>();
    }

    private sealed class GatedGrammarEngine : IGrammarEngine
    {
        public string EngineId => "gated";

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();

        public async Task<IReadOnlyList<ProofingMatch>> CheckAsync(
            string text,
            string language,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            Finished.TrySetResult();
            // 只对旧文本返回诊断；新文本的刷新结果为空，便于区分过期结果是否被丢弃。
            return text == "abc"
                ? new[] { new ProofingMatch(0, Math.Min(3, text.Length), ProofingIssueKind.Grammar, text) }
                : Array.Empty<ProofingMatch>();
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "proedit-proofing-" + Guid.NewGuid().ToString("N"));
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
