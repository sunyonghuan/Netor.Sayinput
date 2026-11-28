using System.Text;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>把提词模型的输出收成热词。不保留解释句。</summary>
public static class ScreenTermParser
{
    public static IReadOnlyList<string> Parse(string? text, int maxTerms)
    {
        if (string.IsNullOrWhiteSpace(text) || maxTerms <= 0)
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var piece in Split(text))
        {
            var term = Clean(piece);
            if (term is null || !seen.Add(term))
            {
                continue;
            }

            result.Add(term);
            if (result.Count >= maxTerms)
            {
                break;
            }
        }

        return result;
    }

    private static IEnumerable<string> Split(string text)
    {
        var current = new StringBuilder();
        foreach (var ch in text)
        {
            if (ch is '\n' or '\r' or '，' or ',' or '；' or ';' or '、' or '|')
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }

    private static string? Clean(string piece)
    {
        var value = piece.Trim().Trim('"', '\'', '“', '”', '‘', '’');
        while (value.Length > 0 && value[0] is '-' or '*' or '•' or '·')
        {
            value = value[1..].TrimStart();
        }

        var index = 0;
        while (index < value.Length && char.IsDigit(value[index]))
        {
            index++;
        }

        if (index > 0 && index < value.Length && value[index] is '.' or '、' or ')' or '）')
        {
            value = value[(index + 1)..].Trim();
        }

        if (value.Length is < 2 or > 32 || CountSpaces(value) > 3)
        {
            return null;
        }

        if (value.StartsWith("以下", StringComparison.Ordinal)
            || value.StartsWith("输出", StringComparison.Ordinal)
            || value.StartsWith("这些", StringComparison.Ordinal))
        {
            return null;
        }

        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                return value;
            }
        }

        return null;
    }

    private static int CountSpaces(string value)
    {
        var count = 0;
        foreach (var ch in value)
        {
            if (ch == ' ')
            {
                count++;
            }
        }

        return count;
    }
}
