using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// OpenAI 兼容 HTTP 发送层，服务线上整理与设置页的模型列表（04 线上整理方案 §6.3、§6.5）。
/// <para>
/// 与 <see cref="LlamaHttpSession"/> 无关：那条路径强制要求本地 llama-server 已 Ready，
/// 线上整理不能为了发一次 HTTPS 去拉起本地进程。这里也不做单飞：
/// 读屏提词按定时器触发，若与手动整理共用一把锁，用户会排在提词后面等最多一个超时周期。
/// </para>
/// </summary>
internal sealed class HttpChatTransport : IAsyncDisposable
{
    private readonly HttpClient _http;
    private readonly ILogger _logger;
    private int _disposed;

    /// <summary><paramref name="handler"/> 由 DI 提供，本类型不负责释放它。</summary>
    public HttpChatTransport(HttpMessageHandler handler, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _http = new HttpClient(handler, disposeHandler: false)
        {
            // 超时统一由每次调用的 linked CTS 控制，避免 HttpClient.Timeout 与服务端读超时互相打架。
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>发送一次请求并把正文与耗时收成 <see cref="LlamaCompletion"/>。失败抛 <see cref="AsrInferenceException"/>。</summary>
    public async Task<LlamaCompletion> SendAsync(
        Uri endpoint,
        byte[] json,
        string apiKey,
        TimeSpan timeout,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(json);
        var started = Stopwatch.GetTimestamp();
        var body = await SendCoreAsync(HttpMethod.Post, endpoint, json, apiKey, timeout, ct).ConfigureAwait(false);
        var parsed = LlamaChatJson.Read(body);
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return new LlamaCompletion(parsed.Text ?? string.Empty, TokenConfidenceOrNull(parsed), elapsed);
    }

    /// <summary>
    /// 带 Bearer 的 GET，返回响应体原始字节。用于 <c>GET /models</c> 拉取可选模型。
    /// 失败语义与 <see cref="SendAsync"/> 一致：状态码映射成可操作提示，超时与网络错误各有专属文案。
    /// </summary>
    public Task<byte[]> GetAsync(Uri endpoint, string apiKey, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return SendCoreAsync(HttpMethod.Get, endpoint, json: null, apiKey, timeout, ct);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _http.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// POST 与 GET 共用的发送与错误映射。<paramref name="json"/> 为 null 时不带请求体（GET）。
    /// 调用方取消原样冒泡，只有本地超时才转成 <see cref="AsrInferenceException"/>。
    /// 文案保持「线上服务」而非「线上整理」：拉模型列表也走这里。
    /// </summary>
    private async Task<byte[]> SendCoreAsync(
        HttpMethod method,
        Uri endpoint,
        byte[]? json,
        string apiKey,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AsrInferenceException("线上服务未配置 API Key。");
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(method, endpoint);
            if (json is not null)
            {
                request.Content = new ByteArrayContent(json);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

            using var response = await _http.SendAsync(request, timeoutSource.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(timeoutSource.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new AsrInferenceException(DescribeStatus(response.StatusCode));
            }

            return body;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 取消来源不是调用方，说明是本地超时。
            _logger.LogWarning("线上请求超时，{Seconds} 秒。", (int)timeout.TotalSeconds);
            throw new AsrInferenceException($"线上请求超时（{(int)timeout.TotalSeconds} 秒）。");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("线上请求失败：{Reason}", ex.Message);
            throw new AsrInferenceException("无法连接线上服务，请检查地址、网络或代理设置。", ex);
        }
    }

    /// <summary>线上不请求 logprobs，置信度恒为 null，不参与最低置信度过滤。</summary>
    private static double? TokenConfidenceOrNull(LlamaChatParsed parsed) =>
        parsed.Logprobs.Count == 0 ? null : TokenConfidence.FromLogprobs(parsed.Logprobs);

    /// <summary>状态码映射成能指导用户改配置的提示。消息里不得出现 Key 本身。</summary>
    private static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "线上服务 API Key 无效或无权限。",
        HttpStatusCode.NotFound => "线上服务地址不对，请检查 Base URL 是否正确、是否需要 /v1 后缀。",
        HttpStatusCode.TooManyRequests => "线上服务被限流，请稍后再试或降低触发频率。",
        _ when (int)status >= 500 => $"线上服务端错误（{(int)status}）。",
        _ => $"线上请求失败，状态码 {(int)status}。",
    };
}
