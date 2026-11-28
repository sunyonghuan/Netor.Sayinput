using System.Text;
using Netor.Sayinput.Domain.Abstractions;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 把唤醒词编成「音素序列 @原文」行。只做纯计算：中文查 <see cref="PinyinTable"/>，英文由调用方给读音。
/// 不读 tokens 文件，不写关键词文件。规则见语音唤醒策划 01 §5。
/// </summary>
public static class WakeKeywordComposer
{
    public const int MaxWords = 8;

    public const int MaxHanzi = 8;

    public const int MaxPhonemes = 24;

    /// <summary>
    /// 生成关键词行。可用词是规范化后的显示词；跳过项保留去空白后的配置原文。
    /// <paramref name="englishLookup"/> 的参数是大写规范化英文，无读音时返回 null。
    /// </summary>
    public static WakeKeywordComposition Compose(
        IReadOnlyList<string>? words,
        IReadOnlySet<string> tokens,
        Func<string, IReadOnlyList<string>?>? englishLookup)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        var skipped = new List<WakeKeywordSkipped>();
        var cacheWords = new List<string>();
        if (words is not null)
        {
            foreach (var word in words)
            {
                var trimmed = word?.Trim() ?? string.Empty;
                if (trimmed.Length == 0)
                {
                    skipped.Add(new WakeKeywordSkipped(string.Empty, WakeKeywordSkipReason.Empty));
                    continue;
                }

                cacheWords.Add(trimmed);
            }
        }

        var take = Math.Min(cacheWords.Count, MaxWords);
        if (cacheWords.Count > MaxWords)
        {
            for (var i = MaxWords; i < cacheWords.Count; i++)
            {
                skipped.Add(new WakeKeywordSkipped(cacheWords[i], WakeKeywordSkipReason.OverLimit));
            }
        }

        var lines = new List<string>(take);
        var usable = new List<string>(take);
        var phonemes = new List<string>(MaxPhonemes);
        for (var i = 0; i < take; i++)
        {
            if (TryBuild(cacheWords[i], tokens, englishLookup, phonemes, out var line, out var display, out var reason))
            {
                lines.Add(line);
                usable.Add(display);
            }
            else
            {
                skipped.Add(new WakeKeywordSkipped(cacheWords[i], reason));
            }
        }

        return new WakeKeywordComposition(lines, usable, skipped, cacheWords);
    }

    private static bool TryBuild(
        string trimmed,
        IReadOnlySet<string> tokens,
        Func<string, IReadOnlyList<string>?>? englishLookup,
        List<string> phonemes,
        out string line,
        out string display,
        out WakeKeywordSkipReason reason)
    {
        line = string.Empty;
        display = string.Empty;
        reason = WakeKeywordSkipReason.Empty;
        phonemes.Clear();

        var normalized = Normalize(trimmed);
        if (normalized.Length == 0)
        {
            return false;
        }

        if (HasHanzi(normalized))
        {
            if (CountHanzi(normalized) > MaxHanzi)
            {
                reason = WakeKeywordSkipReason.TooLong;
                return false;
            }

            if (!PinyinTable.TryGetPhonemes(normalized, phonemes))
            {
                reason = WakeKeywordSkipReason.NoPronunciation;
                return false;
            }
        }
        else
        {
            var english = englishLookup?.Invoke(normalized.ToUpperInvariant());
            if (english is null || english.Count == 0)
            {
                reason = WakeKeywordSkipReason.NoPronunciation;
                return false;
            }

            phonemes.AddRange(english);
        }

        if (phonemes.Count > MaxPhonemes)
        {
            reason = WakeKeywordSkipReason.TooLong;
            return false;
        }

        foreach (var phone in phonemes)
        {
            if (!tokens.Contains(phone))
            {
                reason = WakeKeywordSkipReason.MissingToken;
                return false;
            }
        }

        line = string.Join(' ', phonemes) + " @" + normalized;
        display = normalized;
        return true;
    }

    private static string Normalize(string word)
    {
        var buffer = new StringBuilder(word.Length);
        foreach (var ch in word)
        {
            if (IsKept(ch))
            {
                buffer.Append(ch);
            }
        }

        return buffer.ToString();
    }

    private static bool IsKept(char ch) =>
        (ch >= 'A' && ch <= 'Z')
        || (ch >= 'a' && ch <= 'z')
        || (ch >= '0' && ch <= '9')
        || IsHanzi(ch);

    private static bool HasHanzi(string word)
    {
        foreach (var ch in word)
        {
            if (IsHanzi(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static int CountHanzi(string word)
    {
        var count = 0;
        foreach (var ch in word)
        {
            if (IsHanzi(ch))
            {
                count++;
            }
        }

        return count;
    }

    private static bool IsHanzi(char ch) =>
        ch is (>= '\u4E00' and <= '\u9FFF') or (>= '\u3400' and <= '\u4DBF');
}

/// <summary>编排结果。CacheWords 是去空白后的全部配置词，含超限词，供缓存键使用。</summary>
public sealed record WakeKeywordComposition(
    IReadOnlyList<string> Lines,
    IReadOnlyList<string> UsableWords,
    IReadOnlyList<WakeKeywordSkipped> Skipped,
    IReadOnlyList<string> CacheWords);
