using System.Linq;

namespace ProEdit.Editing;

public sealed class SpellDictionaryRegistry : ISpellDictionaryRegistry
{
    private readonly Dictionary<string, SpellDictionary> _dictionaries = new(StringComparer.OrdinalIgnoreCase);
    private readonly IUserDictionaryStore? _store;

    public SpellDictionaryRegistry(IUserDictionaryStore? store = null)
    {
        _store = store;
    }

    public static SpellDictionaryRegistry CreateDefault()
    {
        var registry = new SpellDictionaryRegistry(new UserDictionaryStore());
        if (TryLoadEmbeddedDictionary("en-US", out var dictionary))
        {
            registry.Register("en-US", dictionary);
        }

        return registry;
    }

    public IReadOnlyList<string> RegisteredLanguages => _dictionaries.Keys.ToArray();

    public bool TryGetDictionary(string language, out SpellDictionary dictionary)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            dictionary = null!;
            return false;
        }

        return _dictionaries.TryGetValue(language.Trim(), out dictionary!);
    }

    public void Register(string language, SpellDictionary dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        if (string.IsNullOrWhiteSpace(language))
        {
            return;
        }

        _dictionaries[language.Trim()] = dictionary;
        // 恢复上次保存的用户词与忽略词，保证重启后校对结果一致。
        foreach (var word in _store?.Load(language.Trim()) ?? Array.Empty<string>())
        {
            dictionary.AddUserWord(word);
        }

        foreach (var word in _store?.LoadIgnored(language.Trim()) ?? Array.Empty<string>())
        {
            dictionary.IgnoreWord(word);
        }
    }

    public bool AddUserWord(string language, string word)
    {
        if (!TryGetDictionary(language, out var dictionary))
        {
            return false;
        }

        dictionary.AddUserWord(word);
        PersistUserWords(language, dictionary);
        return true;
    }

    public bool IgnoreWord(string language, string word)
    {
        if (!TryGetDictionary(language, out var dictionary))
        {
            return false;
        }

        dictionary.IgnoreWord(word);
        _store?.SaveIgnored(language, dictionary.IgnoredWords);
        return true;
    }

    private void PersistUserWords(string language, SpellDictionary dictionary)
    {
        if (_store is null)
        {
            return;
        }

        _store.Save(language, dictionary.UserWords);
    }

    private static bool TryLoadEmbeddedDictionary(string language, out SpellDictionary dictionary)
    {
        dictionary = null!;
        if (string.IsNullOrWhiteSpace(language))
        {
            return false;
        }

        var assembly = typeof(SpellDictionaryRegistry).Assembly;
        var root = typeof(SpellDictionaryRegistry).Namespace ?? "ProEdit.Editing";
        var affName = $"{root}.Proofing.Resources.{language}.aff";
        var dicName = $"{root}.Proofing.Resources.{language}.dic";

        using var affStream = assembly.GetManifestResourceStream(affName);
        using var dicStream = assembly.GetManifestResourceStream(dicName);
        if (affStream is null || dicStream is null)
        {
            return false;
        }

        dictionary = SpellDictionary.LoadHunspell(affStream, dicStream);
        return true;
    }
}
