namespace Netor.Sayinput.Infrastructure.Realtime;

public sealed partial class RealtimeProviderProcessHost
{
    // 只保护本地管道排队、写入和刷新。非挂断写完后等待 Closed 没有截止（策划 05 §11）。
    private static readonly TimeSpan StoppedWriteBudget = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HangUpBudget = TimeSpan.FromSeconds(6); // 协议 05 §6，含在途启动。
    private readonly TaskCompletionSource _sessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ITimer? _closeTimer;
    private OutboundControlFrame? _stoppedClose;
    private Task? _stoppedFlush;
    private bool _registeringStoppedFlush;
    private long _stoppedTimestamp;
    private long? _hangUpTimestamp;
    private int _hangUpWaiters;
    private CancellationTokenSource? _hangUpWrites;

    private bool TryQueueStoppedUnderGate()
    {
        var frame = new OutboundControlFrame(EncodeClose("stopped"));
        _stoppedTimestamp = _clock.GetTimestamp();
        if (EnqueueControlUnderGate(frame) != ControlAdmission.Enqueued) return false;
        _stoppedClose = frame;
        return true;
    }

    // 默认流已写完整帧；替代委托则一次接管写入和刷新。只登记原任务，不等写泵续体。
    private Task StartFlushAsync(byte[] frame, CancellationToken ct, Func<byte[], CancellationToken, Task>? writeFrame = null)
    {
        bool registering = TryBeginStoppedFlush(frame, ct);
        Task? flush = null;
        try
        {
            flush = writeFrame is null ? _stdin!.FlushAsync(ct) : writeFrame(frame, ct);
            return flush;
        }
        finally
        {
            if (registering) RegisterStoppedFlush(frame, flush);
        }
    }

    private bool TryBeginStoppedFlush(byte[] frame, CancellationToken ct)
    {
        if (frame[0] != RealtimeFrameType.SessionClose) return false;
        lock (_eventGate)
        {
            // 写入可能已耗尽原预算；若终结已清掉帧引用，也要在调用前检查取消。
            if (frame == _stoppedClose?.Bytes) UpdateCloseTimerUnderGate();
            ct.ThrowIfCancellationRequested();
            if (_phase != SessionPhase.Closing || frame != _stoppedClose?.Bytes) return false;
            _registeringStoppedFlush = true;
            return true;
        }
    }

    private void RegisterStoppedFlush(byte[] frame, Task? flush)
    {
        lock (_eventGate)
        {
            if (_phase != SessionPhase.Closing || frame != _stoppedClose?.Bytes) return;
            _stoppedFlush = flush;
            _registeringStoppedFlush = false;
            // 同步抛错交给写端封口；否则立即按原截止裁决，即便回调已派发过。
            if (flush is not null) UpdateCloseTimerUnderGate();
        }
    }

    private void CancelHangUpWriteUnderGate()
    {
        if (_hangUpWrites is { IsCancellationRequested: false } writes)
        {
            _revocation = ObserveAsync(_revocation, writes.CancelAsync());
        }
    }

    private bool BeginHangUp(CancellationToken ct)
    {
        long requestedAt = _clock.GetTimestamp();
        lock (_eventGate)
        {
            ct.ThrowIfCancellationRequested();
            if (_phase is not (SessionPhase.Preparing or SessionPhase.Opening or SessionPhase.Active) ||
                WriteFailureCount != 0) return false;

            // 先登记挂断，再复核在途启动；即使转入收尾也共享最早请求的截止。
            _hangUpTimestamp = Math.Min(requestedAt, _hangUpTimestamp ?? requestedAt);
            if (!IsStarted && CheckInterruptionUnderGate()) return false;
            UpdateCloseTimerUnderGate();
            if (_phase == SessionPhase.Ended) return false;
            _hangUpWaiters++;
            return true;
        }
    }

    private bool TryQueueHangUp(OutboundControlFrame frame, CancellationToken ct)
    {
        lock (_eventGate)
        {
            UpdateCloseTimerUnderGate();
            ct.ThrowIfCancellationRequested();
            // 只共享截止，不合并控制帧；每次挂断仍参加原有 FIFO 的容量裁决。
            if (!IsStarted || EnqueueControlUnderGate(frame) != ControlAdmission.Enqueued) return false;
            _hangUpWrites ??= new CancellationTokenSource();
            return true;
        }
    }

    private void EndHangUpWait(CancellationToken ct)
    {
        lock (_eventGate)
        {
            // 最后一名调用方在入队前取消可撤回挂断；若启动已转入收尾，仍取两个截止中较早者。
            if (--_hangUpWaiters == 0 && _hangUpWrites is null && _hangUpTimestamp.HasValue &&
                (ct.IsCancellationRequested || _phase != SessionPhase.Closing))
            {
                // 只允许撤回尚未到期的等待，不能趁超时回调迟到复活本次启动。
                if (RemainingHangUpUnderGate(_clock.GetTimestamp()) > TimeSpan.Zero) _hangUpTimestamp = null;
                UpdateCloseTimerUnderGate();
            }
        }
    }

    private CancellationToken BeginCloseWrite(bool cleanup, CancellationToken ct)
    {
        lock (_eventGate)
        {
            // 等写锁也消耗预算；即使定时回调迟到，也不能越过截止再拼一帧。
            UpdateCloseTimerUnderGate();
            ct.ThrowIfCancellationRequested();
            // 挂断超时靠断开传输结束在途写，不让挂断等待依赖写操作响应取消。
            return cleanup ? ct : _hangUpWrites!.Token;
        }
    }

    private void CheckCloseTimer()
    {
        lock (_eventGate)
        {
            UpdateCloseTimerUnderGate();
        }
    }

    // 回调只负责唤醒。每次都按当前在途帧、阶段和原始单调起点裁决，包括撤表前已派发的回调。
    private void UpdateCloseTimerUnderGate()
    {
        if (_phase == SessionPhase.Ended) return;

        var remaining = RemainingCloseBudgetUnderGate();
        if (remaining is null)
        {
            // 取得任务期间只暂缓写超时，不能撤表丢掉待登记的帧。
            if (!_registeringStoppedFlush) StopCloseTimerUnderGate();
            return;
        }

        if (remaining.Value <= TimeSpan.Zero)
        {
            var timeout = new TimeoutException("Realtime close timed out.");
            // 挂断到期是本地终结，不是活动读端损坏。未决启动仍由原启动裁决保留首因。
            if (IsStarted) RevokeUnderGate(timeout, cancelHangUpWrite: false);
            SealEventsUnderGate(timeout, abort: true);
            return;
        }

        _closeTimer ??= _clock.CreateTimer(static state => ((RealtimeProviderProcessHost)state!).CheckCloseTimer(),
            this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        // 系统计时器向下取整到毫秒；早醒仅补余量，不重置起点。
        var due = _clock == TimeProvider.System
            ? TimeSpan.FromMilliseconds(Math.Ceiling(remaining.Value.TotalMilliseconds))
            : remaining.Value;
        _closeTimer.Change(due, Timeout.InfiniteTimeSpan);
    }

    private TimeSpan? RemainingHangUpUnderGate(long now) =>
        _hangUpTimestamp is long start ? HangUpBudget - _clock.GetElapsedTime(start, now) : null;

    private TimeSpan? RemainingCloseBudgetUnderGate()
    {
        long now = _clock.GetTimestamp();
        TimeSpan? remaining = RemainingHangUpUnderGate(now);
        if (_phase == SessionPhase.Closing && _stoppedClose is not null && !_registeringStoppedFlush)
        {
            if (_stoppedFlush is { IsCompletedSuccessfully: true })
            {
                _stoppedClose = null;
                _stoppedFlush = null;
            }
            else
            {
                var writeLeft = StoppedWriteBudget - _clock.GetElapsedTime(_stoppedTimestamp, now);
                if (remaining is null || writeLeft < remaining.Value) remaining = writeLeft;
            }
        }

        return remaining;
    }

    private void StopCloseTimerUnderGate()
    {
        _closeTimer?.Dispose();
        _closeTimer = null;
        _hangUpTimestamp = null;
        _stoppedClose = null;
        _stoppedFlush = null;
        _registeringStoppedFlush = false;
    }
}
