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

    private void CheckOpening(SessionPhase? timerPhase = null)
    {
        lock (_eventGate)
        {
            if (_phase is not (SessionPhase.Preparing or SessionPhase.Opening)) return;
            if (timerPhase is null) CheckInterruptionUnderGate(); // 启动令牌取消。
            else if (timerPhase == _phase) ArmStartupTimerUnderGate();
        }
    }

    private TimeSpan RemainingStartupUnderGate(long now)
    {
        if (_phase == SessionPhase.Opening) return OpeningBudget - _clock.GetElapsedTime(_openingTimestamp, now);
        return _warmingTimestamp is long start ? WarmingBudget - _clock.GetElapsedTime(start, now) : WarmingBudget;
    }

    // 回调只能给自己的阶段补余量；已派发的预热回调不能改动 Opening 的定时器。
    private bool ArmStartupTimerUnderGate()
    {
        long now = _clock.GetTimestamp();
        if (CheckInterruptionUnderGate(now)) return false;
        var remaining = RemainingStartupUnderGate(now);
        var due = _clock == TimeProvider.System
            ? TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds))
            : remaining;
        var timer = _phase == SessionPhase.Preparing ? _warmingTimer : _openingTimer;
        timer!.Change(due, Timeout.InfiniteTimeSpan);
        return true;
    }

    private Exception? StartupInterruptionUnderGate(long now)
    {
        var remaining = RemainingStartupUnderGate(now);
        if (RemainingHangUpUnderGate(now) is { } closeLeft && closeLeft <= TimeSpan.Zero && closeLeft < remaining)
        {
            return new TimeoutException("Realtime close timed out.");
        }

        if (remaining <= TimeSpan.Zero)
        {
            return new TimeoutException(_phase == SessionPhase.Preparing
                ? "Realtime provider warm-up timed out."
                : "Realtime SessionOpen timed out before Ready.");
        }

        return _startToken.IsCancellationRequested ? new OperationCanceledException(_startToken) : null;
    }

    private bool CheckInterruptionUnderGate(long? timestamp = null)
    {
        long now = timestamp ?? _clock.GetTimestamp();
        if (StartupInterruptionUnderGate(now) is not { } cause) return false;

        // 预热未交写或挂断已到期时直接断流。否则仅在完整帧边界追加收尾帧。
        if (_phase == SessionPhase.Opening && (RemainingHangUpUnderGate(now) ?? TimeSpan.MaxValue) > TimeSpan.Zero &&
            OpenFlushed.IsCompletedSuccessfully && !_openingControlInFlight && WriteFailureCount == 0 &&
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

    // 在读泵启动前预留 stdin 首写位置。等待交写不持业务锁，读泵不等写入或刷新。
    private async Task OpenAndWriteAsync(byte[] open)
    {
        if (!await TryWriteOpenAsync(open).ConfigureAwait(false))
        {
            // Ready 可能早于 Open 刷新。写泵没有接手时，已接纳的控制帧也须结清。
            lock (_eventGate)
            {
                CompleteControlsUnderGate(null);
            }
            return;
        }

        // 允许 Opening 期间先送 StopInput。其余业务入口仍由 Active 限定。
        await WriteLoopAsync(lifetimeCts.Token).ConfigureAwait(false);
    }

    private async Task<bool> TryWriteOpenAsync(byte[] open)
    {
        try
        {
            await stdinWriteLock.WaitAsync(BusinessRevoked).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (BusinessRevoked.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            if (!await _openHandoff.Task.ConfigureAwait(false)) return false;
            lock (_eventGate)
            {
                if (_phase == SessionPhase.Opening)
                {
                    if (CheckInterruptionUnderGate()) return false;
                }
                else
                {
                    // 同一批下行可紧接 0x91；Active 仍须完成唯一一次首写。
                    if (IsStarted && _hangUpTimestamp.HasValue) UpdateCloseTimerUnderGate();
                    if (!IsStarted) return false;
                }
            }

            // 原有 FrameWriteOverride 只接管写泵和打断，不拦截 0x10。
            await WriteToStdinAsync(open, BusinessRevoked).ConfigureAwait(false);
            lock (_eventGate)
            {
                _openFlushed.TrySetResult();
                if (_phase == SessionPhase.Opening && _inputStopRequested)
                {
                    EnqueueInputStoppedUnderGate();
                }

                if (_phase == SessionPhase.Opening) CheckInterruptionUnderGate();
            }
        }
        catch (Exception ex)
        {
            SealFailedWriter(ex, open: true);
            return false;
        }
        finally
        {
            stdinWriteLock.Release();
        }

        return true;
    }

    private async Task<bool> WriteQueuedControlAsync(byte[] frame)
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
        bool written = await WriteFrameAsync(frame, token, closing: cleanup).ConfigureAwait(false);
        if (opening || cleanup)
        {
            lock (_eventGate)
            {
                _openingControlInFlight = false;
                if (frame == _stoppedClose?.Bytes) UpdateCloseTimerUnderGate();
            }
        }

        return written;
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
            if (!OpenFlushed.IsCompletedSuccessfully && _inputStopRequested)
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
        _openHandoff.TrySetResult(false);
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
