using System.Text.Json;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// serve 模式的帧循环（03 §2–§6）。读 stdin 的上行帧，写 stdout 的下行帧；
/// 读写由不同任务承担，全程不持锁跨等待（03 §9 硬性约定 6）。
/// </summary>
internal sealed class QianwenSession : IAsyncDisposable
{
    /// <summary>15 s 无上行帧即视为主进程断流（03 §5.9）。</summary>
    private static readonly TimeSpan UpstreamIdleTimeout = TimeSpan.FromSeconds(15);

    private readonly Stream _stdin;
    private readonly QianwenFrameWriter _writer;
    private readonly QianwenConfig? _config;
    private readonly string? _unavailableReason;
    private readonly object _gate = new();

    private QianwenConversation? _active;
    private bool _sessionOpen;
    private long _lastFrameTicks = Environment.TickCount64;
    private int _unknownStreak;

    private QianwenSession(Stream stdin, QianwenFrameWriter writer, QianwenConfig? config, string? unavailableReason)
    {
        _stdin = stdin;
        _writer = writer;
        _config = config;
        _unavailableReason = unavailableReason;
    }

    /// <summary>
    /// 读配置并跑帧循环。配置不可用时先发 <c>ProcessState(unavailable)</c> 再继续等到 stdin 关闭，
    /// 让主程序能显示原因而不是看到子进程直接退出（03 §5.1、§10）。
    /// </summary>
    public static async Task RunAsync(
        Stream stdin,
        Stream stdout,
        string? configPath,
        CancellationToken cancellationToken)
    {
        await using var writer = new QianwenFrameWriter(stdout);

        QianwenConfig? config = null;
        string? unavailable = null;

        if (string.IsNullOrWhiteSpace(configPath))
        {
            unavailable = "缺少 --config 参数";
        }
        else
        {
            (config, unavailable) = QianwenConfig.Load(configPath);
        }

        if (unavailable is not null)
        {
            await Console.Error.WriteLineAsync("qianwen-asr 配置不可用：" + unavailable).ConfigureAwait(false);
            await writer.WriteProcessStateAsync(
                SpeechProcessStateKind.Unavailable,
                null,
                unavailable,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await writer.WriteProcessStateAsync(
                SpeechProcessStateKind.Ready,
                null,
                "已就绪",
                cancellationToken).ConfigureAwait(false);
        }

        await using var session = new QianwenSession(stdin, writer, config, unavailable);
        await session.RunLoopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var watchdog = Task.Run(() => WatchdogAsync(watchdogCts.Token), CancellationToken.None);

        var header = new byte[SpeechFrameType.HeaderLength];

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                if (!await ReadExactlyAsync(_stdin, header, cancellationToken).ConfigureAwait(false))
                {
                    // 主进程关闭 stdin：收尾并退出（03 §2）。
                    return;
                }

                if (!SpeechFrameCodec.TryReadHeader(header, out var type, out var length))
                {
                    throw new SpeechProtocolException("帧头不完整");
                }

                var payload = length == 0 ? [] : new byte[length];
                if (length > 0 && !await ReadExactlyAsync(_stdin, payload, cancellationToken).ConfigureAwait(false))
                {
                    throw new SpeechProtocolException("载荷被截断");
                }

                Interlocked.Exchange(ref _lastFrameTicks, Environment.TickCount64);
                await HandleFrameAsync(type, payload, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            await watchdogCts.CancelAsync().ConfigureAwait(false);
            await StopActiveAsync().ConfigureAwait(false);
            await watchdog.ConfigureAwait(false);
        }
    }

    private async Task HandleFrameAsync(byte type, byte[] payload, CancellationToken cancellationToken)
    {
        if (!SpeechFrameType.IsKnown(type))
        {
            // 未知帧跳过载荷继续；连续超限才判协议错（03 §3 规则 2）。
            if (++_unknownStreak > SpeechFrameType.MaxConsecutiveUnknownFrames)
            {
                throw new SpeechProtocolException("连续未知帧超过上限");
            }

            return;
        }

        _unknownStreak = 0;

        switch (type)
        {
            case SpeechFrameType.Ping:
                await _writer.WritePongAsync(cancellationToken).ConfigureAwait(false);
                return;

            case SpeechFrameType.SessionStart:
                await OnSessionStartAsync(payload, cancellationToken).ConfigureAwait(false);
                return;

            case SpeechFrameType.AudioChunk:
                OnAudio(payload);
                return;

            case SpeechFrameType.SessionEnd:
                await OnSessionEndAsync(cancellationToken).ConfigureAwait(false);
                return;

            case SpeechFrameType.Abort:
                await OnAbortAsync(cancellationToken).ConfigureAwait(false);
                return;

            default:
                // 下行帧出现在上行通道：方向位不符。
                throw new SpeechProtocolException($"收到反方向帧 type=0x{type:X2}");
        }
    }

    private async Task OnSessionStartAsync(byte[] payload, CancellationToken cancellationToken)
    {
        SessionStartPayload? start;
        try
        {
            start = JsonSerializer.Deserialize(payload, SpeechPayloadJsonContext.Default.SessionStartPayload);
        }
        catch (JsonException)
        {
            await RejectAsync(SpeechErrorCode.ProviderInternal, "SessionStart 载荷无法解析", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (start is null)
        {
            await RejectAsync(SpeechErrorCode.ProviderInternal, "SessionStart 载荷为空", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (start.ProtocolVersion != SpeechFrameType.ProtocolVersion)
        {
            await RejectAsync(SpeechErrorCode.ProtocolVersionMismatch, "协议版本不匹配", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        // 主进程恒定上送 16 kHz / 单声道 / s16le / 40 ms，不一致即无法转换（03 §5.2）。
        if (!start.Audio.IsSupported)
        {
            await RejectAsync(SpeechErrorCode.AudioFormatUnsupported, "不支持的音频格式", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (_unavailableReason is not null)
        {
            await RejectAsync(SpeechErrorCode.ProviderConfigInvalid, _unavailableReason, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (_config is null)
        {
            await RejectAsync(SpeechErrorCode.ProviderConfigInvalid, "配置缺失", cancellationToken).ConfigureAwait(false);
            return;
        }

        QianwenConversation conversation;
        lock (_gate)
        {
            if (_sessionOpen)
            {
                throw new SpeechProtocolException("已有活动会话，重复 SessionStart");
            }

            _sessionOpen = true;
            conversation = new QianwenConversation(_config, _writer, start.Hotwords);
            _active = conversation;
        }

        _writer.BeginSession(start.SessionId);

        if (!await conversation.OpenAsync(start.SessionId, cancellationToken).ConfigureAwait(false))
        {
            // 建连失败：OpenAsync 已写 Failed + Closed，这里只释放会话对象并复位状态。
            lock (_gate)
            {
                _sessionOpen = false;
                _active = null;
                _writer.EndSession();
            }

            await conversation.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>会话参数不可接受：回 <c>Failed</c> + <c>Closed(failed)</c>，通道继续可用。</summary>
    private async Task RejectAsync(int code, string message, CancellationToken cancellationToken)
    {
        await _writer.WriteFailedAsync(code, message, cancellationToken).ConfigureAwait(false);
        await _writer.WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
    }

    private void OnAudio(byte[] payload)
    {
        var conversation = Volatile.Read(ref _active);
        if (conversation is null || payload.Length == 0)
        {
            // 无活动会话或空帧：不入队、不计帧（03 §7 不变量 3）。
            return;
        }

        _writer.CountAudio();
        conversation.Enqueue(payload);
    }

    private async Task OnSessionEndAsync(CancellationToken cancellationToken)
    {
        var conversation = TakeConversation();

        // 为空表示已在超时路径关闭：不重复写 Closed（03 §5.8 Closed 是会话终帧）。
        if (conversation is null)
        {
            return;
        }

        try
        {
            await conversation.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await conversation.DisposeAsync().ConfigureAwait(false);
            ReleaseSession();
        }
    }

    private async Task OnAbortAsync(CancellationToken cancellationToken)
    {
        var conversation = TakeConversation();
        if (conversation is null)
        {
            return;
        }

        try
        {
            await conversation.AbortAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await conversation.DisposeAsync().ConfigureAwait(false);
            ReleaseSession();
        }
    }

    /// <summary>
    /// 取走当前会话；返回 null 表示没有活动会话。保证同一会话只被一方拥有。
    /// **不在这里清空 <see cref="QianwenFrameWriter"/> 的 sessionId**：终帧（Final / Closed）仍需要它，
    /// 清空由 <see cref="ReleaseSession"/> 在终帧写出之后做。
    /// </summary>
    private QianwenConversation? TakeConversation()
    {
        lock (_gate)
        {
            if (!_sessionOpen)
            {
                return null;
            }

            _sessionOpen = false;
            var conversation = _active;
            _active = null;
            return conversation;
        }
    }

    /// <summary>会话终帧已经写完之后才复位会话 id，避免 Final / Closed 带空 sessionId。</summary>
    private void ReleaseSession()
    {
        lock (_gate)
        {
            _writer.EndSession();
        }
    }

    private async Task StopActiveAsync()
    {
        var conversation = TakeConversation();
        if (conversation is not null)
        {
            await conversation.DisposeAsync().ConfigureAwait(false);
            ReleaseSession();
        }
    }

    /// <summary>
    /// 15 s 无上行帧视为主进程断流：回 <c>Closed(timeout)</c> 并释放上游（03 §5.9）。
    /// 无活动会话时保持进程存活，等主进程后续会话。
    /// </summary>
    private async Task WatchdogAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);

                var idle = Environment.TickCount64 - Interlocked.Read(ref _lastFrameTicks);
                if (idle < (long)UpstreamIdleTimeout.TotalMilliseconds)
                {
                    continue;
                }

                var conversation = TakeConversation();
                if (conversation is null)
                {
                    continue;
                }

                await Console.Error.WriteLineAsync("qianwen-asr 15 s 无上行帧，释放上游").ConfigureAwait(false);
                await _writer.WriteClosedAsync(SpeechCloseReason.Timeout, CancellationToken.None).ConfigureAwait(false);
                await conversation.DisposeAsync().ConfigureAwait(false);
                ReleaseSession();
            }
        }
        catch (OperationCanceledException)
        {
            // 正常收尾。
        }
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await StopActiveAsync().ConfigureAwait(false);
        await _writer.DisposeAsync().ConfigureAwait(false);
    }
}
