using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// test-conversation 命令实现（执行 07 §5，MOSS 侧）：建连（attach_session）→
/// session.update（voice 可空用默认音色 / instructions，tools 空）→ mic_state 开麦 →
/// 上行 1.6 s 合成测试音频（440 Hz 正弦 0.6 s + 静音 1.0 s，100 ms/3200 B 二进制直发）→
/// response.create 触发一轮回复（1c 实测正弦不触发 VAD）→ 等 response.ended / response.done（≤30 s）→
/// 收尾并输出会话与本地试播报告。下行二进制 48 kHz PCM 经 <see cref="UpstreamAudioDecoder.Downsample48To24"/>
/// 降为 24 kHz 后直送 <see cref="IPlaybackSink.Play"/>，并按最近 response.audio.context 回送播放回执。
/// 总超时 50 s 兜底；任何输出不得含 apiKey。
/// </summary>
internal static class ConversationCommand
{
    /// <summary>退出码：会话完成（设备问题不影响 ok，见 played 字段）。</summary>
    private const int ExitOk = 0;

    /// <summary>退出码：参数 / 配置错误。</summary>
    private const int ExitArgument = 2;

    /// <summary>退出码：协议 / 会话错误（含 30 s 无回复与 50 s 总超时）。</summary>
    private const int ExitProtocol = 3;

    /// <summary>退出码：连接失败或会话中途断开。</summary>
    private const int ExitConnection = 4;

    /// <summary>命令总超时 50 s（执行 07 §2.4，小于 manifest 60 s）。</summary>
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(50);

    /// <summary>等待 response.ended / response.done 上限 30 s（执行 07 §5.3）。</summary>
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(30);

    /// <summary>上行测试音频时长（毫秒）：0.6 s 正弦 + 1.0 s 静音（执行 07 §5.2）。</summary>
    private const int UpstreamMs = 1600;

    /// <summary>
    /// 执行 test-conversation：加载配置 → 建连 → session.update + 开麦 → 二进制上行合成音频 →
    /// response.create → 等一轮回复完成 → 收尾 → 写单行结果 JSON（会话字段 + 六播放诊断字段）。
    /// 会话完成即 ok=true 退 0；配置缺失退 2（voiceId 可空，MOSS 可用默认音色）；
    /// 建连失败退 4（stage=connect）；中途断开退 4（stage=connection）；
    /// 无回复 / 总超时退 3（stage=session/timeout）。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 <c>--config</c>）。</param>
    /// <param name="stdout">进程原始 stdout 流（Console.Out 已重定向 stderr）。</param>
    /// <returns>进程退出码：0 / 2 / 3 / 4。</returns>
    public static async Task<int> TestConversationAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, "配置文件不存在或格式非法", null)
                .ConfigureAwait(false);
            return ExitArgument;
        }

        // MOSS 差异：voiceId 可空（默认音色），endpoint/apiKey/model 必填。
        if (string.IsNullOrWhiteSpace(config.Endpoint) || string.IsNullOrWhiteSpace(config.ApiKey)
            || string.IsNullOrWhiteSpace(config.Model))
        {
            await CliSupport.WriteResultAsync(stdout, false, "配置缺少 endpoint/apiKey/model", null)
                .ConfigureAwait(false);
            return ExitArgument;
        }

        using var overall = new CancellationTokenSource(TotalTimeout);
        var clock = Stopwatch.StartNew();
        var state = new SessionState();
        var sink = LocalPlayback.Create();
        var client = new MossUpstreamClient();
        client.OnEvent = (eventType, payload) => state.HandleEvent(eventType, payload, client, sink, clock);
        client.OnBinaryAudio = pcm48 => state.HandleBinaryAudio(pcm48, client, sink, clock);
        client.OnDisconnected = state.MarkDisconnected;

        bool ok;
        int exitCode;
        string message;
        string? stage;
        try
        {
            (exitCode, ok, message, stage) = await RunSessionAsync(client, config, state, overall.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (overall.IsCancellationRequested)
        {
            // 50 s 总超时兜底：输出已完成部分（执行 07 §5.6）。
            ok = false;
            exitCode = ExitProtocol;
            stage = "timeout";
            message = "会话总超时（50 秒），已输出已完成部分";
        }
        finally
        {
            // 无论成败确保收尾；收尾异常一律吞掉，不覆盖已判定的退出码。
            try
            {
                await client.CloseAsync().ConfigureAwait(false);
                await client.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 收尾路径：已释放或已断开。
            }

            try
            {
                sink.Dispose();
            }
            catch (Exception)
            {
                // 播放设备释放失败不影响报告。
            }
        }

        // 会话完成即 ok=true；设备问题不误报供应商（执行 07 §5.5）。
        if (ok && sink.PlayedFrames == 0)
        {
            message = "会话正常但本地播放失败，请检查输出设备";
        }

        await CliSupport.WriteResultAsync(stdout, ok, message,
            writer => state.WriteReportData(writer, sink, stage, config.ApiKey)).ConfigureAwait(false);
        return exitCode;
    }

    /// <summary>
    /// 会话主流程：建连 → session.update → mic_state → 1.6 s 合成音频上行 → response.create(instructions) →
    /// 等 Done / 断连 / 30 s 超时。总超时取消原样上抛，由调用方统一落 stage=timeout。
    /// 上行音频按执行 07 §5.2 设计补齐（440 Hz 正弦 0.6 s + 静音 1.0 s，3200 B/100 ms 节奏二进制直发）；
    /// 仅用于 CLI 试播触发一轮回复，不影响 serve 路径。
    /// </summary>
    private static async Task<(int ExitCode, bool Ok, string Message, string? Stage)> RunSessionAsync(
        MossUpstreamClient client, CliConfig config, SessionState state, CancellationToken cancellationToken)
    {
        try
        {
            await client.ConnectAsync(
                new MossConfig(config.Endpoint, config.ApiKey, config.Model, config.VoiceId, config.Instructions),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (ExitConnection, false, "无法连接服务，请检查服务地址、密钥与网络后重试", "connect");
        }

        try
        {
            // tools 空数组：CLI 试会话不注册工具。session.update 不能带 voice（上游回 invalid_public_request，实测 2026-12-17），音色改走 change_voice。
            using var emptyTools = JsonDocument.Parse("[]");
            await client.SendSessionUpdateAsync(
                null, emptyTools.RootElement, config.Instructions, cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(config.VoiceId))
            {
                try { await client.ChangeVoiceAsync(config.VoiceId, cancellationToken).ConfigureAwait(false); }
                catch (InvalidOperationException) { /* 默认音色继续 */ }
            }

            // 上行 1.6 s 合成测试音频（16 帧 × 3200 B / 100 ms）→ response.create 触发一轮回复。
            await client.EnableMicAsync(cancellationToken).ConfigureAwait(false);
            var audio = BuildTestAudio();
            for (var offset = 0; offset < audio.Length; offset += 3200)
            {
                await client.SendAudioAsync(audio.AsMemory(offset, 3200), cancellationToken).ConfigureAwait(false);
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }

            await client.SendResponseCreateAsync("你好，请用一句话介绍你自己", cancellationToken)
                .ConfigureAwait(false);
            var finished = await Task.WhenAny(
                state.Done.Task, state.Disconnected.Task,
                Task.Delay(ResponseTimeout, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (finished == state.Done.Task)
            {
                return (ExitOk, true, "会话完成", null);
            }

            if (finished == state.Disconnected.Task)
            {
                return (ExitConnection, false, "会话中途连接断开", "connection");
            }

            // 30 s 未见终态：无音频且无字幕 / 有部分输出 / 上游 error 三种文案。
            var error = state.SnapshotError();
            var failure = error is not null
                ? "会话未完成：" + Sanitize(Truncate(error, 200), config.ApiKey)
                : state.HasOutput
                    ? "未在 30 秒内收到 response.ended，会话未完成"
                    : "未收到下行音频与字幕，会话未完成";
            return (ExitProtocol, false, failure, "session");
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 建连成功后的发送 / 等待失败（含上游断开导致的发送异常）统一判中途断连。
            return (ExitConnection, false, "会话中途连接断开", "connection");
        }
    }

    /// <summary>
    /// 程序内合成 1.6 s / 16 kHz / S16LE 测试音频：前 0.6 s 为 440 Hz 正弦（幅度 8000），
    /// 后 1.0 s 静音（零值）；不依赖外部音频资产（执行 07 §5.2）。
    /// </summary>
    private static byte[] BuildTestAudio()
    {
        const int sampleRate = 16000;
        var samples = sampleRate * UpstreamMs / 1000;
        var toneSamples = sampleRate * 6 / 10;
        var pcm = new byte[samples * 2];
        for (var i = 0; i < toneSamples; i++)
        {
            var value = (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / sampleRate));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), value);
        }

        return pcm;
    }

    /// <summary>截断字符串到指定字符数；不超长时原样返回。</summary>
    private static string Truncate(string text, int maxChars)
        => text.Length <= maxChars ? text : text[..maxChars];

    /// <summary>脱敏：把文本中出现的 apiKey 替换为 ***；apiKey 空白时原样返回。</summary>
    private static string Sanitize(string text, string? apiKey)
        => string.IsNullOrEmpty(apiKey) ? text : text.Replace(apiKey, "***", StringComparison.Ordinal);

    /// <summary>
    /// 会话观测状态：OnEvent / OnBinaryAudio 在接收循环线程同步回调，全部读写经同一锁串行化。
    /// 累计事件计数、字幕终稿、下行字节数（24 kHz 重采样后）、首帧延迟与最近错误；
    /// 保存最近 response.audio.context 的 run_id / turn_id / chunk_id 供播放回执使用；
    /// response.ended / response.done / 断连各置一个 TCS。回执 fire-and-forget 吞异常，不崩接收循环。
    /// </summary>
    private sealed class SessionState
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, int> _events = new(StringComparer.Ordinal);
        private readonly StringBuilder _aiText = new();
        private long _downstreamBytes;
        private string? _lastError;
        private long _firstDeltaMs = -1;
        private long _firstPlayMs = -1;
        private string? _contextRunId;
        private string? _contextTurnId;
        private long _contextChunkId;

        /// <summary>收到 response.ended 或 response.done 即完成（1c 实测终态为 response.ended）。</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>OnDisconnected 回调即置位（中途断连判定）。</summary>
        public TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>是否已收到任一下行音频字节或字幕文本（失败文案区分用）。</summary>
        public bool HasOutput
        {
            get
            {
                lock (_gate)
                {
                    return _downstreamBytes > 0 || _aiText.Length > 0;
                }
            }
        }

        /// <summary>同步消费一条上游事件：计数 + 按类型累计字幕 / 音频上下文 / 完成 / 错误；回执发送在锁外。</summary>
        public void HandleEvent(
            string eventType, JsonElement payload, MossUpstreamClient client, IPlaybackSink sink, Stopwatch clock)
        {
            string? completedRunId = null;
            string? completedTurnId = null;
            lock (_gate)
            {
                _events.TryGetValue(eventType, out var count);
                _events[eventType] = count + 1;
                var data = payload.ValueKind == JsonValueKind.Object
                    && payload.TryGetProperty("data", out var d) ? d : default;
                switch (eventType)
                {
                    case "output.transcript.done":
                        if (data.ValueKind == JsonValueKind.Object
                            && data.TryGetProperty("text", out var text)
                            && text.ValueKind == JsonValueKind.String)
                        {
                            _aiText.Append(text.GetString());
                        }

                        break;
                    case "response.audio.context":
                        ReadAudioContext(data);
                        break;
                    case "response.audio.done":
                        // 整段音频发完：按事件所携（缺失回退最近上下文）run_id/turn_id 回送 playback.completed。
                        completedRunId = ReadString(data, "run_id") ?? _contextRunId;
                        completedTurnId = ReadString(data, "turn_id") ?? _contextTurnId;
                        break;
                    case "response.ended":
                    case "response.done":
                        Done.TrySetResult();
                        break;
                    case "error":
                        _lastError = ReadErrorMessage(data);
                        break;
                }
            }

            // 回执发送在 _gate 之外（与 HandleBinaryAudio 同理，避免与接收循环互锁）。
            if (!string.IsNullOrEmpty(completedRunId) && !string.IsNullOrEmpty(completedTurnId))
            {
                try
                {
                    client.SendPlaybackCompletedAsync(completedRunId, completedTurnId, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    // 回执失败不影响 CLI 会话判定。
                }
            }
        }

        /// <summary>
        /// 下行二进制音频：记首帧到达时刻 → 48 kHz 降 24 kHz → 累计字节（24 kHz 后）→
        /// 整批直送 sink.Play（sink 内按设备剩余容量分段提交）→ 按实际提交字节记首次播放时刻 →
        /// 按最近 response.audio.context 回送 playback.chunk.completed（fire-and-forget）。
        /// </summary>
        public void HandleBinaryAudio(
            ReadOnlyMemory<byte> pcm48, MossUpstreamClient client, IPlaybackSink sink, Stopwatch clock)
        {
            string? runId;
            string? turnId;
            long chunkId;
            lock (_gate)
            {
                if (_firstDeltaMs < 0)
                {
                    _firstDeltaMs = clock.ElapsedMilliseconds;
                }

                var pcm24 = UpstreamAudioDecoder.Downsample48To24(pcm48.Span);
                _downstreamBytes += pcm24.Length;
                var written = sink.Play(pcm24);
                if (_firstPlayMs < 0 && written > 0)
                {
                    _firstPlayMs = clock.ElapsedMilliseconds;
                }

                runId = _contextRunId;
                turnId = _contextTurnId;
                chunkId = _contextChunkId;
            }

            // 回执发送必须在 _gate 之外：HandleEvent（解析下一条 audio.context）也抢 _gate，
            // 持锁同步等待发送会与接收循环互锁，上游 delivery_lead 耗尽后停发音频（1c 实测）。
            if (runId is { Length: > 0 } && turnId is { Length: > 0 })
            {
                try
                {
                    client.SendPlaybackChunkCompletedAsync(runId, turnId, chunkId, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    // 回执失败只影响上游播放进度感知，不影响 CLI 会话判定。
                }
            }
        }

        /// <summary>记录断连原因（不覆盖已有上游 error）并唤醒等待方。</summary>
        public void MarkDisconnected(string reason)
        {
            lock (_gate)
            {
                _lastError ??= reason;
            }

            Disconnected.TrySetResult();
        }

        /// <summary>取最近错误快照；无错误返回 null。</summary>
        public string? SnapshotError()
        {
            lock (_gate)
            {
                return _lastError;
            }
        }

        /// <summary>
        /// 写报告 data 属性（MOSS 版 CliSupport.WriteResultAsync 已开好 data 对象，回调只写属性）：
        /// 会话字段（upstreamMs/downstreamMs/aiText/events）+
        /// 六播放诊断字段（played/playedDurationMs/deviceName/droppedFrames/firstFrameLatencyMs/playbackSampleRate）；
        /// 失败路径附 stage。aiText 截断 500 字符并脱敏。
        /// </summary>
        public void WriteReportData(Utf8JsonWriter writer, IPlaybackSink sink, string? stage, string? apiKey)
        {
            lock (_gate)
            {
                if (stage is not null)
                {
                    writer.WriteString("stage", stage);
                }

                writer.WriteNumber("upstreamMs", UpstreamMs);
                // 24 kHz × S16LE 单声道 = 48 B/ms（downstreamBytes 已按重采样后累计）。
                writer.WriteNumber("downstreamMs", _downstreamBytes / 48);
                writer.WriteString("aiText", Sanitize(Truncate(_aiText.ToString(), 500), apiKey));
                writer.WriteString("events", string.Join(", ", _events.Select(
                    pair => pair.Value == 1 ? pair.Key : pair.Key + "×" + pair.Value)));
                writer.WriteBoolean("played", sink.PlayedFrames > 0);
                writer.WriteNumber("playedDurationMs",
                    sink.PlayedFrames * 1000 / Math.Max(1, sink.PlaybackSampleRate));
                writer.WriteString("deviceName", sink.DeviceName);
                writer.WriteNumber("droppedFrames", sink.DroppedFrames);
                writer.WriteNumber("firstFrameLatencyMs",
                    _firstPlayMs >= 0 ? _firstPlayMs - _firstDeltaMs : 0);
                writer.WriteNumber("playbackSampleRate", sink.PlaybackSampleRate);
            }
        }

        /// <summary>
        /// 解析 response.audio.context 的 data.run_id / turn_id / chunk_id 存为最近上下文；
        /// chunk_id 兼容字符串与整数（1c 实测为字符串），任一缺失或无法解析则清空上下文。
        /// </summary>
        private void ReadAudioContext(JsonElement data)
        {
            _contextRunId = ReadString(data, "run_id");
            _contextTurnId = ReadString(data, "turn_id");
            _contextChunkId = 0;
            if (string.IsNullOrEmpty(_contextRunId) || string.IsNullOrEmpty(_contextTurnId)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("chunk_id", out var chunk))
            {
                _contextRunId = null;
                _contextTurnId = null;
                return;
            }

            var parsed = chunk.ValueKind switch
            {
                JsonValueKind.Number => chunk.TryGetInt64(out _contextChunkId),
                JsonValueKind.String => long.TryParse(chunk.GetString(), out _contextChunkId),
                _ => false,
            };
            if (!parsed)
            {
                _contextRunId = null;
                _contextTurnId = null;
            }
        }
        /// <summary>读 error 事件的 data.error.message；缺失回退固定文案（不落原始 payload，防敏感内容）。</summary>
        private static string ReadErrorMessage(JsonElement data)
        {
            if (data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString() ?? "上游返回 error 事件";
            }

            return "上游返回 error 事件";
        }

        /// <summary>读对象字符串属性；缺失、非对象或非字符串返回 null。</summary>
        private static string? ReadString(JsonElement obj, string name)
            => obj.ValueKind == JsonValueKind.Object
                && obj.TryGetProperty(name, out var property)
                && property.ValueKind == JsonValueKind.String
                    ? property.GetString()
                    : null;

        /// <summary>fire-and-forget 发送回执：任何异常（含同步抛出）一律吞掉，不影响接收循环与退出码。</summary>
        private static void FireAndForget(Func<Task> send)
            => _ = Task.Run(async () =>
            {
                try
                {
                    await send().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 回执失败只影响上游播放进度感知，不影响 CLI 会话判定。
                }
            });
    }
}
