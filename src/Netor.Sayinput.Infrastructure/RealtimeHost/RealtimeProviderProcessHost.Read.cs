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
    private Task? _revocation;
    private RealtimeFailedEvent? _pendingOverload;
    private long droppedMismatchedSession;
    private int _ready;
    private bool _disposed;

    /// <summary>只撤销工具及上行业务，不取消上层用于排空已接纳字幕的枚举令牌。</summary>
    public CancellationToken BusinessRevoked => _business.Token;

    internal long DroppedMismatchedSessionCount => Interlocked.Read(ref droppedMismatchedSession);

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

        // 过载失败不占队列槽位，排空后只允许一个枚举者领取一次。
        ct.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _pendingOverload, null) is { } failure)
        {
            yield return failure;
        }
    }

    // 与判满共用临界区，避免在 TryWrite 失败和撤权之间放行旧工具；在途工具由上层按令牌取消。
    private bool CanDeliverTool()
    {
        lock (_eventGate)
        {
            return _revocation is null;
        }
    }

    private void PublishEvent(RealtimeEvent item)
    {
        lock (_eventGate)
        {
            if (_revocation is not null)
            {
                return;
            }

            if (item is RealtimeClosedEvent closed)
            {
                _ = SealEventsUnderGate(overloaded: false, closed);
            }
            else if (!eventChannel.Writer.TryWrite(item))
            {
                _ = SealEventsUnderGate(overloaded: true);
            }
        }
    }

    private void FailOverloaded()
    {
        lock (_eventGate)
        {
            _ = SealEventsUnderGate(overloaded: true);
        }
    }

    private Task SealEventsUnderGate(bool overloaded, RealtimeClosedEvent? closed = null)
    {
        if (_revocation is not null)
        {
            return _revocation;
        }

        // 读者取帧不持锁。CancelAsync 先同步撤权、异步执行回调，再发布 Closed（含 EOF）。
        Volatile.Write(ref _started, 0);
        _revocation = ObserveAsync(_business.Source.CancelAsync(), lifetimeCts?.CancelAsync() ?? Task.CompletedTask);
        if (overloaded || (closed is not null && !eventChannel.Writer.TryWrite(closed)))
        {
            _pendingOverload = new RealtimeFailedEvent(sessionId, "Overloaded", "Realtime queue overloaded.", Fatal: true);
        }

        eventChannel.Writer.TryComplete();
        return _revocation;
    }

    // 无需等到 Dispose 才观察回调异常；异常不改变已裁决的终态，也不能跳过后续清理。
    private static async Task ObserveAsync(params Task[] tasks) =>
        await Task.WhenAll(tasks).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var target = process ?? throw new InvalidOperationException($"实时会话 {sessionId} 尚未启动 Provider 进程");
        var stdout = target.StandardOutput.BaseStream;
        var header = new byte[RealtimeFrameType.HeaderLength];
        var unknownStreak = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // 帧头或载荷截断时 ReadExactlyAsync 抛出 EndOfStreamException，统一按 EOF 收尾。
                await stdout.ReadExactlyAsync(header, ct).ConfigureAwait(false);
                var parse = RealtimeFrameCodec.TryReadHeader(header, out var type, out var payloadLength, out _);
                if (parse != RealtimeFrameParseResult.Success)
                {
                    break;
                }

                var payload = new byte[payloadLength];
                await stdout.ReadExactlyAsync(payload, ct).ConfigureAwait(false);
                if (!RealtimeFrameType.IsKnown(type))
                {
                    // 未知帧跳过载荷；连续超过上限才判协议错误（05 §3）。
                    if (++unknownStreak > RealtimeFrameType.MaxConsecutiveUnknownFrames)
                    {
                        break;
                    }

                    continue;
                }

                unknownStreak = 0;
                switch (type)
                {
                    case RealtimeFrameType.Ready: OnReadyFrame(payload); break;
                    case RealtimeFrameType.Caption: OnCaptionFrame(payload); break;
                    case RealtimeFrameType.OutputInterrupted: OnOutputInterruptedFrame(payload); break;
                    case RealtimeFrameType.ResponseDone: OnResponseDoneFrame(payload); break;
                    case RealtimeFrameType.ToolCall: OnToolCallFrame(payload); break;
                    case RealtimeFrameType.Failed: OnFailedFrame(payload); break;
                    case RealtimeFrameType.Closed: OnClosedFrame(payload); return;
                    // ProcessState / Pong 不产出事件。
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 生命周期结束：正常退出。
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or JsonException)
        {
            // stdout 已不可读，或载荷不是合法 JSON：终止通道。
        }
        finally
        {
            // 只有活动读端意外退出才补 EOF；过载、正常关闭和释放已自行封口。
            if (!ct.IsCancellationRequested)
            {
                PublishEvent(new RealtimeClosedEvent(sessionId, DescribeEof()));
            }
        }
    }

    private static T Deserialize<T>(byte[] payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        return JsonSerializer.Deserialize(payload, typeInfo)
            ?? throw new JsonException("下行载荷为 JSON null");
    }

    private bool IsOwnSession(string? frameSessionId)
    {
        if (string.Equals(frameSessionId, sessionId, StringComparison.Ordinal))
        {
            return true;
        }

        Interlocked.Increment(ref droppedMismatchedSession);
        return false;
    }

    /// <summary>0x91 Ready：不产出事件，仅标记会话建连完成；sessionId 不一致的 Ready 忽略。</summary>
    private void OnReadyFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ReadyPayload);
        if (IsOwnSession(p.SessionId))
        {
            Volatile.Write(ref _ready, 1);
        }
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

    /// <summary>0x97 Failed：映射为 <see cref="RealtimeFailedEvent"/>；不做 sessionId 校验，载荷 sessionId 缺失时回退本实例。</summary>
    private void OnFailedFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.FailedPayload);
        var detail = WaitStderrTail();
        var message = detail.Length > 0 ? p.Message + "｜stderr: " + detail : p.Message;
        PublishEvent(new RealtimeFailedEvent(p.SessionId ?? sessionId,
            p.Code.ToString(CultureInfo.InvariantCulture), message, !p.Recoverable));
    }

    /// <summary>0x98 Closed：映射为 <see cref="RealtimeClosedEvent"/>；不做 sessionId 校验。</summary>
    private void OnClosedFrame(byte[] payload)
    {
        var p = Deserialize(payload, RealtimeJsonContext.Default.ClosedPayload);
        PublishEvent(new RealtimeClosedEvent(p.SessionId, p.Reason));
    }

    /// <summary>持续读取子进程 stderr，只保留末尾若干字符供关闭原因诊断；不写日志、不抛异常。</summary>
    private async Task DrainStderrAsync(Process target)
    {
        try
        {
            var buf = new byte[1024];
            while (true)
            {
                var read = await target.StandardError.BaseStream.ReadAsync(buf).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var text = System.Text.Encoding.UTF8.GetString(buf, 0, read);
                lock (_stderrGate)
                {
                    _stderrTail.Append(text);
                    if (_stderrTail.Length > StderrTailMax)
                    {
                        _stderrTail.Remove(0, _stderrTail.Length - StderrTailMax);
                    }
                }
            }
        }
        catch (Exception)
        {
            // 诊断通道失败不影响会话。
        }
    }

    private string WaitStderrTail()
    {
        // stderr 独立于 stdout，失败原因可能晚于 Failed 帧到达。
        Thread.Sleep(400);
        return StderrTail();
    }

    private string StderrTail()
    {
        lock (_stderrGate)
        {
            return _stderrTail.ToString().Trim();
        }
    }

    /// <summary>把「stdout 提前结束」翻译成带退出码与 stderr 尾部的关闭原因，便于上层日志定位。</summary>
    private string DescribeEof()
    {
        var tail = StderrTail();
        var code = -1;
        try
        {
            code = process?.HasExited == true ? process.ExitCode : -1;
        }
        catch (Exception)
        {
            // 进程句柄已释放：按未知退出码处理。
        }

        if (code == 0 && tail.Length == 0)
        {
            return "eof";
        }

        var summary = "eof(exit=" + code + (tail.Length > 0 ? ", stderr=" + tail : string.Empty) + ")";
        return summary.Length > 600 ? summary[..600] : summary;
    }

    private partial ValueTask DisposeCoreAsync()
    {
        Task revocation;
        lock (_eventGate)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            revocation = SealEventsUnderGate(overloaded: false);
        }

        // 首次释放也可能由撤权回调同步等待。立即停进程，回调和泵的收尾不进入释放的等待链。
        var target = process;
        StopProvider(target);
        _ = ObserveAsync(FinishDisposalAsync(target, revocation));
        return ValueTask.CompletedTask;
    }

    private async Task FinishDisposalAsync(Process? stopped, Task revocation)
    {
        // 越过在途 StartAsync，确保泵已登记；补停撤权时尚未发布的进程和生命周期令牌。
        await stateLock.WaitAsync().ConfigureAwait(false);
        stateLock.Release();
        if (process != stopped)
        {
            StopProvider(process);
        }

        var cancellation = lifetimeCts?.CancelAsync() ?? Task.CompletedTask;
        await ObserveAsync(revocation, cancellation, readLoop, writeLoop).ConfigureAwait(false);
        // 打断绕过写泵。两个信号量只用异步互斥，未创建等待句柄，随宿主回收以免与迟到的 Wait/Release 竞争。
        await stdinWriteLock.WaitAsync().ConfigureAwait(false);
        stdinWriteLock.Release();
        lifetimeCts?.Dispose();
        lifetimeCts = null;
        _business.Source.Dispose();
        process?.Dispose();
        process = null;
    }

    private static void StopProvider(Process? target)
    {
        try
        {
            target?.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // stdin 已关闭或进程已退出。
        }

        try
        {
            if (target is { HasExited: false })
            {
                target.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // 进程已退出或无法终止。
        }
    }
}
