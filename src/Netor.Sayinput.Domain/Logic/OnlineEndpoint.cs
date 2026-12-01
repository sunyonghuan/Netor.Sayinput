using System.Diagnostics.CodeAnalysis;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 线上整理的地址与时长的纯规则（04 线上整理方案 §6.3）。
/// 放在 Domain 是为了让规范化与钳制可单测，且不把 HTTP 客户端细节带进规则层。
/// </summary>
public static class OnlineEndpoint
{
    /// <summary>未配置超时时的兜底秒数，与 <see cref="Models.PolishOptions.OnlineTimeoutSeconds"/> 默认值一致。</summary>
    public const int DefaultTimeoutSeconds = 60;

    /// <summary>整理端点后缀。</summary>
    private const string ChatCompletionsSuffix = "/chat/completions";

    /// <summary>模型列表端点后缀，用于设置页拉取可选模型。</summary>
    private const string ModelsSuffix = "/models";

    /// <summary>超时下限秒数。低于下限按 10 秒算，避免把可用配置改成必然超时。</summary>
    public const int MinTimeoutSeconds = 10;

    /// <summary>超时上限秒数。</summary>
    public const int MaxTimeoutSeconds = 600;

    /// <summary>
    /// 把用户填的 Base URL 规范成 <c>.../chat/completions</c> 端点。
    /// 只接受绝对 http/https、host 非空、不带 query 与 fragment 的地址。
    /// </summary>
    /// <remarks>
    /// 规范化顺序：去尾部斜杠 → 已是 <c>/chat/completions</c> 原样使用 →
    /// 已是 <c>/v1</c> 追加 <c>/chat/completions</c> → 其余追加 <c>/v1/chat/completions</c>。
    /// </remarks>
    public static bool TryCreate(string? baseUrl, [NotNullWhen(true)] out Uri? endpoint)
    {
        return TryCreateCore(baseUrl, ChatCompletionsSuffix, out endpoint);
    }

    /// <summary>
    /// 把用户填的 Base URL 规范成模型列表端点 <c>.../models</c>，用于设置页拉取可选模型。
    /// 校验规则与 <see cref="TryCreate"/> 一致；只有后缀不同，因此同一个 Base URL 只会有一个解释。
    /// </summary>
    /// <remarks>
    /// 规范化顺序：去尾部斜杠 → 已是 <c>/chat/completions</c> 换成 <c>/models</c> →
    /// 已是 <c>/models</c> 原样使用 → 已是 <c>/v1</c> 追加 <c>/models</c> → 其余追加 <c>/v1/models</c>。
    /// </remarks>
    public static bool TryCreateModels(string? baseUrl, [NotNullWhen(true)] out Uri? endpoint)
    {
        return TryCreateCore(baseUrl, ModelsSuffix, out endpoint);
    }

    private static bool TryCreateCore(string? baseUrl, string suffix, [NotNullWhen(true)] out Uri? endpoint)
    {
        endpoint = null;
        var text = baseUrl?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (string.IsNullOrEmpty(parsed.Host)
            || !string.IsNullOrEmpty(parsed.Query)
            || !string.IsNullOrEmpty(parsed.Fragment))
        {
            return false;
        }

        var path = parsed.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(ChatCompletionsSuffix, StringComparison.Ordinal))
        {
            path = path[..^ChatCompletionsSuffix.Length] + suffix;
        }
        else if (!path.EndsWith(suffix, StringComparison.Ordinal))
        {
            path = path.EndsWith("/v1", StringComparison.Ordinal)
                ? path + suffix
                : path + "/v1" + suffix;
        }

        endpoint = new UriBuilder(parsed) { Path = path, Query = string.Empty, Fragment = string.Empty }.Uri;
        return true;
    }
    public static TimeSpan TimeoutOf(int seconds)
    {
        var value = seconds <= 0 ? DefaultTimeoutSeconds : Math.Clamp(seconds, MinTimeoutSeconds, MaxTimeoutSeconds);
        return TimeSpan.FromSeconds(value);
    }
}
