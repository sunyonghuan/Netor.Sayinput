using System.Text.Json;

namespace Netor.Sayinput.Infrastructure.Realtime;

public sealed partial class RealtimeProviderProcessHost
{
    private static readonly TimeSpan WarmingBudget = TimeSpan.FromSeconds(30);
    private readonly TaskCompletionSource<bool> _openHandoff = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ITimer? _warmingTimer;
    private long? _warmingTimestamp;

    private void BeginWarming(byte[] open)
    {
        lock (_eventGate)
        {
            if (_phase != SessionPhase.Preparing) return;
            _warmingTimer = _clock.CreateTimer(static state =>
                ((RealtimeProviderProcessHost)state!).CheckOpening(SessionPhase.Preparing),
                this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _openingTimer = _clock.CreateTimer(static state =>
                ((RealtimeProviderProcessHost)state!).CheckOpening(SessionPhase.Opening),
                this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (!ArmStartupTimerUnderGate()) return;
        }

        // 两个任务都在 StartAsync 的登记屏障前发布；屏障不等待任一握手结果。
        writeLoop = OpenAndWriteAsync(open);
        readLoop = Task.Run(() => ReadLoopAsync(_stdout!, lifetimeCts.Token));
    }

    // 预热时尚无会话。只路由进程状态和归属本进程的失败，绝不投影事件或终帧计数。
    private void OnWarmingFrame(byte type, byte[] payload)
    {
        if (type == RealtimeFrameType.Pong)
        {
            if (payload.Length != 0) throw new InvalidDataException("Invalid realtime Pong.");
            return;
        }

        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        string? id = FrameSessionId(root);
        if (!string.IsNullOrEmpty(id) && !IsOwnSession(id)) return;

        if (type == RealtimeFrameType.ProcessState)
        {
            OnProcessState(root);
            return;
        }

        lock (_eventGate)
        {
            if (_phase != SessionPhase.Preparing || CheckInterruptionUnderGate()) return;
            switch (type)
            {
                case RealtimeFrameType.Ready:
                    Interlocked.Increment(ref _ignoredReady);
                    break;
                case RealtimeFrameType.Failed:
                case RealtimeFrameType.Closed when !string.IsNullOrEmpty(id):
                    SealEventsUnderGate(new IOException("Realtime provider failed during warm-up."), abort: true);
                    break;
            }
        }
    }

    private void OnProcessState(JsonElement root)
    {
        var status = root.Deserialize(RealtimeJsonContext.Default.ProcessStatePayload);
        if (status is null || root.EnumerateObject().Count(p => p.NameEquals("state")) != 1 ||
            (status.Progress is double progress && !double.IsFinite(progress)))
        {
            throw new InvalidDataException("Invalid realtime process state.");
        }

        lock (_eventGate)
        {
            if (_phase != SessionPhase.Preparing) return;
            // 同一次采样既裁决 30 秒正点，也作为交写起点。线程池排队与刷新均计入 5 秒。
            long now = _clock.GetTimestamp();
            if (CheckInterruptionUnderGate(now)) return;
            switch (status.State)
            {
                case "warming":
                    return;
                case "ready":
                    _openingTimestamp = now;
                    _phase = SessionPhase.Opening;
                    _openHandoff.TrySetResult(true);
                    _warmingTimer!.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    ArmStartupTimerUnderGate();
                    return;
                case "unavailable":
                    SealEventsUnderGate(new IOException("Realtime provider unavailable."), abort: true);
                    return;
                default:
                    SealEventsUnderGate(new InvalidDataException("Invalid realtime process state."), abort: true);
                    return;
            }
        }
    }

    // 只保留故障类别。流异常的内层异常和 JSON 路径都可能含有未受信任的配置内容。
    private static Exception WarmingReadError(Exception error) => error switch
    {
        EndOfStreamException => new EndOfStreamException("Incomplete realtime warm-up frame."),
        JsonException or InvalidDataException => new InvalidDataException("Invalid realtime warm-up frame."),
        _ => new IOException("Cannot read realtime provider warm-up frame."),
    };
}
