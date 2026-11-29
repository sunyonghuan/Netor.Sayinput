using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// 远程合成。POST {endpoint}/api/tts，只取音频字节，不启动外部播放器（FR-TTS-04、TTS-C1）。
/// </summary>
internal sealed class HttpSpeechSynthesizer : ISpeechSynthesizer
{
    public const string BackendName = "Http";
    public const int MaxBytes = WavPcm.MaxBytes;

    private readonly HttpClient _http;
    private readonly Func<SpeechOptions> _options;
    private readonly ILogger? _logger;

    public HttpSpeechSynthesizer(HttpMessageHandler handler, Func<SpeechOptions> options, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        _http = new HttpClient(handler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public string ActiveBackend => BackendName;

    public async Task<SynthesizedAudio?> SynthesizeAsync(
        string text,
        SynthesisOptions options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var speech = _options();
        var endpoint = ResolveEndpoint(speech.Endpoint);
        if (endpoint is null)
        {
            _logger?.LogWarning("[TTS] 端点无效: '{Endpoint}'", speech.Endpoint);
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Math.Clamp(speech.TimeoutMs, 1_000, 120_000));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("audio/wav"));
            if (!string.IsNullOrWhiteSpace(speech.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", speech.ApiKey.Trim());
            request.Content = new ByteArrayContent(TtsJson.Write(text, options.PreferOnline || speech.PreferOnline));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
            {
                CharSet = "utf-8",
            };

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("[TTS] HTTP {Status} from {Host}", (int)response.StatusCode, endpoint.Host);
                return null;
            }

            var length = response.Content.Headers.ContentLength;
            if (length is > MaxBytes)
            {
                _logger?.LogWarning("[TTS] 响应过大: {Length} 字节 from {Host}", length, endpoint.Host);
                return null;
            }

            var body = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            var detected = Detect(body, response.Content.Headers.ContentType?.MediaType);
            if (detected is null)
            {
                _logger?.LogWarning(
                    "[TTS] 无法识别响应格式: {Bytes} 字节, Content-Type={ContentType} from {Host}",
                    body.Length, response.Content.Headers.ContentType?.MediaType ?? "(null)", endpoint.Host);
            }
            else
            {
                _logger?.LogInformation(
                    "[TTS] 收到 {Format}: {Bytes} 字节 from {Host}", detected.Format, body.Length, endpoint.Host);
            }

            return detected;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("[TTS] 请求超时 ({Timeout}ms) to {Host}", speech.TimeoutMs, endpoint.Host);
            return null;
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning("[TTS] 请求失败 to {Host}: {Message}", endpoint.Host, ex.Message);
            return null;
        }
    }

    internal static Uri? ResolveEndpoint(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return null;

        var trimmed = endpoint.Trim().TrimEnd('/');
        if (!trimmed.EndsWith("/api/tts", StringComparison.OrdinalIgnoreCase))
            trimmed += "/api/tts";

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return null;
        return uri;
    }

    private static SynthesizedAudio? Detect(byte[] body, string? mediaType)
    {
        if (body.Length is 0 or > MaxBytes)
            return null;
        if (body.Length >= 12 && body.AsSpan(0, 4).SequenceEqual("RIFF"u8) && body.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            return new SynthesizedAudio(body, AudioFormat.WavPcm16);
        if (IsMp3(body, mediaType))
            return new SynthesizedAudio(body, AudioFormat.Mp3);
        return null;
    }

    private static bool IsMp3(byte[] body, string? mediaType)
    {
        if (mediaType is not null && mediaType.Contains("mpeg", StringComparison.OrdinalIgnoreCase))
            return true;
        return body.Length >= 2 && body[0] == 0xFF && (body[1] & 0xE0) == 0xE0;
    }
}
