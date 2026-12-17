using System.Text.Json;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// qwen-realtime serve 会话循环（骨架，05 §3–§6）：stdin 读上行帧 → 校验 → 分发，
/// 下行帧经 <see cref="RealtimeFrameWriter"/> 写 stdout。a-2c4 已接上游建连、音频上行、取消、
/// 上游打断 / 断连收尾与 ToolResult 回送；下行音频播放与 InputState 接线留 b 批。
/// 协议错误一律 stderr 说明原因后退出码 3（不发 Failed / Closed，05 §3）；stdin EOF 退出码 0。
/// </summary>
internal sealed partial class RealtimeSession
{
    /// <summary>会话状态：Ready = 进程就绪但无会话；Open = SessionOpen 已受理。</summary>
    private enum SessionState
    {
        /// <summary>进程 ready，等待 SessionOpen；此态 InputAudio 直接丢弃。</summary>
        Ready,

        /// <summary>会话已开启，可受理音频与控制帧。</summary>
        Open,
    }

    private readonly RealtimeFrameWriter _writer;
    private readonly RealtimeIdMapper _idMapper = new();
    private ProviderConfig? _config;
    private SessionState _state = SessionState.Ready;
    private long _inputDropped;
    private long _outputDropped;

    /// <summary>上行合块大小：5 × 640 B = 3200 B，即 16 kHz PCM16 单声道 100 ms，与官方建议的上行片长一致。</summary>
    private const int UplinkChunkBytes = 3200;

    /// <summary>上行合块缓冲：IPC 仍是 640 B/20 ms 帧，这里累积到 3200 B 再整块上送，避免每 20 ms 一个 WebSocket 消息拉长上游 VAD 端点判定。</summary>
    private byte[] _uplinkBuffer = new byte[UplinkChunkBytes];

    /// <summary>合块缓冲已填字节数。</summary>
    private int _uplinkFilled;
    private QwenUpstreamClient? _client;
    /// <summary>当前会话标识：SessionOpen 合法路径赋值，供上游异步回调组下行帧使用。</summary>
    private string _sessionId = "";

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
                await CloseUpstreamAsync().ConfigureAwait(false);
                await StopPlaybackAsync().ConfigureAwait(false);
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
        RealtimeFrameType.InputState => OnSeamFrameAsync(type, payload),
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

        _idMapper.Reset(open.SessionId);
        _sessionId = open.SessionId;
        _state = SessionState.Open;
        _inputDropped = 0;
        _outputDropped = 0;
        _outputEnabled = open.OutputEnabledEffective;
        _playbackQueue.Reset(); // 新会话从零计数（旧会话计数已由 Closed 带出）。

        // a-2c4 上游接线（建连 / 音频 / 打断 / 断连 / 工具结果）；b 批接缝：播放与打断清理。
        if (_config is not null)
        {
            try
            {
                _client = new QwenUpstreamClient { Mapper = _idMapper };
                _client.WriteFrameAsync = (t, p) => _writer.WriteAsync(t, p, CancellationToken.None);
                StartPlayback();
                _client.OnOutputAudio = EnqueueOutputAudio; // 7b：本地播放入队（不支持/关闭时内部计数丢弃）。
                // a-2c4：上游打断 → 0x94 OutputInterrupted；b 批在此清本地待播队列。
                _client.OnUpstreamInterrupted = (responseId, turnId) =>
                {
                    InterruptPlayback(); // 7b：清队+代次失效+设备缓冲清空。
                    _ = SafeSendAsync(_writer.WriteJsonAsync(
                        RealtimeFrameType.OutputInterrupted,
                        new OutputInterruptedPayload
                        {
                            SessionId = _sessionId,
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
                _client.OnDisconnected = reason => _ = SafeSendAsync(OnUpstreamDisconnectedAsync(reason));
            }
            catch (InvalidOperationException ex)
            {
                await Console.Error.WriteLineAsync("上游建连失败: " + ex.Message).ConfigureAwait(false);
                await CloseUpstreamAsync().ConfigureAwait(false);
                _state = SessionState.Ready;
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
    /// 清空上行合块缓冲（残余不补发）：仅在会话关闭与上游断连收尾时调用。
    /// 打断（0x14 InterruptOutput）只撤销目标输出，录音与上行推送不中断，故不在此调用（05 L118）。
    /// 未满 3200 B 的残余若在收尾时补发，上游会收到一块不完整的音频。
    /// </summary>
    private void ClearUplinkBuffer()
    {
        _uplinkFilled = 0;
        Array.Clear(_uplinkBuffer);
    }

    /// <summary>
    /// 0x11 InputAudio（05 §4）：二进制帧，TryParseAudioFrame 校验失败即协议错误退 3。
    /// Open 态有上游时即发即弃上送 PCM（背压与失败计数留 b 批）；无上游计数丢弃；非 Open 态直接丢弃。
    /// </summary>
    private async Task<int> OnInputAudioAsync(byte[] payload)
    {
        var result = RealtimeFrameCodec.TryParseAudioFrame(
            RealtimeFrameType.InputAudio, payload, out var frame, out var error);
        if (result != RealtimeFrameParseResult.Success)
        {
            return await FailAsync(error ?? "InputAudio 载荷非法").ConfigureAwait(false);
        }

        if (_state == SessionState.Open)
        {
            if (_client is not null)
            {
                // IPC 帧仍是 640 B/20 ms；子进程内累积到 3200 B（100 ms）再整块上送。
                payload.AsSpan(frame.PcmOffset, frame.PcmLength).CopyTo(_uplinkBuffer.AsSpan(_uplinkFilled));
                _uplinkFilled += frame.PcmLength;
                if (_uplinkFilled >= UplinkChunkBytes)
                {
                    var chunk = _uplinkBuffer;
                    _uplinkBuffer = new byte[UplinkChunkBytes];
                    _uplinkFilled = 0;
                    _ = SafeSendAsync(_client.SendAudioAsync(chunk, CancellationToken.None));
                }
            }
            else
            {
                _inputDropped++; // 离线骨架模式：只计数。
            }
        }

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

        if (_state == SessionState.Open)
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

        if (_state == SessionState.Open)
        {
            await CloseUpstreamAsync().ConfigureAwait(false); // 关闭上游后再发 Closed。
            await StopPlaybackAsync().ConfigureAwait(false); // 7b：停播清队释放设备。
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = close.SessionId,
                Reason = "completed",
                InputDropped = _inputDropped,
                OutputDropped = TotalOutputDropped,
            }, RealtimeJsonContext.Default.ClosedPayload, ct).ConfigureAwait(false);
            _inputDropped = 0;
            _outputDropped = 0;
            _state = SessionState.Ready;
        }

        return 0;
    }

    /// <summary>0x12 InputState：b 批接缝，本批只记 stderr 日志不处理。</summary>
    private static async Task<int> OnSeamFrameAsync(byte type, byte[] payload)
    {
        // b 批接缝：InputState 控制输入开关。
        await Console.Error.WriteLineAsync(
            $"收到 0x{type:X2} 帧（{payload.Length} 字节），本批暂不处理（b 批接线）").ConfigureAwait(false);
        return 0;
    }

    /// <summary>0x18 Ping：回 0x99 Pong 空载荷（05 §4）。首版不做周期保活与超时判死。</summary>
    private async Task<int> OnPingAsync(CancellationToken ct)
    {
        await _writer.WriteAsync(RealtimeFrameType.Pong, ReadOnlyMemory<byte>.Empty, ct).ConfigureAwait(false);
        return 0;
    }
}
