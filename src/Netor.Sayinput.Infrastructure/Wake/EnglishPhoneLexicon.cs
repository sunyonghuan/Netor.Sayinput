namespace Netor.Sayinput.Infrastructure.Wake;

/// <summary>
/// 解析模型目录的 en.phone。键是词典原样词，值是音素列表。重复键保留第一条。
/// </summary>
internal static class EnglishPhoneLexicon
{
    public static Dictionary<string, string[]> Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Parse(File.ReadAllText(path));
    }

    public static Dictionary<string, string[]> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || map.ContainsKey(parts[0]))
            {
                continue;
            }

            var phones = new string[parts.Length - 1];
            Array.Copy(parts, 1, phones, 0, phones.Length);
            map.Add(parts[0], phones);
        }

        return map;
    }
}
