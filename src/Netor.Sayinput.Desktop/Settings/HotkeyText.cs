namespace Netor.Sayinput.Desktop.Settings;

/// <summary>把 ptt.keys 的字符串列表和热键框文本互相转换。</summary>
public static class HotkeyText
{
    public static string Format(IReadOnlyList<string> keys) =>
        string.Join(" + ", keys.Where(static key => !string.IsNullOrWhiteSpace(key)));

    public static IReadOnlyList<string> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Take(5)
            .Select(static key => key.ToLowerInvariant())
            .ToArray();
    }
}
