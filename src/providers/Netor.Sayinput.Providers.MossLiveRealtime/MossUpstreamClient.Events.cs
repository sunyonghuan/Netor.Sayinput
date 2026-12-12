using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// <see cref="MossUpstreamClient"/> 事件映射分部（8a-2b）：实现主体预留的 <c>MapEvent</c> 接缝，
/// 把 MOSS 上游事件翻译为 realtime 双工协议下行帧（05 §4）：字幕、音频上下文配对、打断、
/// 工具调用（按 call_id 去重）与回复终态；input.transcript.* 用户输入回显一律过滤，未映射事件忽略。
/// 帧写出 fire-and-forget 吞异常，不打断接收循环；本分部只配对转发音频与回调，不做播放。
/// 所有回调均在接收循环线程同步触发，字段不加锁（与 <see cref="RealtimeIdMapper"/> 同一线程语义）。
/// </summary>
internal sealed partial class MossUpstreamClient
{
    /// <summary>音频上下文配对结果：本地 responseId / turnId、上游 chunk_id（Int64）与上游原始 run_id / turn_id（回执须用原始 ID）。</summary>
    private readonly record struct AudioContext(string ResponseId, string TurnId, long ChunkId, string UpstreamRunId, string UpstreamTurnId);

    /// <summary>字幕序号：按本地 turnId 从 0 递增（05 §4 seq per-turn）。</summary>
    private readonly Dictionary<string, int> _captionSeq = new(StringComparer.Ordinal);

    /// <summary>已上送的调用标识：function_call_arguments.done 与 response.done.output[] 按 call_id 去重。</summary>
    private readonly HashSet<string> _seenCallIds = new(StringComparer.Ordinal);

    /// <summary>待配对音频上下文：response.audio.context 存入，下一条二进制 PCM 消费一次。</summary>
    private AudioContext? _pendingAudioContext;

    private bool _binaryAudioWired;

    /// <summary>ID 映射器（主体未定义，由本分部提供）：会话侧注入；null 时事件映射静默跳过。</summary>
    internal RealtimeIdMapper? Mapper { get; set; }

    /// <summary>主程序 SessionOpen 传入的本地 32 位十六进制会话 id；下行帧 sessionId 一律用它（协议 §2），不用上游 session_attached 的 id。</summary>
    internal string? LocalSessionId { get; set; }

    /// <summary>下行帧写出口（类型 + 完整载荷字节）：会话侧接 RealtimeFrameWriter；null 时不发帧。</summary>
    internal Func<byte, byte[], Task>? WriteFrameAsync { get; set; }

    /// <summary>上游要求立即停止播放：参数为 (本地 responseId, 本地 turnId, 上游 runId, 上游 turnId)；播放清理留 b 批。</summary>
    internal Action<string, string, string, string>? OnUpstreamInterrupted { get; set; }

    /// <summary>带归属的下行音频出口：(PCM, 本地 responseId, 本地 turnId, chunkId, 上游 runId, 上游 turnId)。PCM 内存依附接收缓冲，回调内须同步消费或拷贝；经 <see cref="WireBinaryAudioPairing"/> 接到主体 OnBinaryAudio。</summary>
    internal Action<ReadOnlyMemory<byte>, string, string, long, string, string>? OnOutputAudioWithContext { get; set; }

    /// <summary>上游标记一段音频发完：参数为 (本地 responseId, 本地 turnId, 上游 runId, 上游 turnId)；整段播完判定留 b 批。</summary>
    internal Action<string, string, string, string>? OnAudioDone { get; set; }

    /// <summary>字幕丢弃计数：run_id / turn_id 缺一或缺 text（归属歧义不伪造 ID，05 §4）。</summary>
    internal long CaptionDroppedCount { get; private set; }

    /// <summary>无上下文音频丢弃计数：二进制 PCM 到达时无待配对上下文。</summary>
    internal long AudioWithoutContextDroppedCount { get; private set; }

    /// <summary>订阅主体二进制音频出口做上下文配对（幂等）；多播追加，不覆盖既有 OnBinaryAudio 订阅者。</summary>
    internal void WireBinaryAudioPairing()
    {
        if (_binaryAudioWired)
        {
            return;
        }
        _binaryAudioWired = true;
        OnBinaryAudio += HandleBinaryAudioWithContext;
    }

    /// <summary>会话重开时清空本分部状态：字幕序号、call_id 去重、待配对上下文与丢弃计数。Mapper.Reset 由会话侧另行调用。</summary>
    internal void ResetEventState()
    {
        _captionSeq.Clear();
        _seenCallIds.Clear();
        _pendingAudioContext = null;
        CaptionDroppedCount = 0;
        AudioWithoutContextDroppedCount = 0;
    }

    /// <summary>事件映射入口（主体 HandleTextMessage 在 using document 内同步调用）：按 type 分发，未映射事件忽略。</summary>
    partial void MapEvent(string eventType, JsonElement payload)
    {
        if (eventType.StartsWith("input.transcript.", StringComparison.Ordinal))
        {
            return; // 用户输入转写回显：不属于输出，过滤。
        }

        switch (eventType)
        {
            case "output.transcript.updated": MapCaption(payload, "partial"); break;
            case "output.transcript.done": MapCaption(payload, "final"); break;
            case "response.audio.context": MapAudioContext(payload); break;
            case "response.audio.done": MapAudioDone(payload); break;
            case "response.audio.stop":
            case "response.interrupted": MapInterrupted(payload); break;
            case "response.function_call_arguments.done": MapFunctionCall(payload); break;
            case "response.done":
            case "response.ended": MapResponseDone(payload); break; // 1c 实测终态事件为 response.ended，兼容 response.done。
            default: break; // 未映射事件忽略。
        }
    }

    /// <summary>字幕映射：data.text 为整段快照直接透传；run_id / turn_id 缺一丢弃计数；seq 按本地 turn 从 0 递增。</summary>
    private void MapCaption(JsonElement payload, string phase)
    {
        var data = GetData(payload);
        var runId = GetString(data, "run_id");
        var upstreamTurnId = GetString(data, "turn_id");
        if (runId.Length == 0 || upstreamTurnId.Length == 0 || !TryGetString(data, "text", out var text))
        {
            CaptionDroppedCount++; // 归属歧义或缺文本：丢弃，不伪造 ID（05 §4）。
            return;
        }

        var mapper = Mapper;
        if (mapper is null)
        {
            return;
        }

        var turnId = mapper.RegisterTurn(runId, upstreamTurnId)!; // 双标识均非空，必得本地 turnId。
        var responseId = EnsureResponse(mapper, turnId);
        var seq = _captionSeq.TryGetValue(turnId, out var current) ? current : 0;
        _captionSeq[turnId] = seq + 1;
        SendFrame(RealtimeFrameType.Caption, new CaptionPayload
        {
            SessionId = LocalSessionId ?? string.Empty,
            ResponseId = responseId,
            TurnId = turnId,
            Seq = seq,
            Phase = phase,
            Text = text,
        }, RealtimeJsonContext.Default.CaptionPayload);
    }

    /// <summary>音频上下文：data.run_id / turn_id / chunk_id 齐全时解析为本地归属并存入待配对字段；不完整则清空。</summary>
    private void MapAudioContext(JsonElement payload)
    {
        var data = GetData(payload);
        var runId = GetString(data, "run_id");
        var upstreamTurnId = GetString(data, "turn_id");
        if (runId.Length == 0 || upstreamTurnId.Length == 0
            || !data.TryGetProperty("chunk_id", out var chunk))
        {
            _pendingAudioContext = null; // 上下文不完整：后续无主音频按丢弃计数。
            return;
        }

        // chunk_id 实测为字符串（"1"…"80"），兼容整数形态；按 ValueKind 分支解析，避免 TryGetInt64 对 String 抛异常。
        long chunkId;
        bool parsed;
        switch (chunk.ValueKind)
        {
            case JsonValueKind.Number:
                parsed = chunk.TryGetInt64(out chunkId);
                break;
            case JsonValueKind.String:
                parsed = long.TryParse(chunk.GetString(), out chunkId);
                break;
            default:
                parsed = false;
                chunkId = 0;
                break;
        }

        if (!parsed)
        {
            _pendingAudioContext = null; // chunk_id 无法解析：按上下文不完整处理。
            return;
        }

        var mapper = Mapper;
        if (mapper is null)
        {
            return;
        }

        var turnId = mapper.RegisterTurn(runId, upstreamTurnId)!;
        _pendingAudioContext = new AudioContext(EnsureResponse(mapper, turnId), turnId, chunkId, runId, upstreamTurnId);
    }

    /// <summary>主体二进制音频回调：消费一次待配对上下文并转发；无上下文丢弃计数。内存依附接收缓冲，须同步消费。</summary>
    private void HandleBinaryAudioWithContext(ReadOnlyMemory<byte> pcm)
    {
        var context = _pendingAudioContext;
        _pendingAudioContext = null; // 一条上下文只配对下一条二进制 PCM。
        if (context is null)
        {
            AudioWithoutContextDroppedCount++;
            return;
        }

        OnOutputAudioWithContext?.Invoke(pcm, context.Value.ResponseId, context.Value.TurnId, context.Value.ChunkId, context.Value.UpstreamRunId, context.Value.UpstreamTurnId);
    }

    /// <summary>response.audio.done：标记该 run/turn 音频发完，回调 OnAudioDone（整段播完判定留 b 批）。</summary>
    private void MapAudioDone(JsonElement payload)
    {
        var data = GetData(payload);
        if (!TryResolveExistingTurn(data, out var responseId, out var turnId))
        {
            return; // 未登记归属：无法定位输出，忽略。
        }

        _pendingAudioContext = null;
        OnAudioDone?.Invoke(responseId, turnId, GetString(data, "run_id"), GetString(data, "turn_id"));
    }

    /// <summary>response.audio.stop / response.interrupted：要求立即停指定 run/turn 播放，response 归属由 mapper 反查。</summary>
    private void MapInterrupted(JsonElement payload)
    {
        var data = GetData(payload);
        if (!TryResolveExistingTurn(data, out var responseId, out var turnId))
        {
            return;
        }

        _pendingAudioContext = null; // 打断后迟到音频无主，按丢弃计数。
        OnUpstreamInterrupted?.Invoke(responseId, turnId, GetString(data, "run_id"), GetString(data, "turn_id"));
    }

    /// <summary>response.function_call_arguments.done：data 含 response_id / call_id / name / arguments，按 call_id 去重后发 ToolCall。</summary>
    private void MapFunctionCall(JsonElement payload)
    {
        var data = GetData(payload);
        var responseId = ResolveToolResponseId(data);
        var name = GetString(data, "name");
        if (responseId is null || name.Length == 0)
        {
            return; // 无法归属或缺工具名：丢弃，不进去重集合。
        }

        var callId = RealtimeIdMapper.NormalizeCallId(GetString(data, "call_id"));
        if (!_seenCallIds.Add(callId))
        {
            return; // response.done.output[] 可能重复同一调用。
        }

        SendToolCall(responseId, callId, name, GetArguments(data));
    }

    /// <summary>response.done / response.ended：先按 call_id 去重补发 output[] 中未见过的 function_call，再发 ResponseDone 终态帧。</summary>
    private void MapResponseDone(JsonElement payload)
    {
        var data = GetData(payload);
        var response = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("response", out var r)
            ? r : default;
        var responseId = ResolveToolResponseId(data);
        if (responseId is null)
        {
            var upstreamId = GetString(response, "id");
            responseId = upstreamId.Length > 0 ? upstreamId : null; // 无 run/turn 归属时透传上游 response.id。
        }
        if (responseId is null)
        {
            return; // 无法归属：不发终态帧。
        }

        if (response.ValueKind == JsonValueKind.Object
            && response.TryGetProperty("output", out var output)
            && output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || GetString(item, "type") != "function_call")
                {
                    continue;
                }
                var name = GetString(item, "name");
                if (name.Length == 0)
                {
                    continue;
                }
                var callId = RealtimeIdMapper.NormalizeCallId(GetString(item, "call_id"));
                if (!_seenCallIds.Add(callId))
                {
                    continue; // 与 arguments.done 重复：按 call_id 去重。
                }
                SendToolCall(responseId, callId, name, GetArguments(item));
            }
        }

        // response.ended 形态（1c 实测）：data 无 response 对象，归属由 ResolveToolResponseId 按 run_id / turn_id 解析，
        // status 在 data 顶层；response.done 路径仍读 data.response.status，保持不变。
        var status = response.ValueKind == JsonValueKind.Object
            ? GetString(response, "status")
            : GetString(data, "status");
        SendFrame(RealtimeFrameType.ResponseDone, new ResponseDonePayload
        {
            SessionId = LocalSessionId ?? string.Empty,
            ResponseId = responseId,
            Status = status.Length > 0 ? status : "completed",
        }, RealtimeJsonContext.Default.ResponseDonePayload);
    }

    /// <summary>发一帧 ToolCall（0x96）：arguments 为合法 JSON 对象文本（字符串承载）。</summary>
    private void SendToolCall(string responseId, string callId, string name, string arguments)
    {
        SendFrame(RealtimeFrameType.ToolCall, new ToolCallPayload
        {
            SessionId = LocalSessionId ?? string.Empty,
            ResponseId = responseId,
            CallId = callId,
            Name = name,
            Arguments = arguments,
        }, RealtimeJsonContext.Default.ToolCallPayload);
    }

    /// <summary>工具事件的 response 归属：优先 data.run_id / turn_id 经 mapper 解析为本地 responseId；缺失时透传上游 data.response_id（映射器无该侧反查）。</summary>
    private string? ResolveToolResponseId(JsonElement data)
    {
        var mapper = Mapper;
        var runId = GetString(data, "run_id");
        var upstreamTurnId = GetString(data, "turn_id");
        if (mapper is not null && (runId.Length > 0 || upstreamTurnId.Length > 0))
        {
            var turnId = mapper.RegisterTurn(runId, upstreamTurnId);
            if (turnId is not null)
            {
                return EnsureResponse(mapper, turnId);
            }
        }

        var responseId = GetString(data, "response_id");
        return responseId.Length > 0 ? responseId : null;
    }

    /// <summary>按上游 run_id / turn_id 反查已登记的本地 (responseId, turnId)；只查不登记，查不到返回 false。</summary>
    private bool TryResolveExistingTurn(JsonElement data, out string responseId, out string turnId)
    {
        responseId = string.Empty;
        turnId = string.Empty;
        var mapper = Mapper;
        if (mapper is null)
        {
            return false;
        }

        var runId = GetString(data, "run_id");
        var upstreamTurnId = GetString(data, "turn_id");
        var found = runId.Length > 0 && mapper.TryGetTurnByRun(runId, out turnId!);
        if (!found)
        {
            found = upstreamTurnId.Length > 0 && mapper.TryGetTurnByUpstreamTurn(upstreamTurnId, out turnId!);
        }
        if (!found)
        {
            turnId = string.Empty;
            return false;
        }

        return mapper.TryGetResponse(turnId, out responseId!);
    }

    /// <summary>取 turn 所属 responseId；未登记时分配新 responseId 并登记（MOSS 无 response 概念，归属由适配层维护）。</summary>
    private static string EnsureResponse(RealtimeIdMapper mapper, string turnId)
    {
        if (mapper.TryGetResponse(turnId, out var responseId))
        {
            return responseId;
        }

        responseId = mapper.NewResponseId();
        mapper.RegisterResponseForTurn(turnId, responseId);
        return responseId;
    }

    /// <summary>取事件的 data 对象；缺失或非对象时返回 default（各读取助手对 Undefined 安全）。</summary>
    private static JsonElement GetData(JsonElement payload)
        => payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object ? data : default;

    /// <summary>读对象字符串属性；缺失、非对象或非字符串返回空串。</summary>
    private static string GetString(JsonElement obj, string name)
        => TryGetString(obj, name, out var value) ? value : string.Empty;

    /// <summary>读对象字符串属性；成功返回 true（值可为空串），缺失或类型不符返回 false。</summary>
    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var property)
            && property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString()!;
            return true;
        }
        value = string.Empty;
        return false;
    }

    /// <summary>读 arguments：字符串原样承载；对象取原始 JSON 文本；缺失或类型不符回 "{}"（05 §4 须为 JSON 对象文本）。</summary>
    private static string GetArguments(JsonElement obj)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty("arguments", out var args))
        {
            if (args.ValueKind == JsonValueKind.String)
            {
                return args.GetString() ?? "{}";
            }
            if (args.ValueKind == JsonValueKind.Object)
            {
                return args.GetRawText();
            }
        }
        return "{}";
    }

    /// <summary>源生成序列化后 fire-and-forget 写出一帧；未接 WriteFrameAsync 时不发（骨架期计数丢弃语义）。</summary>
    private void SendFrame<T>(byte type, T payload, JsonTypeInfo<T> typeInfo)
    {
        var write = WriteFrameAsync;
        if (write is null)
        {
            return;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        _ = WriteSwallowAsync(write, type, bytes);
    }

    /// <summary>异步写帧并吞掉全部异常（同 Qwen 侧）：写失败只丢该帧，不回抛接收循环。</summary>
    private static async Task WriteSwallowAsync(Func<byte, byte[], Task> write, byte type, byte[] bytes)
    {
        try
        {
            await write(type, bytes).ConfigureAwait(false);
        }
        catch
        {
            // fire-and-forget：管道关闭等写失败不影响上游接收。
        }
    }
}