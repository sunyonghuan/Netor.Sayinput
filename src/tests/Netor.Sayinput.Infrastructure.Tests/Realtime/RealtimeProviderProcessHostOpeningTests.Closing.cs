using System.Text.Json;
using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

public sealed partial class RealtimeProviderProcessHostOpeningTests
{
    private const int EventCapacity = 256; // 04 §5：终态不争用普通事件槽。
    private static readonly TimeSpan StoppedWriteLimit = TimeSpan.FromSeconds(2); // S6-L：只保护本地写入与刷新。

    [TestMethod]
    public async Task ReadAsync_DirectClosedAtCapacity_PreservesFifoAndOneRealClosed()
    {
        var terminal = await DrainAfterFullQueueAsync(Closed("shutdown"));
        AssertDrops(7, 11);
        Assert.AreEqual<RealtimeEvent>(new RealtimeClosedEvent(SessionId, "shutdown"), terminal,
            "满队直接收到同键 Closed 必须保留真实原因，不得改报 Overloaded");
    }

    [TestMethod]
    public async Task ReadAsync_Caption257_PreservesFifoAndOneFatalOverload()
    {
        var terminal = await DrainAfterFullQueueAsync(FinalCaption(EventCapacity + 1));
        AssertDrops();
        Assert.IsTrue(terminal is RealtimeFailedEvent { SessionId: SessionId, Code: "Overloaded", Fatal: true },
            $"第 257 条普通事件应触发唯一致命过载，实际：{terminal}");
    }

    private async Task<RealtimeEvent> DrainAfterFullQueueAsync(byte[] nextFrame)
    {
        await OpenAsync();
        await ActivateAsync();
        for (int i = 1; i <= EventCapacity; i++)
        {
            await _stdout.ProcessAsync(FinalCaption(i));
        }

        Assert.IsTrue(_host.IsStarted, "第 256 条处理完仍须处于 Active");
        Assert.IsFalse(_host.BusinessRevoked.IsCancellationRequested);
        var revoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = _host.BusinessRevoked.Register(() => revoked.TrySetResult());
        _stdout.Send(nextFrame);
        await revoked.Task.WaitAsync(Guard);
        // 撤权信号可能早于终态写入。撤权后停送经同一把锁返回，不发帧，也不让读者抢先腾出槽位。
        await Task.Run(_host.StopInput).WaitAsync(Guard);
        Assert.IsFalse(_host.IsStarted);
        var events = await _host.ReadAsync(CancellationToken.None).ToArrayAsync().AsTask().WaitAsync(Guard);

        Assert.HasCount(EventCapacity + 1, events, "256 条已接纳字幕后只能有一个终态");
        for (int i = 0; i < EventCapacity; i++)
        {
            Assert.IsInstanceOfType<RealtimeCaptionEvent>(events[i]);
            var item = (RealtimeCaptionEvent)events[i];
            Assert.AreEqual(SessionId, item.SessionId);
            Assert.IsTrue(item.Caption.IsFinal);
            Assert.AreEqual($"final-{i + 1}", item.Caption.Text, "终稿不得覆盖、重复或乱序");
        }

        return events[^1];
    }

    private static byte[] FinalCaption(int index) =>
        Encode(RealtimeFrameType.Caption, RealtimeJsonContext.Default.CaptionPayload, new CaptionPayload
        {
            SessionId = SessionId, ResponseId = $"r{index:D8}", TurnId = $"t{index:D8}",
            Seq = 0, Phase = "final", Text = $"final-{index}",
        });

    [TestMethod]
    [DataRow(true), DataRow(false)]
    public async Task StartAsync_InterruptedWithStalledClose_DisconnectsBeforeDispose(bool callerCanceled)
    {
        _stdin.HoldWrite(RealtimeFrameType.SessionClose);
        try
        {
            await InterruptFlushedOpenAsync(callerCanceled);
            Assert.IsTrue(_stdin.IsWriteBlocked, "必须卡在 0x15 实际写入处");
            Assert.IsFalse(_stdin.CloseFlushed.Task.IsCompleted);
            // 仅为越过卡写回收窗口的探测跨度，不为非挂断等待 Closed 定义新时限。
            await AdvanceAsync(TimeSpan.FromMinutes(1));
            await AssertDisconnectedAsync("0x15 卡写后已推进 60 s");
            await AssertEndedAsync(null);
        }
        finally
        {
            _stdin.ReleaseWrite();
        }
    }

    [TestMethod]
    [DataRow(true), DataRow(false)]
    public async Task StartAsync_InterruptedWithFlushedClose_WaitsForLateClosed(bool callerCanceled)
    {
        await InterruptFlushedOpenAsync(callerCanceled);
        await _stdin.CloseFlushed.Task.WaitAsync(Guard);

        // 05 §11 C 未批：已经写完 0x15 时不能把等待真实终帧当作卡写或挂断。
        await AdvanceAsync(TimeSpan.FromSeconds(7));
        Assert.IsFalse(_stdin.Disconnected.Task.IsCompleted, "非挂断不能在 6 s 后断流");
        _stdout.Send(Closed("aborted"));
        await AssertEndedAsync("aborted");
        Assert.IsFalse(_stdin.HasMoreWrites, "0x15 不得重发");
    }

    [TestMethod]
    [DataRow(true), DataRow(false)]
    public async Task StartAsync_StoppedFlushSucceededBeforeRegistration_LateTimerPreservesClosed(bool callerCanceled)
    {
        await DispatchBeforeFlushRegistrationAsync(callerCanceled);

        await AdvanceAsync(TimeSpan.FromSeconds(7));
        bool disconnectedBeforeClosed = _stdin.Disconnected.Task.IsCompleted;
        _stdout.Send(Closed("aborted"));
        var events = await _host.ReadAsync(CancellationToken.None).ToArrayAsync().AsTask().WaitAsync(Guard);
        // 封口与断开传输异步分离；若已空流结束，在清理前取得断开证据，不能把 Dispose 当作误断。
        if (events.Length == 0) await _stdin.Disconnected.Task.WaitAsync(Guard);
        Assert.HasCount(1, events, $"stopped 0x15 已刷新，迟派的 2 s 回调不得吞掉 7 s 后的 Closed：{ClosingState}，" +
            $"输入/输出丢弃数={_host.ProviderInputDropped?.ToString() ?? "null"}/{_host.ProviderOutputDropped?.ToString() ?? "null"}");
        Assert.AreEqual<RealtimeEvent>(new RealtimeClosedEvent(SessionId, "aborted"), events[0]);
        AssertDrops(7, 11);
        Assert.IsFalse(disconnectedBeforeClosed, "非挂断等待真实终帧不得断流");
        Assert.IsFalse(_stdin.HasMoreWrites, "0x15 不得重发");
    }

    private async Task DispatchBeforeFlushRegistrationAsync(bool callerCanceled)
    {
        var captured = new TaskCompletionSource<(Task Flush, Action Dispatch)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var returning = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowReturn = new ManualResetEventSlim();
        var tick = TimeSpan.FromTicks(1);

        // LR2：非 async 委托原样交还流已返回的 Task，不用尚未完成的包装任务冒充成功。
        // 模拟的是交给 TrackFlush 前的窗口。精确暂停默认路径需在 WriteToStdinAsync 取得
        // FlushAsync 返回值后、调用 TrackFlush 前增加一个锁外测试门；现有入口不能插入该处。
        _host.FrameWriteOverride = (frame, ct) =>
        {
            var write = _stdin.WriteAsync(frame, ct).AsTask();
            if (!write.IsCompletedSuccessfully)
            {
                captured.TrySetException(new InvalidOperationException("本例只扣刷新结果，0x15 写入必须同步成功"));
                return write;
            }

            var dispatch = _clock.QueueCallbacks(StoppedWriteLimit - tick, early: true);
            var flush = _stdin.FlushAsync(ct);
            captured.TrySetResult((flush, dispatch));
            returning.TrySetResult(allowReturn.Wait(Guard));
            return flush;
        };

        try
        {
            await InterruptFlushedOpenAsync(callerCanceled);
            var (flush, dispatch) = await captured.Task.WaitAsync(Guard);
            Assert.IsTrue(flush.IsCompletedSuccessfully, "推进最后一 tick 前底层刷新任务必须已成功");
            Assert.IsTrue(_stdin.CloseFlushed.Task.IsCompletedSuccessfully);
            Assert.IsFalse(_stdin.Disconnected.Task.IsCompleted, "派发回调前连接必须仍在");
            await AdvanceAsync(tick);
            // 写线程只在流返回后等测试放行。回调独立派发，不能在 FlushAsync 内回调宿主。
            await Task.Run(dispatch).WaitAsync(Guard);
        }
        finally
        {
            allowReturn.Set();
            _host.FrameWriteOverride = null;
        }

        Assert.IsTrue(await returning.Task.WaitAsync(Guard), "回调派发前写端保护等待已超时，交错无效");
    }

    [TestMethod]
    [DataRow(true), DataRow(false)]
    public async Task StartAsync_StoppedFlushStillPending_DisconnectsAtTwoSeconds(bool callerCanceled)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _stdin.CloseFlushGate = release.Task;
        try
        {
            await InterruptFlushedOpenAsync(callerCanceled);
            var flush = await _stdin.CloseFlushStarted.Task.WaitAsync(Guard);
            Assert.IsFalse(_stdin.IsWriteBlocked, "0x15 已写完，卡点必须是异步 Flush");
            Assert.IsFalse(flush.IsCompleted);

            var tick = TimeSpan.FromTicks(1);
            await AdvanceAsync(StoppedWriteLimit - tick);
            await _stdout.ProcessAsync(Ready()); // 读泵仍能处理迟到帧，不能提前终结。
            Assert.AreEqual(1L, _host.IgnoredReadyCount);
            Assert.IsFalse(_stdin.Disconnected.Task.IsCompleted);
            await AdvanceAsync(tick);
            await _stdin.Disconnected.Task.WaitAsync(Guard);
            Assert.IsFalse(flush.IsCompleted, "2 s 必须在 Flush 放行和宿主 Dispose 前断开");
            Assert.IsFalse(_stdin.CloseFlushed.Task.IsCompleted);
            await AssertEndedAsync(null);
            Assert.IsFalse(_stdin.HasMoreWrites, "不得在未完成的刷新后重发 0x15");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    private async Task InterruptFlushedOpenAsync(bool callerCanceled)
    {
        using var caller = new CancellationTokenSource();
        await OpenAsync(ct: caller.Token);
        if (callerCanceled)
        {
            await caller.CancelAsync().WaitAsync(Guard);
            var settled = await Task.WhenAny(_start).WaitAsync(Guard);
            Assert.IsTrue(settled.IsCanceled, "调用方取消必须结算原启动任务");
        }
        else
        {
            await AdvanceAsync(Budget);
            await AssertStartFailureAsync<TimeoutException>();
        }

        Assert.IsTrue(_host.BusinessRevoked.IsCancellationRequested);
        Assert.IsFalse(_host.IsStarted);
        var close = await _stdin.JsonAsync(RealtimeFrameType.SessionClose);
        Assert.AreEqual("stopped", close.GetProperty("reason").GetString());
    }

    [TestMethod]
    public async Task HangUpAsync_CloseQueuedBehindStalledInputState_RevokesAndDisconnectsAtDeadline()
    {
        await OpenAsync();
        _stdin.HoldWrite(RealtimeFrameType.InputState);
        try
        {
            _host.StopInput();
            await AssertInputStoppedAsync();
            Assert.IsTrue(_stdin.IsWriteBlocked, "必须卡在 0x12 实际写入处");
            Assert.IsFalse(_start.IsCompleted, "0x12 已进入卡写，尚未收到 Ready");
            await ActivateAsync();
            var hangUp = _host.HangUpAsync(CancellationToken.None);
            Assert.IsFalse(hangUp.IsCompleted, "挂断须等待排在 0x12 后的 0x15");
            Assert.IsFalse(_stdin.HasMoreWrites, "0x15 不能越过在写的 0x12");

            await AdvanceAsync(Options.HangUpTimeout);
            await hangUp.WaitAsync(Guard);
            Assert.IsTrue(_host.BusinessRevoked.IsCancellationRequested,
                $"挂断 6 s 总预算已耗尽，不能只返回不撤权：HangUp={hangUp.Status}，{ClosingState}");
            Assert.IsFalse(_host.IsStarted);
            await AssertDisconnectedAsync("挂断 6 s 用尽，0x15 仍排在卡写的 0x12 后");
            Assert.IsFalse(_stdin.HasMoreWrites, "挂断到期不得在残帧后追加 0x15");
        }
        finally
        {
            _stdin.ReleaseWrite();
        }
    }

    // 保护等待走系统时钟，与手动业务时钟、启动令牌及宿主撤权均独立。
    private Task AdvanceAsync(TimeSpan delta) => Task.Run(() => _clock.Advance(delta)).WaitAsync(Guard);

    private string ClosingState =>
        $"Start={_start.Status}，Revoked={_host.BusinessRevoked.IsCancellationRequested}，Active={_host.IsStarted}，" +
        $"Blocked={_stdin.IsWriteBlocked}，Disconnected={_stdin.Disconnected.Task.IsCompleted}";

    private async Task AssertDisconnectedAsync(string context)
    {
        try
        {
            await _stdin.Disconnected.Task.WaitAsync(Guard);
        }
        catch (TimeoutException)
        {
            Assert.Fail($"{context}，未 Dispose 宿主，保护等待 {Guard} 内未主动断流：{ClosingState}");
        }

        Assert.IsTrue(_stdin.IsWriteBlocked, "传输必须在写门闩放行之前断开");
    }

    private sealed class ProviderInput : MemoryStream
    {
        private readonly Channel<byte[]> _writes = Channel.CreateUnbounded<byte[]>();
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte? _heldType;
        private byte _writing;

        public Action<byte>? BeforeWrite { get; set; }
        public TaskCompletionSource<byte>? FlushProbe { get; set; }
        public Task? CloseFlushGate { get; set; }
        public TaskCompletionSource<Task> CloseFlushStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CloseFlushed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseOpen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsWriteBlocked => _writing == _heldType && !_release.Task.IsCompleted;
        public Task WaitForWriteAsync(CancellationToken ct) => _writes.Reader.WaitToReadAsync(ct).AsTask();
        public bool HasMoreWrites => _writes.Reader.TryPeek(out _);

        // 每个测试只有一个宿主、一个写泵；卡写只由测试 finally 放行，忽略撤权和传输取消。
        public void HoldWrite(byte type) => _heldType = type;
        public void ReleaseWrite() => _release.TrySetResult();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            _writing = buffer.Span[0];
            BeforeWrite?.Invoke(_writing);
            var pending = _writing switch
            {
                RealtimeFrameType.SessionOpen => ReleaseOpen.Task.WaitAsync(ct),
                _ when _writing == _heldType => _release.Task,
                _ => Task.CompletedTask,
            };
            // 先选定门闩再发布整帧。读到帧只证明已进入 WriteAsync，不等于刷新成功。
            _writes.Writer.TryWrite(buffer.ToArray());
            return new ValueTask(pending);
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            if (_writing == RealtimeFrameType.SessionClose && CloseFlushGate is { } gate)
            {
                var pending = FlushAfterGateAsync(gate, cancellationToken);
                CloseFlushStarted.TrySetResult(pending);
                return pending;
            }

            return FlushNowAsync(cancellationToken);
        }

        private Task FlushNowAsync(CancellationToken cancellationToken)
        {
            // MemoryStream 同步完成刷新，直接交还底层原任务。
            var flush = base.FlushAsync(cancellationToken);
            if (flush.IsCompletedSuccessfully) FlushProbe?.TrySetResult(_writing);
            if (_writing == RealtimeFrameType.SessionClose && flush.IsCompletedSuccessfully) CloseFlushed.TrySetResult();
            return flush;
        }

        private async Task FlushAfterGateAsync(Task gate, CancellationToken cancellationToken)
        {
            // 仅对照组异步挂起，不响应传输取消，测试 finally 才允许完成。
            await gate;
            await FlushNowAsync(cancellationToken);
        }

        public async Task<byte> PeekTypeAsync()
        {
            await _writes.Reader.WaitToReadAsync().AsTask().WaitAsync(Guard);
            return _writes.Reader.TryPeek(out var frame) ? frame[0] : throw new InvalidOperationException("No pending frame.");
        }

        public async Task<ReadOnlyMemory<byte>> PayloadAsync(byte expected)
        {
            var bytes = await _writes.Reader.ReadAsync().AsTask().WaitAsync(Guard);
            Assert.AreEqual(RealtimeFrameParseResult.Success,
                RealtimeFrameCodec.TryReadHeader(bytes, out var type, out int length, out _));
            Assert.AreEqual(expected, type, "上行帧顺序错误");
            Assert.AreEqual(RealtimeFrameType.HeaderLength + length, bytes.Length);
            return bytes.AsMemory(RealtimeFrameType.HeaderLength);
        }
        public async Task<JsonElement> JsonAsync(byte expected)
        {
            using var json = JsonDocument.Parse(await PayloadAsync(expected));
            Assert.AreEqual(SessionId, json.RootElement.GetProperty("sessionId").GetString());
            return json.RootElement.Clone();
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Disconnected.TrySetResult();
        }
    }
}
