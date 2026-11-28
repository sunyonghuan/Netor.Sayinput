namespace Netor.Sayinput.Domain.Logic;

/// <summary>整句含假名或韩文时丢弃。开关关闭则放行（FR-ASR-06）。</summary>
public static class JapaneseKoreanGuard
{
    public static bool Passes(string text, bool chineseEnglishOnly)
    {
        if (!chineseEnglishOnly)
        {
            return true;
        }

        return !ContainsJapaneseOrKorean(text);
    }

    public static bool ContainsJapaneseOrKorean(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var ch in text)
        {
            if (ch is >= '\u3040' and <= '\u30FF'
                or >= '\u31F0' and <= '\u31FF'
                or >= '\u1100' and <= '\u11FF'
                or >= '\u3130' and <= '\u318F'
                or >= '\uAC00' and <= '\uD7AF')
            {
                return true;
            }
        }

        return false;
    }
}
