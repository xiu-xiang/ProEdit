using System.Linq;
using System.Text;

namespace ProEdit.Editing;

/// <summary>用户词典持久化契约；实现必须写入用户配置目录并原子替换。</summary>
public interface IUserDictionaryStore
{
    IReadOnlyCollection<string> Load(string language);
    void Save(string language, IReadOnlyCollection<string> words);
    IReadOnlyCollection<string> LoadIgnored(string language);
    void SaveIgnored(string language, IReadOnlyCollection<string> words);
}

/// <summary>按语言保存用户词典，UTF-8 文本一行一词，保存使用临时文件加原子替换。</summary>
public sealed class UserDictionaryStore : IUserDictionaryStore
{
    private readonly string _rootDirectory;

    public UserDictionaryStore(string? rootDirectory = null)
    {
        _rootDirectory = string.IsNullOrWhiteSpace(rootDirectory)
            ? DefaultDirectory
            : Path.GetFullPath(rootDirectory);
    }

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ProEdit",
        "Proofing");

    public IReadOnlyCollection<string> Load(string language)
    {
        return LoadFile(language, ".userdic");
    }

    public void Save(string language, IReadOnlyCollection<string> words)
    {
        SaveFile(language, words, ".userdic");
    }

    public IReadOnlyCollection<string> LoadIgnored(string language)
    {
        return LoadFile(language, ".ignore");
    }

    public void SaveIgnored(string language, IReadOnlyCollection<string> words)
    {
        SaveFile(language, words, ".ignore");
    }

    private IReadOnlyCollection<string> LoadFile(string language, string suffix)
    {
        var path = ResolvePath(language, suffix);
        if (!File.Exists(path))
        {
            return Array.Empty<string>();
        }

        try
        {
            var words = new List<string>();
            foreach (var line in File.ReadLines(path, Encoding.UTF8))
            {
                var word = line.Trim();
                if (word.Length > 0)
                {
                    words.Add(word);
                }
            }

            return words;
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    private void SaveFile(string language, IReadOnlyCollection<string> words, string suffix)
    {
        var path = ResolvePath(language, suffix);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                foreach (var word in words)
                {
                    if (!string.IsNullOrWhiteSpace(word))
                    {
                        writer.WriteLine(word.Trim());
                    }
                }
            }

            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private string ResolvePath(string language, string suffix)
    {
        var name = string.IsNullOrWhiteSpace(language) ? "default" : language.Trim();
        var builder = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            builder.Append(Path.GetInvalidFileNameChars().Contains(character) || character is '/' or '\\'
                ? '_'
                : character);
        }

        return Path.Combine(_rootDirectory, builder + suffix);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
