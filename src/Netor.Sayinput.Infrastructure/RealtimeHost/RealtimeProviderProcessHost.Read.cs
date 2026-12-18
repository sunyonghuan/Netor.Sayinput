using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>读循环独占 Provider stdout；事件接纳、两侧过载、关闭和释放共用同一终结裁决。</summary>
public sealed partial class RealtimeProviderProcessHost
{
    private const int EventCapacity = 256; // realtime 双工协议 v1 §5
    private readonly Channel<RealtimeEvent> eventChannel = Channel.CreateBounded<RealtimeEvent>(
        new BoundedChannelOptions(EventCapacity) { FullMode = BoundedChannelFullMode.Wait });
    private readonly object _eventGate = new();
    private readonly (CancellationTokenSource Source, CancellationToken Token) _business = CreateBusinessToken();
    private Task _revocation = Task.CompletedTask;
    private Task? _stopTransport;
    private RealtimeFailedEvent? _pendingFailure;
    private RealtimeClosedEvent? _pendingClosed;
    private long droppedMismatchedSession;
    private bool _disposed;

    /// <summary>只撤销工具及上行业务，不取消上层用于排空已接纳字幕的枚举令牌。</summary>
    public CancellationToken BusinessRevoked => _business.Token;

    internal long DroppedMismatchedSessionCount => Interlocked.Read(ref droppedMismatchedSession);

    internal long? ProviderInputDropped { get; private set; }
    internal long? ProviderOutputDropped { get; private set; }

    // 缓存令牌，释放后迟到的写入仍能安全检查撤权状态。
    private static (CancellationTokenSource, CancellationToken) CreateBusinessToken()
    {
        var source = new CancellationTokenSource();
        return (source, source.Token);
    }

    private partial IAsyncEnumerable<RealtimeEvent> ReadEventsAsync(CancellationToken ct) => DrainEventsAsync(ct);

    private async IAsyncEnumerable<RealtimeEvent> DrainEventsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var item in eventChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (item is not RealtimeToolCallEvent || CanDeliverTool())
            {
                yield return item;
            }
        }

        // 满队时不挤掉已接纳的字幕；保留首因和随后收到的真实终帧，各只领取一次。
        ct.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _pendingFailure, null) is { } failure)
        {
            yield return failure;
        }

        if (Interlocked.Exchange(ref _pendingClosed, null) is { } closed)
        {
            yield return closed;
        }
    }

    private bool CanDeliverTool()
    {
        lock (_eventGate)
        {
            return IsStarted;
        }
    }

    private void PublishEvent(RealtimeEvent item)
    {
        lock (_eventGate)
        {
            if (_phase is SessionPhase.Closing or SessionPhase.Ended) return;
            if (!eventChannel.Writer.TryWrite(item)) FailOverloadedUnderGate();
        }
    }

    private void FailOverloadedUnderGate()
    {
        if (_phase is SessionPhase.Closing or SessionPhase.Ended) return;
        _pendingFailure = new RealtimeFailedEvent(sessionId, "Overloaded", "Realtime queue overloaded.", Fatal: true);
        SealEventsUnderGate(new IOException("Overloaded: Realtime queue overloaded."), abort: !IsStarted);
    }

    private void SealEventsUnderGate(Exception cause, RealtimeClosedEvent? closed = null, bool abort = false)
    {
        if (_phase == SessionPhase.Ended) return;

        // 活动期通道损坏让应用读循环感知异常，不编造 Provider 的 Failed 或 Closed。
        bool broken = IsStarted && abort && closed is null && _pendingFailure is null;
        if (_phase is SessionPhase.Preparing or SessionPhase.Opening)
        {
            cause = StartupInterruptionUnderGate(_clock.GetTimestamp()) ?? cause;
        }

        RevokeUnderGate(cause);
        _phase = SessionPhase.Ended;
        _revocation = ObserveAsync(_revocation, lifetimeCts.CancelAsync());
        StopCloseTimerUnderGate();
        // 终帧独占末槽，不竞争第 257 个普通事件位置。完成通道后由读者按 FIFO、首因、终帧领取。
        _pendingClosed = closed;
        eventChannel.Writer.TryComplete(broken ? cause : null);
        _sessionEnded.TrySetResult();
        if (abort) StopTransportUnderGate();
    }

    // 无需等到 Dispose 才观察回调异常；异常不改变已裁决的终态，也不能跳过后续清理。
    private static async Task ObserveAsync(params Task[] tasks) =>
        await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private async Task ReadLoopAsync(Stream stdout, CancellationToken ct)
    {
        var header = new byte[RealtimeFrameType.HeaderLength];
        var unknownStreak = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 仅帧边界读到的零字节是正常 EOF，截断的帧头和载荷均属通道损坏。
                int received = await stdout.ReadAtLeastAsync(header, header.Length,
                    throwOnEndOfStream: false, cancellationToken: ct).ConfigureAwait(false);
                if (received == 0)
                {
                    lock (_eventGate)
                    {
                        // 保留活动会话原有的本地 EOF 投影；未启动和收尾中不补对端终帧。
                        var eof = IsStarted ? new RealtimeClosedEvent(sessionId, "eof") : null;
                        SealEventsUnderGate(new EndOfStreamException("Realtime stdout EOF."), eof, abort: true);
                    }

                    return;
                }

                if (received != header.Length) throw new EndOfStreamException("Truncated realtime frame header.");
                var parse = RealtimeFrameCodec.TryReadHeader(header, out var type, out var payloadLength, out _);
                if (parse != RealtimeFrameParseResult.Success)
                {
                    throw new InvalidDataException("Invalid realtime frame header.");
                }

                var payload = new byte[payloadLength];
                await stdout.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
                if (!RealtimeFrameType.IsKnown(type))
                {
                    // 未知帧跳过载荷；连续超过上限才判协议错误（05 §3）。
                    if (++unknownStreak > RealtimeFrameType.MaxConsecutiveUnknownFrames)
                    {
                        throw new InvalidDataException("Too many unknown realtime frames.");
                    }

                    continue;
                }

                if (!RealtimeFrameType.IsDownlink(type))
                {
                    throw new InvalidDataException("Unexpected uplink frame on stdout.");
                }

                unknownStreak = 0;
                if (_phase == SessionPhase.Preparing)
                {
                    OnWarmingFrame(type, payload);
                    continue;
                }

                switch (type)
                {
                    case RealtimeFrameType.Ready: OnReadyFrame(payload); break;
                    case RealtimeFrameType.Caption: OnCaptionFrame(payload); break;
                    case RealtimeFrameType.OutputInterrupted: OnOutputInterruptedFrame(payload); break;
                    case RealtimeFrameType.ResponseDone: OnResponseDoneFrame(payload); break;
                    case RealtimeFrameType.ToolCall: OnToolCallFrame(payload); break;
                    case RealtimeFrameType.Failed: OnFailedFrame(payload); break;
                    case RealtimeFrameType.Closed:
                        if (OnClosedFrame(payload)) return;
                        break;
                    // ProcessState / Pong 不产出事件。
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 生命周期结束：正常退出。
        }
        catch (Exception ex)
        {
            lock (_eventGate)
            {
                SealEventsUnderGate(_phase == SessionPhase.Preparing ? WarmingReadError(ex) : ex, abort: true);
            }
        }
    }

    private static T Deserialize<T>(byte[] payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        return JsonSerializer.Deserialize(payload, typeInfo)
            ?? throw new JsonException("下行载荷为 JSON null");
    }

    // 先按键路由握手和终结帧，外会话的能力、错误或原因不参与本次裁决。
    private static string? FrameSessionId(JsonElement root) =>
        root.TryGetProperty("sessionId", out var id) ? id.GetString() : null;

    private bool IsOwnSession(string? frameSessionId)
    {
        if (string.Equals(frameSessionId, sessionId, StringComparison.Ordinal))
        {
            return true;
        }

        Interlocked.Increment(ref droppedMismatchedSession);
        return false;
    }

    /// <summary>0x93 Caption：映射为 <see cref="RealtimeCaptionEvent"/>；phase == "final" 视为终稿。</summary>
    private void OnCaptionFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.CaptionPayload);
        if (!IsOwnSession(p.SessionId)) return;

        var caption = new AssistantCaption(p.SessionId, p.ResponseId, p.TurnId, p.Text,
            string.Equals(p.Phase, "final", StringComparison.Ordinal), DateTimeOffset.UtcNow);
        PublishEvent(new RealtimeCaptionEvent(p.SessionId, caption));
    }

    /// <summary>0x94 OutputInterrupted：映射为 <see cref="RealtimeOutputInterruptedEvent"/>；reason 原样传递。</summary>
    private void OnOutputInterruptedFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.OutputInterruptedPayload);
        if (!IsOwnSession(p.SessionId)) return;

        PublishEvent(new RealtimeOutputInterruptedEvent(p.SessionId, p.ResponseId, p.TurnId, p.Reason));
    }

    /// <summary>0x95 ResponseDone：映射为 <see cref="RealtimeResponseDoneEvent"/>；status 原样传递。</summary>
    private void OnResponseDoneFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ResponseDonePayload);
        if (!IsOwnSession(p.SessionId)) return;

        PublishEvent(new RealtimeResponseDoneEvent(p.SessionId, p.ResponseId, p.Status));
    }

    /// <summary>0x96 ToolCall：映射为 <see cref="RealtimeToolCallEvent"/>；参数为 JSON 对象文本，原样传递。</summary>
    private void OnToolCallFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ToolCallPayload);
        if (!IsOwnSession(p.SessionId)) return;

        var call = new AssistantToolCall(p.SessionId, p.ResponseId, p.CallId, p.Name, p.Arguments);
        PublishEvent(new RealtimeToolCallEvent(p.SessionId, call));
    }

    private void OnFailedFrame(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        // 无 ID 的进程级失败只归属这条 stdout 绑定的唯一实例。
        string? id = FrameSessionId(root);
        if (!string.IsNullOrEmpty(id) && !IsOwnSession(id)) return;
        if (_phase is SessionPhase.Closing or SessionPhase.Ended) return;

        var p = root.Deserialize(RealtimeJsonContext.Default.FailedPayload);
        if (p?.Message is null) throw new JsonException("Invalid realtime failure.");
        string code = p.Code.ToString(CultureInfo.InvariantCulture);
        var failure = new RealtimeFailedEvent(sessionId, code, p.Message, !p.Recoverable);
        lock (_eventGate)
        {
            if (_phase is SessionPhase.Closing or SessionPhase.Ended) return;
            if (_phase == SessionPhase.Opening && CheckInterruptionUnderGate()) return;

            RevokeUnderGate(new IOException($"{code}: {p.Message}"));
            if (!eventChannel.Writer.TryWrite(failure)) _pendingFailure = failure;
        }
    }

    private bool OnClosedFrame(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (!IsOwnSession(FrameSessionId(root))) return false;
        var p = root.Deserialize(RealtimeJsonContext.Default.ClosedPayload);
        if (p?.Reason is null) throw new JsonException("Invalid realtime close reason.");

        lock (_eventGate)
        {
            if (_phase == SessionPhase.Ended) return true;
            ProviderInputDropped = root.TryGetProperty("inputDropped", out _) ? p.InputDropped : null;
            ProviderOutputDropped = root.TryGetProperty("outputDropped", out _) ? p.OutputDropped : null;
            SealEventsUnderGate(new IOException($"Closed before Ready: {p.Reason}"),
                new RealtimeClosedEvent(sessionId, p.Reason));
            return true;
        }
    }

    // 单独排空 stderr 防止管道反压；永远不把诊断流拼入协议错误或启动结果。
    private static async Task DrainStderrAsync(Process target, CancellationToken ct)
    {
        try
        {
            await target.StandardError.BaseStream.CopyToAsync(Stream.Null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            // 诊断流随进程或会话结束，不能影响 stdout 的结算。
        }
    }

    private partial ValueTask DisposeCoreAsync()
    {
        lock (_eventGate)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            if (_phase == SessionPhase.New) _pumpsRegistered.TrySetResult();
            SealEventsUnderGate(new ObjectDisposedException(nameof(RealtimeProviderProcessHost)));
            CancelHangUpWriteUnderGate();
            StopTransportUnderGate();
        }

        // 第一次释放也可能来自撤权回调，不让回调、卡写或进程回收进入调用方的等待链。
        _ = ObserveAsync(FinishDisposalAsync());
        return ValueTask.CompletedTask;
    }

    private void StopTransportUnderGate()
    {
        _stopTransport ??= Task.Run(async () =>
        {
            // 进程创建不持锁；释放与之并发时也必须回收刚发布的进程。
            await _pumpsRegistered.Task.ConfigureAwait(false);
            if (process is { } target)
            {
                StopProvider(target);
            }
            else
            {
                try
                {
                    _stdin?.Dispose();
                }
                finally
                {
                    _stdout?.Dispose();
                }
            }
        });
    }

    private async Task FinishDisposalAsync()
    {
        await ObserveAsync(_stopTransport!).ConfigureAwait(false);
        await ObserveAsync(_revocation, readLoop, writeLoop, _stderrLoop).ConfigureAwait(false);
        // 打断绕过写泵，等最后一个写锁使用者退出后再释放资源。
        await stdinWriteLock.WaitAsync().ConfigureAwait(false);
        stdinWriteLock.Release();
        lifetimeCts.Dispose();
        _business.Source.Dispose();
        _hangUpWrites?.Dispose();
        process?.Dispose();
        process = null;
    }

    private static void StopProvider(Process target)
    {
        // 阻塞写期间关闭 StreamWriter 可能再次刷新，先断开对端。
        try
        {
            if (!target.HasExited)
            {
                target.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // 进程已退出或无法终止。
        }

        try
        {
            target.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // stdin 已关闭或进程已退出。
        }
    }
}
