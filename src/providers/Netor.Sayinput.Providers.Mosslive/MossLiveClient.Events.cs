using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>上游事件种类。二进制音频与模型回答一律丢弃，只保留上行转写相关事件。</summary>
internal enum MossEventKind
{
    /// <summary><c>input.transcript.updated</c>：当前完整快照。</summary>
    Partial,

    /// <summary><c>input.transcript.done</c>：该轮最终文本。</summary>
    Done,

    /// <summary><c>input.transcript.revised</c>：事后修订。</summary>
    Revised,

    /// <summary><c>input.speech.started</c>：服务端认为开始了一轮语音。</summary>
    SpeechStarted,

    /// <summary><c>input.speech.stopped</c>：服务端认为一轮语音结束。</summary>
    SpeechStopped,


    /// <summary><c>error</c> 或读循环异常。</summary>
    Error,

    /// <summary><c>session.closing</c>：服务端即将关闭连接。</summary>
    Closing,

    /// <summary>WebSocket 已断开。</summary>
    Disconnected,
}

/// <summary>上游事件。<see cref="Text"/> 为文本，<see cref="Detail"/> 为话轮标识、错误码或原因。</summary>
internal readonly record struct MossEvent(MossEventKind Kind, string Text, string Detail);

/// <summary>
/// <see cref="MossLiveClient"/> 的下行部分：收帧、解析服务端事件、映射错误码。
/// 拆出是为了控制单文件长度（AGENTS.md §6.1 的 400 行约定）。
/// </summary>
internal sealed partial class MossLiveClient
{
    /// <summary>
    /// 下行读循环。服务端下行音频是二进制帧，本适配器不解码；文本帧才解析。
    /// 连接断开时把错误广播给握手等待方并结束事件通道。
    /// </summary>
    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        string? closeDetail = null;
        WebSocketCloseStatus? closeStatus = null;

        try
        {
            while (!cancellationToken.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                var result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    // 服务端关闭原因必须落到 stderr：只回一句「语音服务已断开」时，
                    // 用户与排查都分不清是模型 ID 错、密钥权限不足还是服务端限流。
                    closeDetail = DescribeClose(result.CloseStatus, result.CloseStatusDescription);
                    closeStatus = result.CloseStatus;
                    await Console.Error.WriteLineAsync("mosslive 服务端关闭连接：" + closeDetail)
                        .ConfigureAwait(false);
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    Dispatch(buffer.AsSpan(0, result.Count));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 主动关闭。
        }
        catch (WebSocketException ex)
        {
            // 原始异常文本不含请求头与密钥，可以留在适配器日志里。
            closeDetail = string.IsNullOrWhiteSpace(ex.Message) ? null : ex.Message;
            await Console.Error.WriteLineAsync("mosslive 下行读取中断：" + ex.Message).ConfigureAwait(false);
            _events.Writer.TryWrite(new MossEvent(MossEventKind.Error, string.Empty, ex.Message));
        }
        finally
        {
            var message = string.IsNullOrWhiteSpace(closeDetail)
                ? "语音服务已断开"
                : "语音服务已断开（" + closeDetail + "）";
            CompleteAll(BuildDisconnect(closeStatus, message));
            _events.Writer.TryWrite(new MossEvent(MossEventKind.Disconnected, string.Empty, string.Empty));
            _events.Writer.TryComplete();
        }
    }

    /// <summary>
    /// 断线异常的错误码：<c>1002 ProtocolError</c> 且原因为 <c>invalid control event</c> 不是网络问题，
    /// 而是服务端根本不认这些控制事件——典型原因是模型 ID 选了非实时对话模型。
    /// 归到 <see cref="SpeechErrorCode.ProviderConfigInvalid"/>，主进程与界面才会提示改配置，而不是让用户重试。
    /// </summary>
    private static MossUpstreamException BuildDisconnect(WebSocketCloseStatus? status, string message)
    {
        if (status == WebSocketCloseStatus.ProtocolError)
        {
            return new MossUpstreamException(
                SpeechErrorCode.ProviderConfigInvalid,
                message + "；模型 ID 必须选实时对话模型（moss-live-*），流式识别模型不支持控制事件");
        }

        return new MossUpstreamException(SpeechErrorCode.UpstreamClosed, message);
    }


    /// <summary>把关闭码与原因拼成一行诊断文本；两者都缺失时返回空串。</summary>
    private static string DescribeClose(WebSocketCloseStatus? status, string? description)
    {
        var hasStatus = status is not null and not WebSocketCloseStatus.Empty;
        var hasText = !string.IsNullOrWhiteSpace(description);

        if (!hasStatus && !hasText)
        {
            return string.Empty;
        }

        if (hasStatus && hasText)
        {
            return $"关闭码 {(int)status!.Value} {status}, 原因 {description}";
        }

        return hasStatus ? $"关闭码 {(int)status!.Value} {status}" : description!;
    }

    /// <summary>解析一条服务端 JSON 事件。只关心上行转写与握手应答，其余忽略。</summary>
    private void Dispatch(ReadOnlySpan<byte> json)
    {
        if (UpstreamTrace.Enabled)
        {
            Console.Error.WriteLine("mosslive <- " + System.Text.Encoding.UTF8.GetString(json));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json.ToArray());
        }
        catch (JsonException)
        {
            // 非 JSON 文本帧：服务端契约之外的内容，忽略。
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("action", out var actionProperty)
                || actionProperty.ValueKind != JsonValueKind.String)
            {
                return;
            }


            var action = actionProperty.GetString();
            var data = root.TryGetProperty("data", out var dataProperty) && dataProperty.ValueKind == JsonValueKind.Object
                ? dataProperty
                : default;

            switch (action)
            {
                case "session_attached":
                    _attached.TrySetResult();
                    return;


                case "session.updated":
                    // data.error 非空表示本次配置未生效；不阻断转写，只记 stderr。
                    LogIfError(data, "session.update");
                    _configured.TrySetResult();
                    return;

                case "media.configured":
                    LogIfError(data, "media.configure");
                    return;

                case "input.transcript.updated":
                    Publish(MossEventKind.Partial, data, "text", detailKey: null);
                    return;

                case "input.transcript.done":
                    Publish(MossEventKind.Done, data, "text", "turn");
                    return;

                case "input.transcript.revised":
                    Publish(MossEventKind.Revised, data, "text", "turn");
                    return;

                // 语音起止事件不带文本，但它们给出「本轮还没定完稿」的确切信号：
                // 收尾时靠服务端自己报的轮数判断还有几句没拿到终稿，比自己数 Done 可靠。
                case "input.speech.started":
                    _events.Writer.TryWrite(new MossEvent(MossEventKind.SpeechStarted, string.Empty, string.Empty));
                    return;

                case "input.speech.stopped":
                    _events.Writer.TryWrite(new MossEvent(MossEventKind.SpeechStopped, string.Empty, string.Empty));
                    return;

                case "error":
                    HandleError(data);

                    return;

                case "session.closing":
                    _events.Writer.TryWrite(new MossEvent(
                        MossEventKind.Closing,
                        ReadString(data, "reason") ?? string.Empty,
                        string.Empty));
                    return;

                default:
                    // 模型回答、播放回执、委派等事件与本适配器无关。
                    return;
            }
        }
    }

    private void Publish(MossEventKind kind, JsonElement data, string textKey, string? detailKey)
    {
        var text = ReadString(data, textKey) ?? string.Empty;
        var detail = detailKey is null ? string.Empty : ReadString(data, detailKey) ?? string.Empty;
        _events.Writer.TryWrite(new MossEvent(kind, text, detail));
    }

    private static void LogIfError(JsonElement data, string action)
    {
    /// <summary>服务端下发的 error 事件同时写 stderr：主进程只能看到一句面向用户的短句，细节要留在适配器日志。</summary>
        var error = ReadString(data, "error");
        if (!string.IsNullOrEmpty(error))
        {
            Console.Error.WriteLine($"mosslive {action} 未生效：{error}");
        }
    }

    private void HandleError(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("error", out var error)
            || error.ValueKind != JsonValueKind.Object)
        {
            _events.Writer.TryWrite(new MossEvent(MossEventKind.Error, "语音服务返回错误", string.Empty));
            return;
        }

        var code = ReadString(error, "code") ?? string.Empty;
        var message = ReadString(error, "message") ?? string.Empty;

        // 面向用户的短句不得包含配置值或请求头（03 §9 硬性约定 9）。
        var friendly = code switch
        {
            "invalid_public_request" => "请求格式未被语音服务接受",
            "server_error" => "语音服务内部错误",
            _ => string.IsNullOrWhiteSpace(message) ? "语音服务返回错误" : message,
        };

        CompleteAll(new MossUpstreamException(SpeechErrorCode.ProviderInternal, friendly));
        Console.Error.WriteLine($"mosslive 服务端 error 事件 code={code} message={message}");
        _events.Writer.TryWrite(new MossEvent(MossEventKind.Error, friendly, code));
    }

    private static string? ReadString(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>把 WebSocket 握手异常映射到 03 §5.7 的错误码，异常文本不含请求头与密钥。</summary>
    private static MossUpstreamException Translate(WebSocketException ex)
    {
        var status = ex.WebSocketErrorCode == WebSocketError.NotAWebSocket ? TryGetStatusCode(ex) : null;

        if (status is 401 or 403)
        {
            return new MossUpstreamException(SpeechErrorCode.ProviderAuthFailed, "语音服务鉴权失败，请检查密钥");
        }

        return new MossUpstreamException(SpeechErrorCode.ProviderConnectFailed, "无法连接语音服务");
    }

    /// <summary>
    /// 从握手异常里取 HTTP 状态码，用来区分「密钥错」与「真的连不上」。
    /// <para>
    /// .NET 10 实测：握手返回 401 时 <see cref="ClientWebSocket"/> 抛的是
    /// <c>WebSocketException(NotAWebSocket)</c>，<c>InnerException</c> 为 null，状态码只出现在消息文本里。
    /// 早先只按内层 <see cref="HttpRequestException"/> 取值，全部落空，401 于是退化成 1001「无法连接」，
    /// 用户照「检查地址、网络或代理」去查永远查不到真正原因。
    /// 本工程开着 <c>UseSystemResourceKeys</c>，消息还会被裁成资源键，所以文本解析必须兼容两种措辞。
    /// </para>
    /// </summary>
    private static int? TryGetStatusCode(WebSocketException ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException { StatusCode: { } status })
            {
                return (int)status;
            }
        }

        return ParseStatusCodeFromMessage(ex.Message);
    }

    /// <summary>
    /// 从消息文本里取三位数状态码，跳过我方期望的 101。
    /// <para>
    /// 两种已知措辞都要认得，所以不锁死整句，只扫数字 token：
    /// </para>
    /// <list type="bullet">
    /// <item>常规：<c>The server returned status code '401' when status code '101' was expected.</c></item>
    /// <item>裁剪资源键（本工程开着 <c>UseSystemResourceKeys</c>）：<c>net_WebSockets_ConnectStatusExpected, 401, 101</c></item>
    /// </list>
    /// </summary>
    private static int? ParseStatusCodeFromMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return null;
        }

        var index = 0;
        while (index < message.Length)
        {
            if (!char.IsAsciiDigit(message[index]))
            {
                index++;
                continue;
            }

            var start = index;
            while (index < message.Length && char.IsAsciiDigit(message[index]))
            {
                index++;
            }

            // 只收三位数：四位数以上绝不是状态码，也不会被误当成状态码。
            if (index - start == 3
                && int.TryParse(message.AsSpan(start, 3), out var code)
                && code is >= 100 and <= 599
                && code != 101)
            {
                return code;
            }
        }

        return null;
    }
}

/// <summary>上游失败：<see cref="Code"/> 取 03 §5.7 的错误码，<see cref="Message"/> 面向用户且不含配置值。</summary>
internal sealed class MossUpstreamException : Exception
{
    public MossUpstreamException(int code, string message, Exception? inner = null) : base(message, inner) =>
        Code = code;

    public int Code { get; }
}
