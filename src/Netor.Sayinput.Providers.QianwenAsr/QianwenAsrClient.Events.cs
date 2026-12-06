using System.Net.WebSockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>上游事件种类。服务端只下发转写文本，没有音频。</summary>
internal enum QianwenEventKind
{
    /// <summary><c>result-generated</c> 且 <c>sentence_end=false</c>：该句到目前为止的完整快照。</summary>
    Partial,

    /// <summary><c>result-generated</c> 且 <c>sentence_end=true</c>：该句最终文本。</summary>
    Final,

    /// <summary><c>task-finished</c>：本次任务已收尾，不会再有新句子。</summary>
    Finished,

    /// <summary><c>task-failed</c> 或读循环异常。</summary>
    Error,

    /// <summary>WebSocket 已断开。</summary>
    Disconnected,
}

/// <summary>
/// 上游事件。<see cref="SegmentId"/> 为服务端的 <c>sentence_id</c>，
/// <see cref="Text"/> 为转写文本，<see cref="Detail"/> 为错误码或原因。
/// </summary>
internal readonly record struct QianwenEvent(QianwenEventKind Kind, int SegmentId, string Text, string Detail);

/// <summary>
/// <see cref="QianwenAsrClient"/> 的下行部分：收帧、解析服务端事件、映射错误码。
/// 拆出是为了控制单文件长度（AGENTS.md §6.1 的 400 行约定）。
/// </summary>
internal sealed partial class QianwenAsrClient
{
    /// <summary>
    /// 下行读循环。服务端只发文本帧（判定、转写、失败），连接断开时把错误广播给握手等待方。
    /// </summary>
    /// <remarks>
    /// 一条消息可能分多片下发，必须累积到 <c>EndOfMessage</c> 再解析：
    /// 按帧解析会把长句截成半截 JSON，表现就是「某些句子丢了」。
    /// </remarks>
    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream(buffer.Length * 2);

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
                    await Console.Error.WriteLineAsync("qianwen-asr 服务端关闭连接：" + closeDetail)
                        .ConfigureAwait(false);
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    // 服务端不下发音频；非文本帧直接忽略。
                    continue;
                }

                message.Write(buffer, 0, result.Count);

                if (message.Length > SpeechFrameType.MaxFrameLength)
                {
                    // 超上限：丢弃整条，避免分片无限堆积。
                    await Console.Error.WriteLineAsync("qianwen-asr 单条下行报文超过上限，已丢弃")
                        .ConfigureAwait(false);
                    message.SetLength(0);
                    continue;
                }

                if (!result.EndOfMessage)
                {
                    continue;
                }

                Dispatch(message.GetBuffer().AsSpan(0, (int)message.Length));
                message.SetLength(0);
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
            await Console.Error.WriteLineAsync("qianwen-asr 下行读取中断：" + ex.Message).ConfigureAwait(false);
            _events.Writer.TryWrite(new QianwenEvent(QianwenEventKind.Error, -1, string.Empty, ex.Message));
        }
        finally
        {
            var text = string.IsNullOrWhiteSpace(closeDetail)
                ? "语音服务已断开"
                : "语音服务已断开（" + closeDetail + "）";
            FailStart(BuildDisconnect(closeStatus, text));
            _events.Writer.TryWrite(new QianwenEvent(QianwenEventKind.Disconnected, -1, string.Empty, string.Empty));
            _events.Writer.TryComplete();
        }
    }

    /// <summary>
    /// 断线异常的错误码：鉴权失败在 WebSocket 层表现为 401/403 握手拒绝；
    /// 其余断线归 <see cref="SpeechErrorCode.UpstreamClosed"/>，让主进程提示可重试。
    /// </summary>
    private static QianwenUpstreamException BuildDisconnect(WebSocketCloseStatus? status, string message) =>
        status == WebSocketCloseStatus.PolicyViolation
            ? new QianwenUpstreamException(SpeechErrorCode.ProviderAuthFailed, message)
            : new QianwenUpstreamException(SpeechErrorCode.UpstreamClosed, message);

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

    /// <summary>
    /// 解析一条服务端事件。报文形如
    /// <c>{"header":{"event":"result-generated"},"payload":{"output":{"sentence":{...}}}}</c>。
    /// 只关心 <c>task-started</c> / <c>result-generated</c> / <c>task-finished</c> / <c>task-failed</c>。
    /// </summary>
    private void Dispatch(ReadOnlySpan<byte> json)
    {
        if (UpstreamTrace.Enabled)
        {
            Console.Error.WriteLine("qianwen-asr <- " + System.Text.Encoding.UTF8.GetString(json));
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
                || !root.TryGetProperty("header", out var header)
                || header.ValueKind != JsonValueKind.Object
                || !header.TryGetProperty("event", out var eventProperty)
                || eventProperty.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var payload = root.TryGetProperty("payload", out var payloadProperty)
                && payloadProperty.ValueKind == JsonValueKind.Object
                    ? payloadProperty
                    : default;

            switch (eventProperty.GetString())
            {
                case "task-started":
                    _started.TrySetResult();
                    return;

                case "result-generated":
                    PublishSentence(payload);
                    return;

                case "task-finished":
                    _events.Writer.TryWrite(new QianwenEvent(QianwenEventKind.Finished, -1, string.Empty, string.Empty));
                    return;

                case "task-failed":
                    HandleFailure(header, payload);
                    return;

                default:
                    // 服务端可能新增其它事件；本适配器只认上面四种，其余忽略。
                    return;
            }
        }
    }

    /// <summary>
    /// 取 <c>payload.output.sentence</c>：<c>sentence_end</c> 决定发 Partial 还是 Final。
    /// <para>
    /// <c>output.type</c> 为 <c>error</c> 时说明服务端在任务进行中拒绝了这次请求。
    /// 这种错误不会走 <c>task-failed</c>，而是逐帧伪装成 <c>result-generated</c>，
    /// 早先只找 <c>output.sentence</c>，找不到就静默 return——真实原因被吞掉，
    /// 会话空转到超时，上层只能看到「一句都没识别出来」，面板报「这句没听清」。
    /// 实测 <c>qwen3-asr-flash-realtime</c>（OpenAI Realtime 协议）被误配到本接口时，
    /// 每个音频帧都回 <c>invalid_value</c>，用户照「靠近麦克风」去排查永远查不到。
    /// </para>
    /// </summary>
    private void PublishSentence(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("output", out var output)
            || output.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (ReadString(output, "type") == "error")
        {
            PublishInlineError(output);
            return;
        }

        if (!output.TryGetProperty("sentence", out var sentence)
            || sentence.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var text = ReadString(sentence, "text") ?? string.Empty;
        if (text.Length == 0)
        {
            // 心跳包与静音片段没有文本，直接跳过，避免界面上出现空帧。
            return;
        }

        var segmentId = ReadInt(sentence, "sentence_id") ?? 0;
        var kind = ReadBool(sentence, "sentence_end") == true ? QianwenEventKind.Final : QianwenEventKind.Partial;

        _events.Writer.TryWrite(new QianwenEvent(kind, segmentId, text, string.Empty));
    }

    /// <summary>
    /// 任务进行中夹在 <c>result-generated</c> 里的错误：<c>output.error</c> 给出
    /// <c>type</c> / <c>code</c> / <c>param</c> / <c>message</c>。
    /// 只上报一次：同一原因会逐帧重复，重复抛只会把日志和界面刷满。
    /// </summary>
    private void PublishInlineError(JsonElement output)
    {
        // 已经因为别的原因失败过就不再覆盖：第一个原因通常最接近真相。
        if (Interlocked.Exchange(ref _inlineErrorReported, 1) != 0)
        {
            return;
        }

        var error = output.TryGetProperty("error", out var errorProperty)
            && errorProperty.ValueKind == JsonValueKind.Object
                ? errorProperty
                : default;

        var code = ReadString(error, "code") ?? string.Empty;
        var param = ReadString(error, "param") ?? string.Empty;
        var detail = ReadString(error, "message") ?? string.Empty;

        var friendly = code switch
        {
            "invalid_value" => string.IsNullOrWhiteSpace(param)
                ? "识别参数未被语音服务接受，请改用推荐模型后重试"
                : $"识别参数 {param} 未被语音服务接受，请改用推荐模型后重试",
            "invalid_request_error" => "语音服务不接受本次识别请求，请检查模型 ID 与参数",
            "model_not_found" or "ModelNotFound" => "模型 ID 不可用，请改用推荐模型后重试",
            _ => string.IsNullOrWhiteSpace(detail) ? "语音服务在识别过程中返回错误" : detail,
        };

        // 诊断信息只进 stderr（不含密钥与请求头），界面与主进程日志用上面的友好短句。
        Console.Error.WriteLine(
            $"qianwen-asr 识别过程出错 code={code} param={param} message={detail}");

        _events.Writer.TryWrite(new QianwenEvent(QianwenEventKind.Error, -1, friendly, code));
    }

    private void HandleFailure(JsonElement header, JsonElement payload)
    {
        // 服务端 task-failed 的形状与文档示例不一致：错误码常放在 payload 里，
        // 而且类型可能是数字（如 1007）而不是字符串。早先只查 header.error_code，
        // 一律取到空串，于是落到 ProviderInternal 且文案退成原始 message——
        // 用户看到的是英文原文，退出码却按“可重试的网络故障”给出，排查方向完全错。
        var code = ReadScalarAsString(header, "error_code")
            ?? ReadScalarAsString(payload, "code")
            ?? ReadScalarAsString(payload, "error_code")
            ?? string.Empty;

        var detail = ReadString(header, "error_message")
            ?? ReadString(payload, "message")
            ?? ReadString(payload, "error_message")
            ?? string.Empty;

        // 面向用户的短句不得包含配置值或请求头（03 §9 硬性约定 9）。
        var friendly = code switch
        {
            "InvalidApiKey" or "Unauthorized" => "语音服务鉴权失败，请检查 API Key",
            "ModelNotFound" or "ModelNotSupport" or "1007" or "ModelUnavailable"
                => "模型 ID 不可用，请改用推荐模型后重试",
            "Throttling" or "Throttling.RateQuota" => "语音服务限流，请稍后重试",
            "InvalidParameter" or "1008" => "识别参数未被语音服务接受",
            _ => string.IsNullOrWhiteSpace(detail) ? "语音服务返回错误" : detail,
        };

        // 模型/参数类错误归配置无效（不可重试，改配置才行）；其余仍算供应商内部错误。
        // 早先一律归 ProviderInternal，退出码落到 4（网络失败），测试连接把模型选错报成网络问题。
        var errorCode = IsConfigError(code) ? SpeechErrorCode.ProviderConfigInvalid : SpeechErrorCode.ProviderInternal;

        Console.Error.WriteLine($"qianwen-asr 服务端 task-failed code={code} message={detail}");
        FailStart(new QianwenUpstreamException(errorCode, friendly));
        _events.Writer.TryWrite(new QianwenEvent(QianwenEventKind.Error, -1, friendly, code));
    }

    /// <summary>服务端错误码里哪些属于「改配置才能好」，而不是「稍后重试可能好」。</summary>
    private static bool IsConfigError(string code) => code is
        "ModelNotFound" or "ModelNotSupport" or "ModelUnavailable"
        or "InvalidParameter" or "1007" or "1008";

    private static string? ReadString(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>
    /// 取标量并转成字符串：服务端错误码有时是数字有时是字符串，两种都收。
    /// 只收数字与字符串，不收对象与数组（那两类需要单独解析，强转只会得到无意义的类型名）。
    /// </summary>
    private static string? ReadScalarAsString(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static int? ReadInt(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }

    private static bool? ReadBool(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetString(), out var parsed) => parsed,
            _ => null,
        };
    }

    /// <summary>把 WebSocket 握手异常映射到 03 §5.7 的错误码，异常文本不含请求头与密钥。</summary>
    private static QianwenUpstreamException Translate(WebSocketException ex)
    {
        var status = ex.WebSocketErrorCode == WebSocketError.NotAWebSocket ? TryGetStatusCode(ex) : null;

        if (status is 401 or 403)
        {
            return new QianwenUpstreamException(SpeechErrorCode.ProviderAuthFailed, "语音服务鉴权失败，请检查 API Key");
        }

        if (status is 404)
        {
            return new QianwenUpstreamException(
                SpeechErrorCode.ProviderConfigInvalid,
                "服务地址不存在，请检查地址是否为实时识别 WebSocket 地址");
        }

        return new QianwenUpstreamException(SpeechErrorCode.ProviderConnectFailed, "无法连接语音服务");
    }

    /// <summary>
    /// 从握手异常里取 HTTP 状态码，用来区分「密钥错」与「真的连不上」。
    /// <para>
    /// .NET 10 实测：握手返回 401 时 <see cref="ClientWebSocket"/> 抛的是
    /// <c>WebSocketException(NotAWebSocket)</c>，<c>InnerException</c> 为 null，状态码只出现在消息文本里。
    /// 早先只按内层 <see cref="HttpRequestException"/> 取值，全部落空，401 于是退化成 1001「无法连接」，
    /// 用户照「检查地址、网络或代理」去查永远查不到真正原因（密钥漏了 <c>sk-ws-</c> 前缀就是这样被拖了一轮）。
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
internal sealed class QianwenUpstreamException : Exception
{
    public QianwenUpstreamException(int code, string message, Exception? inner = null) : base(message, inner) =>
        Code = code;

    public int Code { get; }
}
