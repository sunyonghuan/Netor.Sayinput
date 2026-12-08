using System.Text;
using System.Text.Json;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 千问 realtime 事件映射（7a-2b Events 批）：实现主体声明的 <c>MapEvent</c> 接缝，
/// 把上游事件翻译为 realtime 下行帧（05 §4）。字幕增量聚合为快照（Caption 0x93），
/// 下行音频解码后回调 <see cref="OnOutputAudio"/>（播放留 b 批），上游打断回调
/// <see cref="OnUpstreamInterrupted"/>（Session 发 0x94），工具调用发 ToolCall 0x96，
/// 回复结束发 ResponseDone 0x95。帧写出经 <see cref="WriteFrameAsync"/> 回调由 Session 接线，
/// 本文件不依赖 FrameWriter 类型。线程模型：与主体接收循环同线程串行调用，无需并发容器。
/// </summary>
internal sealed partial class QwenUpstreamClient
{
    /// <summary>per-turn 字幕累积状态：增量文本快照 + 下一 seq（同一 turn 从 0 递增，05 §4）。</summary>
    private sealed class CaptionState
    {
        /// <summary>该 turn 的字幕累积快照（千问增量聚合，协议 §4）。</summary>
        public StringBuilder Text { get; } = new();

        /// <summary>下一帧 seq；partial / final 共用同一递增序列。</summary>
        public int NextSeq { get; set; }
    }

    // 字幕状态按本地 turnId 键控；final 后移除，防跨回复累积。
    private readonly Dictionary<string, CaptionState> _captions = new(StringComparer.Ordinal);

    // 最近登记的回复 / 代次：speech_started 的 item_id 属新输入，被打断对象只能取最近登记项。
    private string? _currentResponseId;
    private string? _currentTurnId;

    private int _droppedCaptionCount;

    /// <summary>ID 映射器；由 Session 在接线时赋值。未赋值时字幕 / 工具 / 结束帧丢弃，不伪造 ID。</summary>
    internal RealtimeIdMapper? Mapper { get; set; }

    /// <summary>下行帧写出回调（帧类型, JSON 载荷字节）；由 Session 接线补帧头写 stdout。</summary>
    internal Func<byte, byte[], Task>? WriteFrameAsync { get; set; }

    /// <summary>下行音频出口：Base64 解码后的 24 kHz PCM 批回调；播放与丢弃计数由 Session 处置（b 批）。</summary>
    internal Action<ReadOnlyMemory<byte>>? OnOutputAudio { get; set; }

    /// <summary>上游打断出口（本地 responseId, 本地 turnId）；Session 据此发 0x94 OutputInterrupted。</summary>
    internal Action<string, string>? OnUpstreamInterrupted { get; set; }

    /// <summary>因缺上游归属信息（response_id / item_id）或未接线而丢弃的字幕事件数；不伪造 ID。</summary>
    internal int DroppedCaptionCount => _droppedCaptionCount;

    /// <summary>
    /// 事件映射实现（主体接缝）：只处理已核实的事件；
    /// <c>conversation.item.input_audio_transcription.*</c> 为用户输入转写，不展示，
    /// 与其他未映射事件一并静默忽略。payload 依附本次解析的 JsonDocument，本方法内同步消费完毕。
    /// </summary>
    partial void MapEvent(string eventType, JsonElement payload)
    {
        switch (eventType)
        {
            case "response.audio_transcript.delta":
                MapTranscriptDelta(payload);
                break;
            case "response.audio_transcript.done":
                MapTranscriptDone(payload);
                break;
            case "response.audio.delta":
                MapAudioDelta(payload);
                break;
            case "input_audio_buffer.speech_started":
                MapSpeechStarted();
                break;
            case "response.done":
                MapResponseDone(payload);
                break;
            case "response.function_call_arguments.done":
                MapToolCall(payload);
                break;
            case "error":
                MapError(payload);
                break;
            default:
                // 含 conversation.item.input_audio_transcription.*（用户输入不展示）：静默忽略。
                break;
        }
    }

    /// <summary>字幕增量：登记映射 → 累积快照 → 发 Caption(partial)，text 为累积快照而非增量（协议 §4）。</summary>
    private void MapTranscriptDelta(JsonElement payload)
    {
        if (!TryResolveTurn(payload, out var responseId, out var turnId) || !TryGetSessionId(out var sessionId))
        {
            _droppedCaptionCount++;
            return;
        }

        if (!TryGetString(payload, "delta", out var delta))
        {
            return; // 无增量文本：不发空帧，也不计丢弃（归属信息完整）。
        }

        var state = GetCaptionState(turnId);
        state.Text.Append(delta);
        SendCaption(sessionId, responseId, turnId, state.NextSeq++, "partial", state.Text.ToString());
    }

    /// <summary>字幕终稿：phase=final，text 用上游 transcript；缺失时以累积快照兜底。final 后清理该 turn 状态。</summary>
    private void MapTranscriptDone(JsonElement payload)
    {
        if (!TryResolveTurn(payload, out var responseId, out var turnId) || !TryGetSessionId(out var sessionId))
        {
            _droppedCaptionCount++;
            return;
        }

        var state = GetCaptionState(turnId);
        var text = TryGetString(payload, "transcript", out var transcript) ? transcript : state.Text.ToString();
        SendCaption(sessionId, responseId, turnId, state.NextSeq, "final", text);
        _captions.Remove(turnId);
    }

    /// <summary>下行音频：delta 为 Base64 24 kHz PCM，解码后本批回调；非法 Base64 静默丢弃。</summary>
    private void MapAudioDelta(JsonElement payload)
    {
        if (!TryGetString(payload, "delta", out var base64))
        {
            return;
        }

        byte[] pcm;
        try
        {
            pcm = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return; // 非法 Base64：丢弃该批，不影响连接。
        }

        OnOutputAudio?.Invoke(pcm);
    }

    /// <summary>
    /// 上游打断（服务端 VAD 检出用户开口）：事件 item_id 属新输入，被打断的回复 / 代次
    /// 取最近登记项回调 Session（发 0x94）。后续 response.done(cancelled, turn_detected)
    /// 只发 ResponseDone，不再重复打断通知。
    /// </summary>
    private void MapSpeechStarted()
    {
        if (_currentResponseId is { } responseId && _currentTurnId is { } turnId)
        {
            OnUpstreamInterrupted?.Invoke(responseId, turnId);
        }
    }

    /// <summary>
    /// 回复结束：response.id 对应旧回复，反查本地 responseId 后发 ResponseDone(0x95)，status 透传。
    /// status=cancelled（status_details.reason=turn_detected）为打断终态：0x94 已由
    /// speech_started 发过，此处不重发，只发 ResponseDone。
    /// </summary>
    private void MapResponseDone(JsonElement payload)
    {
        if (Mapper is not { } mapper
            || !TryGetSessionId(out var sessionId)
            || payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("response", out var response)
            || !TryGetString(response, "id", out var upstreamId))
        {
            return;
        }

        // 正常路径命中既有映射；未见过的 ID 幂等登记，保证终帧可达。
        var responseId = mapper.TryGetResponseByUpstream(upstreamId, out var existing)
            ? existing
            : mapper.RegisterResponse(upstreamId);

        // status 透传；上游缺失时以 "unknown" 兜底（协议未枚举取值，按不透明字符串处理）。
        var status = TryGetString(response, "status", out var value) ? value : "unknown";
        SendFrame(RealtimeFrameType.ResponseDone, JsonSerializer.SerializeToUtf8Bytes(
            new ResponseDonePayload { SessionId = sessionId, ResponseId = responseId, Status = status },
            RealtimeJsonContext.Default.ResponseDonePayload));

        if (_currentResponseId == responseId)
        {
            _currentResponseId = null;
            _currentTurnId = null;
        }
    }

    /// <summary>
    /// 工具调用：done 事件携带完整 name / arguments（合法 JSON 对象文本），发 ToolCall(0x96)。
    /// callId 原样保留上游值（缺失时 ResolveCallId 兜底），responseId 走映射，name / arguments 透传。
    /// </summary>
    private void MapToolCall(JsonElement payload)
    {
        if (Mapper is not { } mapper
            || !TryGetSessionId(out var sessionId)
            || !TryGetString(payload, "response_id", out var upstreamId)
            || !TryGetString(payload, "name", out var name)
            || !TryGetString(payload, "arguments", out var arguments))
        {
            return; // 缺必要字段：丢弃，不伪造。
        }

        var responseId = mapper.RegisterResponse(upstreamId);
        TryGetString(payload, "call_id", out var upstreamCallId);
        SendFrame(RealtimeFrameType.ToolCall, JsonSerializer.SerializeToUtf8Bytes(
            new ToolCallPayload
            {
                SessionId = sessionId,
                ResponseId = responseId,
                CallId = RealtimeIdMapper.ResolveCallId(string.IsNullOrEmpty(upstreamCallId) ? null : upstreamCallId),
                Name = name,
                Arguments = arguments,
            },
            RealtimeJsonContext.Default.ToolCallPayload));
    }

    /// <summary>
    /// 上游错误：server_error 视为连接终止，回调 <see cref="OnDisconnected"/>；
    /// invalid_request_error 及其他类型连接保持，只写 stderr（仅 type / code，
    /// 不回显 message，避免携带配置值等敏感内容）。
    /// </summary>
    private void MapError(JsonElement payload)
    {
        var type = "unknown";
        var code = string.Empty;
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("error", out var error)
            && error.ValueKind == JsonValueKind.Object)
        {
            if (TryGetString(error, "type", out var errorType))
            {
                type = errorType;
            }

            if (error.TryGetProperty("code", out var codeProperty)
                && codeProperty.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                code = codeProperty.ToString();
            }
        }

        if (type == "server_error")
        {
            OnDisconnected?.Invoke("上游服务错误");
            return;
        }

        Console.Error.WriteLine("[qwen-realtime] 上游错误 type=" + type + " code=" + code);
    }

    /// <summary>发一帧 Caption(0x93)，载荷经 RealtimeJsonContext 源生成序列化（AOT，AGENTS §6.1）。</summary>
    private void SendCaption(string sessionId, string responseId, string turnId, int seq, string phase, string text)
    {
        SendFrame(RealtimeFrameType.Caption, JsonSerializer.SerializeToUtf8Bytes(
            new CaptionPayload
            {
                SessionId = sessionId,
                ResponseId = responseId,
                TurnId = turnId,
                Seq = seq,
                Phase = phase,
                Text = text,
            },
            RealtimeJsonContext.Default.CaptionPayload));
    }

    /// <summary>
    /// 帧写出：MapEvent 是同步接缝，无法 await，选简单方案 fire-and-forget；
    /// 异常在 <see cref="SafeWriteAsync"/> 内吞掉，防 UnobservedTaskException 崩进程。
    /// 写出失败的断连处置归 Session 的写出通道，不在此重试。
    /// </summary>
    private void SendFrame(byte frameType, byte[] payload)
    {
        if (WriteFrameAsync is { } write)
        {
            _ = SafeWriteAsync(write, frameType, payload);
        }
    }

    /// <summary>fire-and-forget 写出包装：吞全部异常（含取消），仅防未观察任务异常。</summary>
    private static async Task SafeWriteAsync(Func<byte, byte[], Task> write, byte frameType, byte[] payload)
    {
        try
        {
            await write(frameType, payload).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 写出通道故障由 Session 断连路径统一处置；此处只防 Unobserved。
        }
    }

    /// <summary>
    /// 解析字幕归属：response_id / item_id 必须为非空字符串，content_index 缺失按 0；
    /// 经 Mapper 登记（幂等）得本地 responseId / turnId，并刷新最近登记项。
    /// 缺归属信息或未接 Mapper 返回 false，由调用方计丢弃，不伪造 ID。
    /// </summary>
    private bool TryResolveTurn(JsonElement payload, out string responseId, out string turnId)
    {
        responseId = string.Empty;
        turnId = string.Empty;
        if (Mapper is not { } mapper
            || !TryGetString(payload, "response_id", out var upstreamResponseId)
            || !TryGetString(payload, "item_id", out var upstreamItemId))
        {
            return false;
        }

        var contentIndex = 0;
        if (payload.TryGetProperty("content_index", out var indexProperty)
            && indexProperty.ValueKind == JsonValueKind.Number)
        {
            indexProperty.TryGetInt32(out contentIndex);
        }

        responseId = mapper.RegisterResponse(upstreamResponseId);
        turnId = mapper.RegisterTurn(upstreamResponseId, upstreamItemId, contentIndex);
        _currentResponseId = responseId;
        _currentTurnId = turnId;
        return true;
    }

    /// <summary>取本地会话 id（Mapper.SessionId，32 位 hex）；主体 SessionId 是上游会话 id，不可混用。</summary>
    private bool TryGetSessionId(out string sessionId)
    {
        sessionId = Mapper?.SessionId ?? string.Empty;
        return sessionId.Length > 0;
    }

    /// <summary>取（或建）该 turn 的字幕累积状态。</summary>
    private CaptionState GetCaptionState(string turnId)
    {
        if (!_captions.TryGetValue(turnId, out var state))
        {
            state = new CaptionState();
            _captions.Add(turnId, state);
        }

        return state;
    }

    /// <summary>读取非空字符串属性；缺失、非字符串或空串均返回 false。</summary>
    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString()!;
            return value.Length > 0;
        }

        value = string.Empty;
        return false;
    }
}