using System.Text.Json;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Infrastructure.Realtime;

public sealed partial class RealtimeProviderProcessHost
{
    private static readonly TimeSpan OpeningBudget = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _clock = TimeProvider.System;
    private readonly TaskCompletionSource _opening = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _openFlushed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile SessionPhase _phase;
    private volatile AssistantAudioDirection _direction;
    private CancellationToken _startToken;
    private ITimer? _openingTimer;
    private long _openingTimestamp;
    private bool _outputEnabled;
    private bool _openingControlInFlight;
    private long _ignoredReady;

    // 实例即代次，阶段只前进。_opening 记录历史启动结果，_phase 表示现在还能做什么。
    private enum SessionPhase { New, Preparing, Opening, Active, Closing, Ended }

    // 仅代表 0x10 已写完，测试可据此在确定的帧边界推进时钟或投递下行帧。
    internal Task OpenFlushed => _openFlushed.Task;

    internal long IgnoredReadyCount => Interlocked.Read(ref _ignoredReady);

    private void BeginOpening(byte[] open)
    {
        _openingTimer = _clock.CreateTimer(static state => ((RealtimeProviderProcessHost)state!).CheckOpening(),
            this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        lock (_eventGate)
        {
            if (_phase != SessionPhase.Preparing || CheckInterruptionUnderGate())
            {
                return;
            }

            // 交写前登记，线程池排队、写入、刷新和等待响应共享同一起点。
            _openingTimestamp = _clock.GetTimestamp();
            _phase = SessionPhase.Opening;
            _openingTimer.Change(OpeningBudget, Timeout.InfiniteTimeSpan);
            writeLoop = Task.Run(() => OpenAndWriteAsync(open));
        }
    }

    private void CheckOpening()
    {
        lock (_eventGate)
        {
            if (_phase is not (SessionPhase.Preparing or SessionPhase.Opening) || CheckInterruptionUnderGate())
            {
                return;
            }

            // 系统计时器可能按毫秒向下取整，早醒只补剩余时间。
            if (_phase == SessionPhase.Opening)
            {
                var remaining = OpeningBudget - _clock.GetElapsedTime(_openingTimestamp);
                _openingTimer!.Change(TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(remaining.TotalMilliseconds))),
                    Timeout.InfiniteTimeSpan);
            }
        }
    }

    private Exception? OpeningInterruptionUnderGate()
    {
        if (_phase == SessionPhase.Opening && _clock.GetElapsedTime(_openingTimestamp) >= OpeningBudget)
        {
            return new TimeoutException("Realtime SessionOpen timed out before Ready.");
        }

        return _startToken.IsCancellationRequested ? new OperationCanceledException(_startToken) : null;
    }

    private bool CheckInterruptionUnderGate()
    {
        // 挂断可能早于 Open 交写；不能等迟到的定时回调才发现已越过挂断截止。
        if (_hangUpTimestamp.HasValue)
        {
            UpdateCloseTimerUnderGate();
            if (_phase == SessionPhase.Ended) return true;
        }

        if (OpeningInterruptionUnderGate() is not { } cause)
        {
            return false;
        }

        // Opening 期间 FIFO 中至多有一条 0x12。只在帧边界追加 0x15，撤权后只准排空这两帧。
        if (OpenFlushed.IsCompletedSuccessfully && !_openingControlInFlight && WriteFailureCount == 0 &&
            TryQueueStoppedUnderGate())
        {
            RevokeUnderGate(cause);
            UpdateCloseTimerUnderGate();
        }
        else
        {
            // 未交写或可能只写了半帧，不能再拼接 SessionClose。
            SealEventsUnderGate(cause, abort: true);
        }

        return true;
    }

    // 独占写端交付 Open；另起读泵，不能让慢写、同步读或应用层枚举阻塞启动裁决。
    private async Task OpenAndWriteAsync(byte[] open)
    {
        try
        {
            await stdinWriteLock.WaitAsync(BusinessRevoked).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (BusinessRevoked.IsCancellationRequested)
        {
            return;
        }

        try
        {
            lock (_eventGate)
            {
                if (_phase != SessionPhase.Opening || CheckInterruptionUnderGate()) return;
                readLoop = Task.Run(() => ReadLoopAsync(_stdout!, lifetimeCts.Token));
            }

            // 原有 FrameWriteOverride 只接管写泵和打断，不拦截 0x10。
            await WriteToStdinAsync(open, BusinessRevoked).ConfigureAwait(false);
            lock (_eventGate)
            {
                _openFlushed.TrySetResult();
                if (_phase == SessionPhase.Opening && _inputPhase == InputPhase.Stopped)
                {
                    EnqueueInputStoppedUnderGate();
                }

                if (_phase == SessionPhase.Opening) CheckInterruptionUnderGate();
            }
        }
        catch (Exception ex)
        {
            SealFailedWriter(ex, open: true);
            return;
        }
        finally
        {
            stdinWriteLock.Release();
        }

        // 允许 Opening 期间先送 StopInput。其余业务入口仍由 Active 限定。
        await WriteLoopAsync(lifetimeCts.Token).ConfigureAwait(false);
    }

    private async Task WriteQueuedControlAsync(byte[] frame)
    {
        bool cleanup;
        bool opening;
        lock (_eventGate)
        {
            opening = _phase == SessionPhase.Opening;
            _openingControlInFlight = opening;
            cleanup = _stoppedClose is not null;
        }

        // 正常业务随 Failed 立即取消；本地放弃启动只排空已登记的停送和关闭。
        var token = cleanup ? lifetimeCts.Token : BusinessRevoked;
        await WriteFrameAsync(frame, token, closing: cleanup).ConfigureAwait(false);
        if (opening || cleanup)
        {
            lock (_eventGate)
            {
                _openingControlInFlight = false;
                if (frame == _stoppedClose?.Bytes) UpdateCloseTimerUnderGate();
            }
        }
    }

    private void OnReadyFrame(byte[] payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (!IsOwnSession(FrameSessionId(root))) return;
        if (_phase != SessionPhase.Opening)
        {
            Interlocked.Increment(ref _ignoredReady);
            return;
        }

        // 源生成 DTO 要求两键为必填布尔。显式 null 不能降级成无音频的成功。
        var ready = root.Deserialize(RealtimeJsonContext.Default.ReadyPayload);
        if (ready is null || ready.Capabilities is not { } caps || string.IsNullOrWhiteSpace(ready.Engine))
        {
            throw new JsonException("Invalid realtime Ready payload.");
        }

        lock (_eventGate)
        {
            // 解析耗时也算在预算内；即使定时器回调延迟，截止点仍优先于 Ready。
            if (_phase != SessionPhase.Opening || CheckInterruptionUnderGate())
            {
                Interlocked.Increment(ref _ignoredReady);
                return;
            }

            // Ready 可能先于本地 Flush 续体。由两者中先到的一方补排，确保先于挂断。
            if (!OpenFlushed.IsCompletedSuccessfully && _inputPhase == InputPhase.Stopped)
            {
                EnqueueInputStoppedUnderGate();
                if (_phase != SessionPhase.Opening) return;
            }

            _direction = (caps.InputAudio, caps.OutputAudio && _outputEnabled) switch
            {
                (true, true) => AssistantAudioDirection.Duplex,
                (true, false) => AssistantAudioDirection.Input,
                (false, true) => AssistantAudioDirection.Output,
                _ => AssistantAudioDirection.None,
            };
            _phase = SessionPhase.Active;
            _opening.TrySetResult();
        }
    }

    // Failed、宿主取消和超时均先撤业务，只有真正终结才取消读泵。
    private void RevokeUnderGate(Exception cause, bool cancelHangUpWrite = true)
    {
        if (_phase is SessionPhase.Closing or SessionPhase.Ended) return;

        bool pending = _phase is SessionPhase.Preparing or SessionPhase.Opening;
        _phase = SessionPhase.Closing;
        _revocation = ObserveAsync(_business.Source.CancelAsync());
        if (cancelHangUpWrite) CancelHangUpWriteUnderGate();
        _openFlushed.TrySetCanceled();
        if (!pending) return;

        if (cause is OperationCanceledException canceled)
        {
            _opening.TrySetCanceled(canceled.CancellationToken);
        }
        else
        {
            _opening.TrySetException(cause);
        }
    }
}
