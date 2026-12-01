using System.Text.RegularExpressions;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// stderr 脱敏（02 §6.4、D14）。主进程侧兜底，不代替子进程「不输出配置值」的约定。
/// 命中 <c>Bearer</c> / <c>api_key</c> / <c>token</c> / <c>sk-</c> 四类形态时替换为 <c>***</c>。
/// </summary>
public static partial class StderrRedactor
{
    /// <summary>替换占位符。固定值便于测试断言。</summary>
    public const string Mask = "***";

    [GeneratedRegex(@"(?i)(bearer\s+)\S+", RegexOptions.CultureInvariant)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"(?i)(api[_-]?key\s*[:=]\s*)\S+", RegexOptions.CultureInvariant)]
    private static partial Regex ApiKeyRegex();

    [GeneratedRegex(@"(?i)(token\s*[:=]\s*)\S+", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"sk-[A-Za-z0-9\-_]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex SkKeyRegex();

    /// <summary>对一行文本脱敏。null 或空串原样返回。</summary>
    public static string Redact(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return line ?? string.Empty;
        }

        var result = BearerRegex().Replace(line, $"$1{Mask}");
        result = ApiKeyRegex().Replace(result, $"$1{Mask}");
        result = TokenRegex().Replace(result, $"$1{Mask}");
        result = SkKeyRegex().Replace(result, Mask);
        return result;
    }
}
