namespace ProEdit.Editing;

public interface ISpellDictionaryRegistry
{
    /// <summary>已注册词典的语言列表，用于告知宿主哪些语言可校对。</summary>
    IReadOnlyList<string> RegisteredLanguages { get; }

    bool TryGetDictionary(string language, out SpellDictionary dictionary);
    void Register(string language, SpellDictionary dictionary);
    bool AddUserWord(string language, string word);
    bool IgnoreWord(string language, string word);
}
