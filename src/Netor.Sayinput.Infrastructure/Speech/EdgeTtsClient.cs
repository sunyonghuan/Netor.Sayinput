using System.Net.WebSockets;
using System.Text;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>单次在线合成的结果。失败原因靠 <see cref="Error"/> 回传，不抛异常给上层。</summary>
internal readonly record struct EdgeResult(byte[]? Audio, string? Error)
{
    public bool Succeeded => Audio is { Length: > 0 };
}

/// <summary>
/// Edge 朗读 WebSocket 客户端（策划 01 §远程合成后备）。一次实例只合成一句，
/// 合成完即关闭连接；调用方负责复用与超时。
/// </summary>
/// <remarks>
/// 2026-11-30 实测约束：<c>User-Agent</c> 必须是浏览器串，否则握手直接 403；
/// 反之 Origin、Cookie、压缩扩展都不是必需的。输出格式只支持 MP3 与 WebM，
/// 请求 WAV 会得到空音频，因此这里固定取 24kHz/48kbps/单声道 MP3。
/// </remarks>
internal sealed class EdgeTtsClient : IAsyncDisposable
{
    /// <summary>消费者朗读接口地址，不含协议前缀。</summary>
    private const string EndpointBase =
        "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";

    /// <summary>协议版本号，与服务端当前接受的 Chromium 版本绑定。</summary>
    private const string SecMsGecVersion = "2-143.0.3650.75";

    /// <summary>握手必需的浏览器标识。换成自定义产品串会被拒绝，故不做改变。</summary>
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
        + "(KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0";

    private const string OutputFormat = "audio-24khz-48kbitrate-mono-mp3";

    private const int MaxAudioBytes = 8 * 1024 * 1024;

    private readonly ClientWebSocket _socket = new();
    private bool _disposed;

    /// <summary>合成一句，返回 MP3 字节。没有音频时返回失败原因，不返回空数组。</summary>
    public async Task<EdgeResult> SynthesizeAsync(
        string text,
        string voice,
        double rate,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new EdgeResult(null, "文本为空。");
        if (string.IsNullOrWhiteSpace(voice))
            return new EdgeResult(null, "音色为空。");

        try
        {
            await ConnectAsync(cancellationToken).ConfigureAwait(false);
            await SendTextAsync(BuildConfigMessage(), cancellationToken).ConfigureAwait(false);
            await SendTextAsync(
                BuildSsmlMessage(text, voice, FormatRate(rate)),
                cancellationToken).ConfigureAwait(false);

            var (audio, failure) = await ReceiveAsync(cancellationToken).ConfigureAwait(false);
            if (audio is null || audio.Length == 0)
                return new EdgeResult(null, failure ?? "未收到音频数据。");
            return new EdgeResult(audio, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new EdgeResult(null, ex.Message);
        }
    }

    /// <summary>
    /// 倍率转 Edge 的语速百分比。范围 0.5–2.0 对应 -50% 到 +100%，超出按边界截断。
    /// </summary>
    internal static string FormatRate(double rate)
    {
        if (double.IsNaN(rate) || rate <= 0)
            return "+0%";
        var percent = (int)Math.Round((Math.Clamp(rate, 0.5, 2.0) - 1.0) * 100);
        return (percent >= 0 ? "+" : string.Empty) + percent.ToString(
            System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_socket.State == WebSocketState.Open)
            throw new InvalidOperationException("同一客户端不能重复合成。");

        var gec = EdgeToken.Generate(DateTimeOffset.UtcNow);
        var url = $"{EndpointBase}"
                  + $"?TrustedClientToken={Uri.EscapeDataString(EdgeToken.TrustedClientToken)}"
                  + $"&ConnectionId={Guid.NewGuid():N}"
                  + $"&Sec-MS-GEC={gec}"
                  + $"&Sec-MS-GEC-Version={SecMsGecVersion}";
        _socket.Options.SetRequestHeader("User-Agent", UserAgent);
        await _socket.ConnectAsync(new Uri(url), cancellationToken).ConfigureAwait(false);
    }

    private static string BuildConfigMessage()
    {
        const string json =
            "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":"
            + "{\"sentenceBoundaryEnabled\":\"true\",\"wordBoundaryEnabled\":\"false\"},"
            + "\"outputFormat\":\"" + OutputFormat + "\"}}}}";

        return $"X-Timestamp:{JsDate()}\r\n"
               + "Content-Type:application/json; charset=utf-8\r\n"
               + "Path:speech.config\r\n\r\n"
               + json;
    }

    private static string BuildSsmlMessage(string text, string voice, string rate)
    {
        var escapedText = System.Security.SecurityElement.Escape(text) ?? text;
        var escapedVoice = System.Security.SecurityElement.Escape(voice) ?? voice;
        var ssml =
            "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='zh-CN'>"
            + $"<voice name='{escapedVoice}'>"
            + $"<prosody pitch='+0Hz' rate='{rate}' volume='+0%'>"
            + escapedText
            + "</prosody></voice></speak>";

        return $"X-RequestId:{Guid.NewGuid():N}\r\n"
               + "Content-Type:application/ssml+xml\r\n"
               + $"X-Timestamp:{JsDate()}Z\r\n"
               + "Path:ssml\r\n\r\n"
               + ssml;
    }

    private Task SendTextAsync(string payload, CancellationToken cancellationToken) =>
        _socket.SendAsync(
            Encoding.UTF8.GetBytes(payload),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);

    /// <summary>
    /// 读帧直到 turn.end。文本帧里的 response 是正常元数据，只有带 error 才算失败；
    /// 二进制帧的头部长在前两字节，剥掉后才是 MP3。
    /// </summary>
    private async Task<(byte[]? Audio, string? Failure)> ReceiveAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        using var audio = new MemoryStream();
        string? failure = null;
        var exceeded = false;

        while (true)
        {
            message.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return audio.Length > 0
                        ? (audio.ToArray(), null)
                        : (null, failure ?? "服务端提前关闭连接。");
                }

                message.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Text)
            {
                var payload = message.ToArray();
                var path = ReadPath(payload);
                if (path == "turn.end")
                    break;
                if (path == "response")
                    failure ??= ReadFailure(payload);
                continue;
            }

            var chunk = message.ToArray();
            if (chunk.Length < 2)
                continue;
            var headerLength = (chunk[0] << 8) | chunk[1];
            if (headerLength < 0 || 2 + headerLength > chunk.Length)
                continue;
            if (!Encoding.UTF8.GetString(chunk, 2, headerLength).Contains("Path:audio", StringComparison.Ordinal))
                continue;

            var audioLength = chunk.Length - 2 - headerLength;
            if (audioLength <= 0)
                continue;

            if (audio.Length + audioLength > MaxAudioBytes)
                exceeded = true;
            if (exceeded)
                continue;
            audio.Write(chunk, 2 + headerLength, audioLength);
        }

        if (exceeded)
            return (null, $"音频超过 {MaxAudioBytes} 字节上限。");
        return audio.Length > 0 ? (audio.ToArray(), null) : (null, failure ?? "未收到音频数据。");
    }

    private static string ReadPath(byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var headers = headerEnd >= 0 ? text[..headerEnd] : text;
        foreach (var line in headers.Split("\r\n"))
        {
            if (line.StartsWith("Path:", StringComparison.Ordinal))
                return line[5..].Trim();
        }

        return string.Empty;
    }

    private static string? ReadFailure(byte[] payload)
    {
        var text = Encoding.UTF8.GetString(payload);
        var bodyStart = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var body = bodyStart >= 0 ? text[(bodyStart + 4)..] : text;
        if (!body.Contains("error", StringComparison.OrdinalIgnoreCase)
            && !body.Contains("failed", StringComparison.OrdinalIgnoreCase)
            && !body.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var compact = body.Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();
        return compact.Length > 160 ? compact[..160] : compact;
    }

    private static string JsDate() =>
        DateTime.UtcNow.ToString(
            "ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'",
            System.Globalization.CultureInfo.InvariantCulture);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_socket.State == WebSocketState.Open)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 关闭失败不影响已取到的音频。
            }
        }

        _socket.Dispose();
    }
}
