using System.Text.Json;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// qwen-realtime serve 会话循环（骨架，05 §3–§6）：stdin 读上行帧 → 校验 → 分发，
/// 下行帧经 <see cref="RealtimeFrameWriter"/> 写 stdout。a-2c4 已接上游建连、音频上行、取消、
/// 上游打断 / 断连收尾与 ToolResult 回送；InputState 只控制上行音频。
/// 协议错误一律 stderr 说明原因后退出码 3（不发 Failed / Closed，05 §3）；stdin EOF 退出码 0。
/// </summary>
internal sealed partial class RealtimeSession
{
    private readonly RealtimeFrameWriter _writer;
    private readonly RealtimeIdMapper _idMapper = new();
    private ProviderConfig? _config;
    private InputLedger? _input;
    private long _outputDropped;
    private QwenUpstreamClient? _client;

    private RealtimeSession(RealtimeFrameWriter writer) => _writer = writer;

    /// <summary>
    /// serve 主入口：发 ProcessState(warming) → 加载配置 → ProcessState(ready) → 读循环。
    /// <paramref name="configPath"/> 非空时文件不存在或损坏即发 ProcessState(unavailable) 退 3；
    /// 为 null 时走离线骨架模式（不建上游连接，音频计数丢弃）。
    /// </summary>
    public static async Task<int> RunAsync(
        Stream stdin, RealtimeFrameWriter writer, string? configPath, CancellationToken ct)
    {
        var session = new RealtimeSession(writer);
        var ctx = RealtimeJsonContext.Default;

        await writer.WriteJsonAsync(
            RealtimeFrameType.ProcessState, new ProcessStatePayload { State = "warming" },
            ctx.ProcessStatePayload, ct).ConfigureAwait(false);

        if (configPath is not null)
        {
            session._config = await LoadConfigAsync(configPath, ct).ConfigureAwait(false);
            if (session._config is null)
            {
                // message 不得含配置值（05 §3）：只给通用原因，不带路径与内容。
                await writer.WriteJsonAsync(
                    RealtimeFrameType.ProcessState,
                    new ProcessStatePayload { State = "unavailable", Message = "配置文件不存在或格式非法" },
                    ctx.ProcessStatePayload, ct).ConfigureAwait(false);
                return 3;
            }
        }

        // configPath 为 null：离线骨架模式，不建上游连接（InputAudio 计数丢弃）。
        await writer.WriteJsonAsync(
            RealtimeFrameType.ProcessState, new ProcessStatePayload { State = "ready" },
            ctx.ProcessStatePayload, ct).ConfigureAwait(false);
        await Console.Error.WriteLineAsync(session._config is null
            ? "qwen-realtime 就绪（离线骨架模式，不建上游连接）"
            : "qwen-realtime 就绪（配置已加载，SessionOpen 时建上游连接）").ConfigureAwait(false);

        return await session.ReadLoopAsync(stdin, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// 读循环（05 §3）：循环 ReadAsync 填满 5 字节头与载荷，一次 read 不等于一帧。
    /// 头部干净 EOF 退 0；截断、超限、反方向帧退 3；未知帧跳过载荷计数，连续 100 退 3。
    /// </summary>
    private async Task<int> ReadLoopAsync(Stream stdin, CancellationToken ct)
    {
        var header = new byte[RealtimeFrameType.HeaderLength];
        var unknownStreak = 0;

        while (!ct.IsCancellationRequested)
        {
            var headerRead = await FillAsync(stdin, header, ct).ConfigureAwait(false);
            if (headerRead == 0)
            {
                await FinishPreviousAsync().ConfigureAwait(false);
                return 0; // 主程序关闭 stdin：干净 EOF。
            }

            if (headerRead < header.Length)
            {
                return await FailAsync($"帧头截断：期望 {header.Length} 字节，实际 {headerRead}").ConfigureAwait(false);
            }

            var headerResult = RealtimeFrameCodec.TryReadHeader(header, out var type, out var payloadLength, out var headerError);
            if (headerResult != RealtimeFrameParseResult.Success)
            {
                // 已填满 5 字节，NeedMoreData 不可能；超限即协议错误，不据此分配内存。
                return await FailAsync(headerError ?? "帧头解析失败").ConfigureAwait(false);
            }

            var payload = payloadLength == 0 ? [] : new byte[payloadLength];
            if (payloadLength > 0
                && await FillAsync(stdin, payload, ct).ConfigureAwait(false) < payloadLength)
            {
                return await FailAsync($"载荷截断：类型 0x{type:X2} 期望 {payloadLength} 字节").ConfigureAwait(false);
            }

            if (!RealtimeFrameType.IsKnown(type))
            {
                unknownStreak++;
                if (unknownStreak >= RealtimeFrameType.MaxConsecutiveUnknownFrames)
                {
                    return await FailAsync($"连续未知帧达到 {unknownStreak}，终止通道").ConfigureAwait(false);
                }

                continue; // 未知类型本身只跳过载荷（05 §3）。
            }

            unknownStreak = 0;
            if ((type & 0xF0) == 0x90)
            {
                return await FailAsync($"stdin 收到下行方向帧 0x{type:X2}，方向非法").ConfigureAwait(false);
            }

            var exit = await DispatchAsync(type, payload, ct).ConfigureAwait(false);
            if (exit != 0)
            {
                return exit;
            }
        }

        return 0;
    }

    /// <summary>按帧类型分发上行帧；返回 0 继续循环，3 协议错误终止。</summary>
    private Task<int> DispatchAsync(byte type, byte[] payload, CancellationToken ct) => type switch
    {
        RealtimeFrameType.SessionOpen => OnSessionOpenAsync(payload, ct),
        RealtimeFrameType.InputAudio => OnInputAudioAsync(payload),
        RealtimeFrameType.InterruptOutput => OnInterruptOutputAsync(payload, ct),
        RealtimeFrameType.SessionClose => OnSessionCloseAsync(payload, ct),
        RealtimeFrameType.InputState => OnInputStateAsync(payload),
        RealtimeFrameType.ToolResult => OnToolResultAsync(payload),
        RealtimeFrameType.Ping => OnPingAsync(ct),
        _ => Task.FromResult(0), // 其余已知上行类型不存在；防御性忽略。
    };

    /// <summary>
    /// 0x10 SessionOpen（05 §4、§6）：版本不匹配回 Failed(2005)+Closed(failed)；
    /// sessionId 非法回 Failed(2008)+Closed(failed)；均继续循环。合法则 Reset 映射、置 Open、发 Ready。
    /// </summary>
    private async Task<int> OnSessionOpenAsync(byte[] payload, CancellationToken ct)
    {
        if (!TryParse(payload, RealtimeJsonContext.Default.SessionOpenPayload, out SessionOpenPayload? open))
        {
            return await FailAsync("SessionOpen 载荷不是合法 JSON").ConfigureAwait(false);
        }

        var ctx = RealtimeJsonContext.Default;
        if (open.ProtocolVersion != RealtimeFrameType.ProtocolVersion)
        {
            await _writer.WriteJsonAsync(RealtimeFrameType.Failed, new FailedPayload
            {
                SessionId = open.SessionId, Code = 2005, Message = "实时协议版本不兼容", Recoverable = false,
            }, ctx.FailedPayload, ct).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = open.SessionId, Reason = "failed", InputDropped = 0, OutputDropped = 0,
            }, ctx.ClosedPayload, ct).ConfigureAwait(false);
            return 0;
        }

        if (!IsValidSessionId(open.SessionId))
        {
            await _writer.WriteJsonAsync(RealtimeFrameType.Failed, new FailedPayload
            {
                SessionId = open.SessionId, Code = 2008, Message = "sessionId 必须为 32 位小写十六进制", Recoverable = false,
            }, ctx.FailedPayload, ct).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = open.SessionId, Reason = "failed", InputDropped = 0, OutputDropped = 0,
            }, ctx.ClosedPayload, ct).ConfigureAwait(false);
            return 0;
        }

        await FinishPreviousAsync().ConfigureAwait(false);
        var input = new InputLedger(open.SessionId);
        _input = input;
        _idMapper.Reset(open.SessionId);
        _outputDropped = 0;
        _outputEnabled = open.OutputEnabledEffective;
        _playbackQueue.Reset(); // 新会话从零计数（旧会话计数已由 Closed 带出）。

        // a-2c4 上游接线（建连 / 音频 / 打断 / 断连 / 工具结果）；b 批接缝：播放与打断清理。
        if (_config is not null)
        {
            try
            {
                _client = new QwenUpstreamClient { Mapper = _idMapper };
                _client.WriteFrameAsync = (t, p) => input.IsOpen ? _writer.WriteAsync(t, p, CancellationToken.None) : Task.CompletedTask;
                StartPlayback();
                _client.OnOutputAudio = pcm =>
                {
                    if (input.IsOpen)
                    {
                        EnqueueOutputAudio(pcm);
                    }
                }; // 7b：本地播放入队（不支持/关闭时内部计数丢弃）。
                // a-2c4：上游打断 → 0x94 OutputInterrupted；b 批在此清本地待播队列。
                _client.OnUpstreamInterrupted = (responseId, turnId) =>
                {
                    if (!input.IsOpen)
                    {
                        return;
                    }

                    InterruptPlayback(); // 7b：清队+代次失效+设备缓冲清空。
                    _ = SafeSendAsync(_writer.WriteJsonAsync(
                        RealtimeFrameType.OutputInterrupted,
                        new OutputInterruptedPayload
                        {
                            SessionId = input.SessionId,
                            ResponseId = responseId,
                            TurnId = turnId,
                            Reason = "upstreamInterrupted",
                        },
                        RealtimeJsonContext.Default.OutputInterruptedPayload, CancellationToken.None));
                };
                var upstream = new QwenConfig(_config.Endpoint, _config.ApiKey, _config.Model, _config.VoiceId, _config.Instructions);
                await _client.ConnectAsync(upstream, ct).ConfigureAwait(false);
                var tools = JsonSerializer.SerializeToElement(open.Tools, ctx.ListRealtimeToolPayload);
                await _client.SendSessionUpdateAsync(open.VoiceId ?? _config.VoiceId, tools, _config.Instructions, ct).ConfigureAwait(false);
                // 建连成功后才接断连回调：建连期间断开由 catch 统一发 Failed(2001)，避免重复终帧。
                _client.OnDisconnected = reason => _ = SafeSendAsync(OnUpstreamDisconnectedAsync(input, reason));
            }
            catch (InvalidOperationException ex)
            {
                await Console.Error.WriteLineAsync("上游建连失败: " + ex.Message).ConfigureAwait(false);
                await FinishPreviousAsync().ConfigureAwait(false);
                await _writer.WriteJsonAsync(RealtimeFrameType.Failed, new FailedPayload
                {
                    SessionId = open.SessionId, Code = 2001, Message = "连接上游实时服务失败", Recoverable = true,
                }, ctx.FailedPayload, ct).ConfigureAwait(false);
                await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
                {
                    SessionId = open.SessionId, Reason = "failed", InputDropped = 0, OutputDropped = 0,
                }, ctx.ClosedPayload, ct).ConfigureAwait(false);
                return 0; // 不发 Ready；留在 Ready 态等待下一次 SessionOpen。
            }
        }
        await _writer.WriteJsonAsync(RealtimeFrameType.Ready, new ReadyPayload
        {
            SessionId = open.SessionId,
            Engine = "qwen-realtime",
            Capabilities = new RealtimeCapabilitiesPayload { InputAudio = true, OutputAudio = true },
        }, ctx.ReadyPayload, ct).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// 0x11 InputAudio（05 §4）：二进制帧，TryParseAudioFrame 校验失败即协议错误退 3。
    /// 只接收当前会话的帧；输入关闭或无上游时逐帧计数丢弃。
    /// </summary>
    private async Task<int> OnInputAudioAsync(byte[] payload)
    {
        var result = RealtimeFrameCodec.TryParseAudioFrame(
            RealtimeFrameType.InputAudio, payload, out var frame, out var error);
        if (result != RealtimeFrameParseResult.Success)
        {
            return await FailAsync(error ?? "InputAudio 载荷非法").ConfigureAwait(false);
        }

        var client = _client;
        _ = GetMatchingInput(frame.SessionId)?.Append(payload.AsSpan(frame.PcmOffset, frame.PcmLength),
            client is null ? null : chunk => client.SendAudioAsync(chunk, CancellationToken.None));

        return 0;
    }

    /// <summary>
    /// 0x14 InterruptOutput（05 §4、§5）：Open 态回 OutputInterrupted(reason=explicitCancel)；
    /// 骨架批无上游回复，turnId 置空串。非 Open 态忽略。
    /// </summary>
    private async Task<int> OnInterruptOutputAsync(byte[] payload, CancellationToken ct)
    {
        if (!TryParse(payload, RealtimeJsonContext.Default.InterruptOutputPayload, out InterruptOutputPayload? interrupt))
        {
            return await FailAsync("InterruptOutput 载荷不是合法 JSON").ConfigureAwait(false);
        }

        if (_input is { IsOpen: true })
        {
            InterruptPlayback(); // 7b：清队+代次失效+设备缓冲清空。
            if (_client is not null)
            {
                _ = SafeSendAsync(_client.SendCancelAsync(CancellationToken.None));
            }
            await _writer.WriteJsonAsync(RealtimeFrameType.OutputInterrupted, new OutputInterruptedPayload
            {
                SessionId = interrupt.SessionId,
                ResponseId = interrupt.ResponseId,
                TurnId = "",
                Reason = "explicitCancel",
            }, RealtimeJsonContext.Default.OutputInterruptedPayload, ct).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// 0x15 SessionClose（05 §4、§6）：Open 态发 Closed(completed) 携丢弃计数，
    /// 计数清零回 Ready 态；非 Open 态忽略。
    /// </summary>
    private async Task<int> OnSessionCloseAsync(byte[] payload, CancellationToken ct)
    {
        if (!TryParse(payload, RealtimeJsonContext.Default.SessionClosePayload, out SessionClosePayload? close))
        {
            return await FailAsync("SessionClose 载荷不是合法 JSON").ConfigureAwait(false);
        }

        if (_input is { } input && input.SessionId == close.SessionId &&
            await input.TrySealAsync().ConfigureAwait(false) is long dropped)
        {
            await ReleaseAsync(input).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = close.SessionId,
                Reason = "completed",
                InputDropped = dropped,
                OutputDropped = TotalOutputDropped,
            }, RealtimeJsonContext.Default.ClosedPayload, ct).ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>0x12 InputState（05 §4）：只切换当前会话的上行 PCM，保持会话和输出开启状态不变。</summary>
    private async Task<int> OnInputStateAsync(byte[] payload)
    {
        if (!TryParse(payload, RealtimeJsonContext.Default.InputStatePayload, out InputStatePayload? state)
            || state.SessionId is null || !IsValidSessionId(state.SessionId))
        {
            return await FailAsync("InputState 载荷或 sessionId 非法").ConfigureAwait(false);
        }

        // DTO 的 bool 缺失时也会得到 false，不能把漏传 enabled 当成停送指令。
        using var doc = JsonDocument.Parse(payload);
        if (!doc.RootElement.TryGetProperty("enabled"u8, out var enabled)
            || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return await FailAsync("InputState 必须包含布尔字段 enabled").ConfigureAwait(false);
        }

        GetMatchingInput(state.SessionId)?.SetInputEnabled(state.Enabled);
        return 0;
    }

    /// <summary>0x18 Ping：回 0x99 Pong 空载荷（05 §4）。首版不做周期保活与超时判死。</summary>
    private async Task<int> OnPingAsync(CancellationToken ct)
    {
        await _writer.WriteAsync(RealtimeFrameType.Pong, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
        return 0;
    }
}
