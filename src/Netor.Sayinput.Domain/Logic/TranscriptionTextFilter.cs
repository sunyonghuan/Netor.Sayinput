namespace Netor.Sayinput.Domain.Logic;

/// <summary>丢掉只有空白和标点的幻觉文本。</summary>
public static class TranscriptionTextFilter
{
    public static bool HasValidCharacters(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF')
            {
                return true;
            }

            if (char.IsLetterOrDigit(ch))
            {
                return true;
            }
        }

        return false;
    }
}
