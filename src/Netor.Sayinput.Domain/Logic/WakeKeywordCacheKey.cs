using System.Security.Cryptography;
using System.Text;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 唤醒关键词缓存键。SHA256(排序后的 wake.words + 换行 + tokens.txt 内容哈希)。
/// 见语音唤醒策划 01 §6。纯计算，不读文件。
/// </summary>
public static class WakeKeywordCacheKey
{
    /// <summary>用 tokens.txt 原始字节计算缓存键。词序不影响结果，重复词保留。</summary>
    public static string FromTokens(IReadOnlyList<string> trimmedWords, ReadOnlySpan<byte> tokensBytes)
    {
        ArgumentNullException.ThrowIfNull(trimmedWords);
        return FromTokensHash(trimmedWords, Hash(tokensBytes));
    }

    /// <summary>tokens 内容哈希已算好时使用。哈希按小写十六进制参与拼接。</summary>
    public static string FromTokensHash(IReadOnlyList<string> trimmedWords, string tokensContentHash)
    {
        ArgumentNullException.ThrowIfNull(trimmedWords);
        ArgumentException.ThrowIfNullOrEmpty(tokensContentHash);

        var sorted = trimmedWords.OrderBy(static word => word, StringComparer.Ordinal);
        var material = string.Join('\n', sorted) + "\n" + tokensContentHash;
        return Hash(Encoding.UTF8.GetBytes(material));
    }

    /// <summary>SHA256 小写十六进制。</summary>
    public static string Hash(ReadOnlySpan<byte> content)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(content, hash);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
