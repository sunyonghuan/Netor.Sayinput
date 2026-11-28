using System.Globalization;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>整理前后的纯规则守卫（04 §5.3、§5.4，POL-C2 至 POL-C4）。</summary>
public static class PolishGuard
{
    /// <summary>空文本，或不足 5 个字符且没有任何标点时，不调用模型。</summary>
    public static bool ShouldSkipModel(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        return trimmed.Length < 5 && !ContainsPunctuation(trimmed);
    }

    /// <summary>模型给出空串，或长文被收得过短时，回退原文。</summary>
    public static bool ShouldFallBack(string original, string polished, int minLength, double ratio)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(polished);
        var polishedLength = polished.Trim().Length;
        if (polishedLength == 0)
        {
            return true;
        }

        var originalLength = original.Trim().Length;
        return originalLength >= minLength && polishedLength < originalLength * ratio;
    }

    private static bool ContainsPunctuation(string text)
    {
        foreach (var ch in text)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category is UnicodeCategory.OtherPunctuation
                or UnicodeCategory.DashPunctuation
                or UnicodeCategory.ConnectorPunctuation
                or UnicodeCategory.InitialQuotePunctuation
                or UnicodeCategory.FinalQuotePunctuation
                or UnicodeCategory.OpenPunctuation
                or UnicodeCategory.ClosePunctuation)
            {
                return true;
            }
        }

        return false;
    }
}
