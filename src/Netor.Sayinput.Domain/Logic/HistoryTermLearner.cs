namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 把已发送文本收成历史热词。纯函数，不读文件，也不调用模型。
/// </summary>
public static class HistoryTermLearner
{
    public const int MinLength = 2;
    public const int MaxLength = 16;
    public const int MaxLearned = 200;
    public const int MaxPending = 100;
    public const int MaxPendingChars = 2000;

    public static IReadOnlyList<string> Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && !IsBreak(text[i]))
            {
                continue;
            }

            if (TryAccept(text[start..i], seen, out var term))
            {
                result.Add(term);
            }

            start = i + 1;
        }

        return result;
    }

    /// <summary>
    /// 后发送的句子排在前面。超过 <see cref="MaxLearned"/> 时丢掉最旧的。
    /// </summary>
    public static IReadOnlyList<string> Merge(IReadOnlyList<string>? learned, IReadOnlyList<string>? pendingOldestFirst)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (pendingOldestFirst is not null)
        {
            for (var i = pendingOldestFirst.Count - 1; i >= 0; i--)
            {
                foreach (var term in Extract(pendingOldestFirst[i]))
                {
                    if (seen.Add(term))
                    {
                        result.Add(term);
                    }
                }
            }
        }

        if (learned is not null)
        {
            foreach (var term in learned)
            {
                if (result.Count >= MaxLearned)
                {
                    break;
                }

                if (!TryAccept(term, seen, out var accepted))
                {
                    continue;
                }

                result.Add(accepted);
            }
        }

        if (result.Count > MaxLearned)
        {
            result.RemoveRange(MaxLearned, result.Count - MaxLearned);
        }

        return result;
    }

    private static bool TryAccept(string? piece, HashSet<string> seen, out string term)
    {
        term = string.Empty;
        if (string.IsNullOrWhiteSpace(piece))
        {
            return false;
        }

        var value = piece.Trim().Trim('"', '\'', '“', '”', '‘', '’');
        if (value.Length is < MinLength or > MaxLength || !seen.Add(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
            {
                term = value;
                return true;
            }
        }

        seen.Remove(value);
        return false;
    }

    private static bool IsBreak(char ch) =>
        ch is ' ' or '\t' or '\n' or '\r'
            or '，' or ',' or '。' or '、' or '；' or ';'
            or '！' or '!' or '？' or '?';
}
