using System.Text;
using System.Text.Json;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// 上游接线与收尾分部（8a-2c4）：上游建连与麦克风开关、ToolResult 回送、上游断连收尾、发送兜底与上游关闭。
/// </summary>
internal sealed partial class RealtimeSession
{
    /// <summary>
    /// 建立 MOSS 上游连接（8a-2c4）：装配客户端回调 → 建连 → 下发 session.update → 开麦。
    /// 建连失败收尾：关上游回 Ready，发 Failed(2001, 可恢复) + Closed(failed)，返回 false。
    /// </summary>
    private async Task<bool> OpenUpstreamAsync(SessionOpenPayload open, InputLedger input, CancellationToken ct)
    {
        _client = new MossUpstreamClient { Mapper = _idMapper, LocalSessionId = open.SessionId };
        _client.WriteFrameAsync = (t, p) => input.IsOpen ? _writer.WriteAsync(t, p, CancellationToken.None) : Task.CompletedTask;
        _client.WireBinaryAudioPairing();
        // 8b-ack-D2：48k→24k 重采样后按上游原始归属入队；chunk 粒度回执由 PlaybackTracker 按实际播放进度结算。
        _client.OnOutputAudioWithContext = (pcm, responseId, turnId, chunkId, upstreamRunId, upstreamTurnId) =>
        {
            if (input.IsOpen)
            {
                EnqueueOutputAudio(UpstreamAudioDecoder.Downsample48To24(pcm.Span), upstreamRunId, upstreamTurnId, chunkId);
            }
        };
        _client.OnUpstreamInterrupted = (responseId, turnId, upstreamRunId, upstreamTurnId) =>
        {
            if (!input.IsOpen)
            {
                return;
            }

            InterruptPlayback("upstreamInterrupted"); // 8b-ack：清队+代次失效+tracker 结算 stopped+设备缓冲清空。
            _ = SafeSendAsync(_writer.WriteJsonAsync(
                RealtimeFrameType.OutputInterrupted,
                new OutputInterruptedPayload
                {
                    SessionId = input.SessionId,
                    ResponseId = responseId,
                    TurnId = turnId,
                    Reason = "upstreamInterrupted",
                },
                RealtimeJsonContext.Default.OutputInterruptedPayload,
                CancellationToken.None));
        };
        // 8b-ack-D2：上游标记音频发完 → tracker 判定整段播完后发 playback.completed（回执用上游原始 ID）。
        _client.OnAudioDone = (responseId, turnId, upstreamRunId, upstreamTurnId) =>
        {
            if (input.IsOpen)
            {
                _playbackTracker.OnAudioDone(upstreamRunId, upstreamTurnId);
            }
        };
        // 回执发送回调：局部变量捕获本次建连的 client（会话关闭置 null 后旧回调仍指向原实例）；发送失败已在方法内吞异常。
        var client = _client;
        _playbackTracker.SendChunkCompleted = (r, t, c) => client.SendPlaybackChunkCompletedAsync(r, t, c, CancellationToken.None);
        _playbackTracker.SendCompleted = (r, t) => client.SendPlaybackCompletedAsync(r, t, CancellationToken.None);
        _playbackTracker.SendStopped = (r, t, ms, reason) => client.SendPlaybackStoppedAsync(r, t, ms, reason, CancellationToken.None);

        try
        {
            await _client.ConnectAsync(
                new MossConfig(_config!.Endpoint, _config.ApiKey, _config.Model, _config.VoiceId, _config.Instructions),
                ct).ConfigureAwait(false);
            var tools = JsonSerializer.SerializeToElement(open.Tools, RealtimeJsonContext.Default.ListRealtimeToolPayload);
            // session.update 不能带 voice：上游对带 voice 的 session.update 回 invalid_public_request（实测 2026-12-17）。
            // 音色用独立的 change_voice 设置（voice_name），失败不影响会话建立。
            await _client.SendSessionUpdateAsync(voiceId: null, tools, _config.Instructions, ct).ConfigureAwait(false);
            var voice = open.VoiceId ?? _config.VoiceId;
            if (!string.IsNullOrWhiteSpace(voice))
            {
                try
                {
                    await _client.ChangeVoiceAsync(voice, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException ex)
                {
                    await Console.Error.WriteLineAsync("设置音色失败（继续用默认音色）: " + ex.Message).ConfigureAwait(false);
                }
            }

            // 建连时只开麦一次；0x12 在本地停送和恢复 PCM，不重复发送 mic_state。
            await _client.EnableMicAsync(ct).ConfigureAwait(false);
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
            }, RealtimeJsonContext.Default.FailedPayload, ct).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = open.SessionId, Reason = "failed", InputDropped = 0, OutputDropped = 0,
            }, RealtimeJsonContext.Default.ClosedPayload, ct).ConfigureAwait(false);
            return false;
        }

        return true;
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

    /// <summary>
    /// 0x13 ToolResult（05 §4、§5）：Open 态有上游时即发即弃回送工具结果；
    /// output 非空原样透传，否则以 error.code / message 合成失败 JSON 文本。
    /// 非 Open 态或无上游只记 stderr 丢弃，不回帧。
    /// </summary>
    private async Task<int> OnToolResultAsync(byte[] payload)
    {
        if (!TryParse(payload, RealtimeJsonContext.Default.ToolResultPayload, out ToolResultPayload? result))
        {
            return await FailAsync("ToolResult 载荷不是合法 JSON").ConfigureAwait(false);
        }

        if (_input is { IsOpen: true } && _client is not null)
        {
            string outputJson;
            if (!string.IsNullOrEmpty(result.Output))
            {
                outputJson = result.Output;
            }
            else
            {
                // 失败结果：BCL Utf8JsonWriter 合成 {"code":..,"message":..}，不反射（AOT）。
                var buffer = new System.Buffers.ArrayBufferWriter<byte>();
                using (var json = new Utf8JsonWriter(buffer))
                {
                    json.WriteStartObject();
                    json.WriteNumber("code", result.Error?.Code ?? 0);
                    json.WriteString("message", result.Error?.Message ?? "unknown");
                    json.WriteEndObject();
                }

                outputJson = Encoding.UTF8.GetString(buffer.WrittenSpan);
            }

            _ = SafeSendAsync(_client.SendToolOutputAsync(result.CallId, outputJson, CancellationToken.None));
        }
        else
        {
            await Console.Error.WriteLineAsync("ToolResult 丢弃：会话未开启或无上游").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// 上游断连收尾（8a-2c4）：仅 Open 态处理（迟到断连不重复发 Closed）；
    /// stderr 记脱敏原因 → Failed(2003, 可恢复) → Closed(failed, 携丢弃计数) → 计数清零回 Ready → 关上游。
    /// 全程 CancellationToken.None；管道已关的 IOException / ObjectDisposedException 吞掉。
    /// </summary>
    private async Task OnUpstreamDisconnectedAsync(InputLedger input, string reason)
    {
        if (await input.TrySealAsync().ConfigureAwait(false) is not long dropped)
        {
            return;
        }

        try
        {
            await Console.Error.WriteLineAsync("上游断连: " + reason).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Failed, new FailedPayload
            {
                SessionId = input.SessionId, Code = 2003, Message = "上游连接断开", Recoverable = true,
            }, RealtimeJsonContext.Default.FailedPayload, CancellationToken.None).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = input.SessionId,
                Reason = "failed",
                InputDropped = dropped,
                OutputDropped = _outputDropped,
            }, RealtimeJsonContext.Default.ClosedPayload, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 主程序已关管道：无法回帧，静默收尾。
            _ = ex;
        }
        finally
        {
            await ReleaseAsync(input).ConfigureAwait(false);
        }
    }

    /// <summary>即发即弃上行发送兜底：异常只落 stderr，不崩读循环（失败计数细化留 b 批）。</summary>
    private static async Task SafeSendAsync(Task send)
    {
        try { await send.ConfigureAwait(false); }
        catch (Exception ex) { await Console.Error.WriteLineAsync("上行发送失败: " + ex.Message).ConfigureAwait(false); }
    }

    /// <summary>关闭并释放上游连接（SessionClose / EOF / 建连失败收尾共用）；异常吞掉，幂等。</summary>
    private async Task CloseUpstreamAsync()
    {
        if (_client is null)
        {
            return;
        }

        try { await _client.CloseAsync().ConfigureAwait(false); await _client.DisposeAsync().ConfigureAwait(false); }
        catch { /* 收尾路径：已断开。 */ }

        _client = null;
    }

    /// <summary>
    /// 用 JsonDocument 读 endpoint / apiKey / model / voiceId / instructions 存本地 record；
    /// 文件不存在、不可读或 JSON 损坏返回 null（调用方发 unavailable 退 3）。异常细节不落日志。
    /// </summary>
    private static async Task<ProviderConfig?> LoadConfigAsync(string path, CancellationToken ct)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var root = doc.RootElement;
            return new ProviderConfig(
                ReadString(root, "endpoint"),
                ReadString(root, "apiKey"),
                ReadString(root, "model"),
                ReadString(root, "voiceId"),
                ReadString(root, "instructions"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>读可选字符串属性：缺失或非字符串一律 null，不抛异常。</summary>
    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}