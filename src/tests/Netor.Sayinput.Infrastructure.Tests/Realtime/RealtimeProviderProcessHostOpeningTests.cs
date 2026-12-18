using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>S6-L：只替换流和单调时钟，v1 编解码、读写泵和启动裁决均走真实宿主。</summary>
[TestClass]
public sealed partial class RealtimeProviderProcessHostOpeningTests
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";
    private const string OtherId = "0123456789abcdef0123456789abcde0";
    private static readonly RealtimeSessionOptions Options = new("in-memory", "model", "voice", [], TimeSpan.FromSeconds(6));
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);
    private readonly ManualClock _clock = new();
    private readonly ProviderOutput _stdout = new();
    private readonly ProviderInput _stdin = new();
    private readonly RealtimeProviderProcessHost _host;
    private Task _start = Task.CompletedTask;

    public RealtimeProviderProcessHostOpeningTests() =>
        _host = new RealtimeProviderProcessHost(SessionId, Options.ProviderId, _stdout, _stdin, _clock);

    [TestCleanup]
    public async Task CleanupAsync()
    {
        await _host.DisposeAsync().AsTask().WaitAsync(Guard);
        await _stdin.Disconnected.Task.WaitAsync(Guard);
    }

    [TestMethod]
    public async Task StartAsync_ForeignFramesAndDuplicateReady_OnlyFirstMatchingReadyNegotiates()
    {
        await OpenAsync();
        await _stdout.ProcessAsync(Ready(OtherId), Failed(OtherId), Closed("failed", OtherId));
        Assert.AreEqual(3L, _host.DroppedMismatchedSessionCount);
        Assert.IsFalse(_start.IsCompleted, "错键帧不能结算启动");
        Assert.IsFalse(_host.IsStarted);
        Assert.IsFalse(_host.BusinessRevoked.IsCancellationRequested);
        AssertDrops();

        await ActivateAsync(output: false);
        await _stdout.ProcessAsync(Ready(input: false));
        Assert.IsTrue(_host.IsStarted);
        Assert.AreEqual(AssistantAudioDirection.Input, _host.Direction, "重复 Ready 不得改写首次协商");
        Assert.AreEqual(1L, _host.IgnoredReadyCount);
        _stdout.Send(Closed("completed"));
        await AssertEndedAsync("completed");
    }

    [TestMethod]
    [DataRow(-1), DataRow(0), DataRow(1)]
    public async Task StartAsync_ReadyWithTimerDeferred_UsesOriginalDeadline(int offsetTicks)
    {
        await OpenAsync(holdWrite: true);
        var margin = TimeSpan.FromMilliseconds(1);
        _clock.Advance(Budget - margin);
        await ReleaseOpenAsync();
        // 早醒回调与刷新后的裁决互斥，保证后者已结束；不能从刷新起重新计 5 s。
        _clock.QueueCallbacks(TimeSpan.Zero, early: true)();
        var dispatch = _clock.QueueCallbacks(margin + TimeSpan.FromTicks(offsetTicks), early: offsetTicks < 0);
        Assert.IsFalse(_start.IsCompleted);
        await _stdout.ProcessAsync(Ready());
        if (offsetTicks < 0)
        {
            await _start.WaitAsync(Guard);
            _clock.Advance(TimeSpan.FromTicks(1));
            dispatch(); // 已排队的回调迟于成功续体，不能再撤权。
            Assert.IsTrue(_host.IsStarted);
            Assert.IsFalse(_host.BusinessRevoked.IsCancellationRequested);
            Assert.AreEqual(0L, _host.IgnoredReadyCount);
            return;
        }
        await AssertStartFailureAsync<TimeoutException>();
        dispatch();
        Assert.AreEqual(1L, _host.IgnoredReadyCount);
        await AssertCloseAsync("stopped", "aborted");
    }

    [TestMethod]
    public async Task StartAsync_StalledOpenWrite_TimesOutAndDisconnectsWithoutSessionClose()
    {
        await OpenAsync(holdWrite: true);
        _clock.Advance(Budget - TimeSpan.FromTicks(1));
        Assert.IsFalse(_start.IsCompleted);
        Assert.IsFalse(_host.OpenFlushed.IsCompleted);

        _clock.Advance(TimeSpan.FromTicks(1));
        await AssertStartFailureAsync<TimeoutException>();
        Assert.IsFalse(_host.OpenFlushed.IsCompletedSuccessfully);
        await AssertEndedAsync(null);
        Assert.IsFalse(_stdin.HasMoreWrites, "不得在未完成的 Open 后追加 0x15");
    }

    [TestMethod]
    public async Task StartAsync_ClosedBeforeReady_FailsWithReasonAndCannotRevive()
    {
        await OpenAsync();
        _stdout.Send(Closed("aborted"), Ready());
        var failure = await AssertStartFailureAsync<IOException>();
        StringAssert.Contains(failure.Message, "aborted");
        await AssertEndedAsync("aborted");
    }

    [TestMethod]
    public async Task StartAsync_StdoutEofBeforeReady_AbortsWithoutSyntheticTerminalFrames()
    {
        await OpenAsync();
        _stdout.Send(); // 一次零字节读取；即使随后仍有数据，也不得重新读入。
        _stdout.Send(Ready());
        await AssertStartFailureAsync<EndOfStreamException>();
        await AssertEndedAsync(null);
    }

    [TestMethod]
    [DataRow(false, 0), DataRow(true, 0)]
    [DataRow(false, 7)] // 契约 05 §11 C 未批：非挂断即使超过 6 s，也必须继续等真实 Closed。
    public async Task StartAsync_FailedWithoutHangUp_RetainsFirstCauseAndWaitsForClosed(bool processFailure, int waitSeconds)
    {
        await OpenAsync();
        await _stdout.ProcessAsync(Failed(processFailure ? null : SessionId));
        var failure = await AssertStartFailureAsync<IOException>();
        StringAssert.Contains(failure.Message, "2004");
        StringAssert.Contains(failure.Message, "upstream timeout");

        // 在默认调度器上派发到期回调，返回后才允许读泵看到真实终帧。
        if (waitSeconds > 0) await Task.Run(() => _clock.Advance(TimeSpan.FromSeconds(waitSeconds)));
        else
        {
            await _stdout.ProcessAsync(Failed(code: 2002), Ready());
            Assert.AreEqual(1L, _host.IgnoredReadyCount);
        }
        Assert.IsFalse(_host.IsStarted);
        AssertDrops();
        _stdout.Send(Closed("failed"));
        await AssertEndedAsync("failed", failed: true);
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task StartAsync_ReadyImmediatelyFollowedByTermination_PreservesStartupSuccess(bool failed)
    {
        await OpenAsync();
        if (failed) _stdout.Send(Ready(), Failed(), Closed("failed"));
        else _stdout.Send(Ready(), Closed("completed"));

        // 连续字节，先排空事件，最后才观察启动任务；成功续体不得重新发布 Active。
        await AssertEndedAsync(failed ? "failed" : "completed", failed);
        await _start.WaitAsync(Guard);
        Assert.IsFalse(_host.IsStarted);
    }

    [TestMethod]
    [DataRow(true, true, true, AssistantAudioDirection.Duplex), DataRow(true, true, false, AssistantAudioDirection.Input)]
    [DataRow(true, false, true, AssistantAudioDirection.Input), DataRow(true, false, false, AssistantAudioDirection.Input)]
    [DataRow(false, true, true, AssistantAudioDirection.Output), DataRow(false, true, false, AssistantAudioDirection.None)]
    [DataRow(false, false, true, AssistantAudioDirection.None), DataRow(false, false, false, AssistantAudioDirection.None)]
    public async Task StartAsync_CapabilitiesAndOutputOption_GateDirectionAndPcm(
        bool input, bool output, bool enabled, AssistantAudioDirection expected)
    {
        await OpenAsync(outputEnabled: enabled);
        await ActivateAsync(input, output);
        Assert.AreEqual(expected, _host.Direction);

        var samples = Enumerable.Repeat(0.25f, RealtimeFrameType.InputPcmBytes / sizeof(short)).ToArray();
        _host.PushInput(samples, 16000);
        if (input)
        {
            var pcm = await _stdin.PayloadAsync(RealtimeFrameType.InputAudio);
            Assert.AreEqual(RealtimeFrameParseResult.Success,
                RealtimeFrameCodec.TryParseAudioFrame(RealtimeFrameType.InputAudio, pcm.Span, out var frame, out _));
            Assert.AreEqual(SessionId, frame.SessionId);
        }

        // 停送是写端屏障。误接纳的整帧要么先于 0x12 写出，要么清队时计入丢弃。
        _host.StopInput();
        await AssertInputStoppedAsync();
        Assert.AreEqual(0L, _host.DroppedInputCount, "无输入能力时也不应缓存 PCM");
    }

    [TestMethod]
    [DataRow(false, false), DataRow(true, false), DataRow(true, true)]
    public async Task StopInput_DuringOpening_DisablesOnceBeforePendingHangUp(bool holdWrite, bool readyBeforeFlush)
    {
        await OpenAsync(holdWrite: holdWrite);
        _host.StopInput();
        _host.StopInput();
        var hangUp = _host.HangUpAsync(CancellationToken.None);
        if (readyBeforeFlush) await ActivateAsync();
        if (holdWrite) await ReleaseOpenAsync();
        await AssertInputStoppedAsync();
        if (!readyBeforeFlush)
        {
            Assert.IsFalse(_start.IsCompleted, "0x12 可以先于 Ready 写出，但不代表启动完成");
            await ActivateAsync();
        }

        await AssertCloseAsync("hangUp", "completed");
        await hangUp.WaitAsync(Guard);
    }

    [TestMethod]
    public async Task StopInput_OpenCompletesAtDeadline_WritesDisableBeforeTimeoutClose()
    {
        await OpenAsync(holdWrite: true);
        _host.StopInput();
        var dispatch = _clock.QueueCallbacks(Budget);
        await ReleaseOpenAsync();

        await AssertStartFailureAsync<TimeoutException>();
        dispatch();
        await _stdout.ProcessAsync(Ready());
        Assert.AreEqual(1L, _host.IgnoredReadyCount);
        await AssertInputStoppedAsync();
        await AssertCloseAsync("stopped", "aborted");
    }

    private async Task OpenAsync(bool outputEnabled = true, bool holdWrite = false, CancellationToken ct = default)
    {
        _start = _host.StartAsync(Options with { OutputEnabled = outputEnabled }, ct);
        _stdout.Send(ProcessState("warming"), ProcessState("ready"));
        var open = await _stdin.JsonAsync(RealtimeFrameType.SessionOpen);
        Assert.AreEqual(1, open.GetProperty("protocolVersion").GetInt32());
        Assert.AreEqual(outputEnabled, open.GetProperty("outputEnabled").GetBoolean());
        if (!holdWrite) await ReleaseOpenAsync();
        Assert.IsFalse(_start.IsCompleted, "交写或刷新 0x10 不等于 Ready");
        Assert.IsFalse(_host.IsStarted);
    }
    private async Task ReleaseOpenAsync()
    {
        _stdin.ReleaseOpen.TrySetResult();
        await _host.OpenFlushed.WaitAsync(Guard);
    }
    private async Task ActivateAsync(bool input = true, bool output = true)
    {
        _stdout.Send(Ready(input: input, output: output));
        await _start.WaitAsync(Guard);
        Assert.IsTrue(_host.IsStarted);
    }

    private async Task AssertInputStoppedAsync() =>
        Assert.IsFalse((await _stdin.JsonAsync(RealtimeFrameType.InputState)).GetProperty("enabled").GetBoolean());

    private async Task AssertCloseAsync(string request, string reason)
    {
        var close = await _stdin.JsonAsync(RealtimeFrameType.SessionClose);
        Assert.AreEqual(request, close.GetProperty("reason").GetString());
        _stdout.Send(Closed(reason));
        await AssertEndedAsync(reason);
        Assert.IsFalse(_stdin.HasMoreWrites, "0x15 后不得再写 0x12 或其他帧");
    }

    private async Task<T> AssertStartFailureAsync<T>() where T : Exception
    {
        // 先等原任务结算；保护等待的 TimeoutException 在断言外，不可能冒充宿主超时。
        var settled = await Task.WhenAny(_start).WaitAsync(Guard);
        Assert.IsTrue(settled.IsFaulted, "启动任务本身应失败");
        Assert.IsFalse(_host.IsStarted);
        Assert.IsTrue(_host.BusinessRevoked.IsCancellationRequested);
        return await Assert.ThrowsExactlyAsync<T>(() => settled);
    }

    private void AssertDrops(long? input = null, long? output = null) =>
        Assert.AreEqual((input, output), (_host.ProviderInputDropped, _host.ProviderOutputDropped));

    private async Task AssertEndedAsync(string? reason, bool failed = false)
    {
        var events = await _host.ReadAsync(CancellationToken.None).ToArrayAsync().AsTask().WaitAsync(Guard);
        Assert.IsTrue(_host.BusinessRevoked.IsCancellationRequested);
        Assert.IsFalse(_host.IsStarted);
        RealtimeEvent[] expected = reason is null ? [] : failed
            ? [new RealtimeFailedEvent(SessionId, "2004", "upstream timeout", true), new RealtimeClosedEvent(SessionId, reason)]
            : [new RealtimeClosedEvent(SessionId, reason)];
        CollectionAssert.AreEqual(expected, events, "只保留首因和真实终帧，断流不补帧");
        if (reason is null) await _stdin.Disconnected.Task.WaitAsync(Guard);
        AssertDrops(reason is null ? null : 7, reason is null ? null : 11);
    }

    private static byte[] Encode<T>(byte type, JsonTypeInfo<T> info, T payload) =>
        RealtimeFrameCodec.Encode(type, JsonSerializer.SerializeToUtf8Bytes(payload, info));
    private static byte[] Ready(string id = SessionId, bool input = true, bool output = true) =>
        Encode(RealtimeFrameType.Ready, RealtimeJsonContext.Default.ReadyPayload, new ReadyPayload
        { SessionId = id, Engine = "test", Capabilities = new() { InputAudio = input, OutputAudio = output } });
    private static byte[] Failed(string? id = SessionId, int code = 2004) =>
        Encode(RealtimeFrameType.Failed, RealtimeJsonContext.Default.FailedPayload, new FailedPayload
        { SessionId = id, Code = code, Message = code == 2004 ? "upstream timeout" : "denied", Recoverable = false });
    private static byte[] Closed(string reason, string id = SessionId) =>
        Encode(RealtimeFrameType.Closed, RealtimeJsonContext.Default.ClosedPayload, new ClosedPayload
        { SessionId = id, Reason = reason, InputDropped = 7, OutputDropped = 11 });

    private sealed class ProviderOutput : MemoryStream
    {
        private readonly Channel<(byte[], TaskCompletionSource?)> _batches = Channel.CreateUnbounded<(byte[], TaskCompletionSource?)>();
        private ReadOnlyMemory<byte> _remaining;
        private TaskCompletionSource? _ack;
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disconnected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Send(params byte[][] frames) => _batches.Writer.TryWrite((frames.SelectMany(f => f).ToArray(), null));
        public Task ProcessAsync(params byte[][] frames)
        {
            var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _batches.Writer.TryWrite((frames.SelectMany(f => f).ToArray(), ack));
            return ack.Task.WaitAsync(Guard);
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_remaining.IsEmpty)
            {
                // 读泵再次请求帧头，才说明上一批最后一帧已处理，而不只是读完载荷。
                Reading.TrySetResult();
                _ack?.TrySetResult();
                (_remaining, _ack) = await _batches.Reader.ReadAsync(ct);
            }
            int count = Math.Min(buffer.Length, _remaining.Length);
            _remaining[..count].CopyTo(buffer);
            _remaining = _remaining[count..];
            return count;
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) Disconnected.TrySetResult();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly Dictionary<Alarm, long> _due = [];
        private long _now = TimeSpan.TicksPerMinute;
        public (TimeSpan Delay, TaskCompletionSource Signal)? ScheduleProbe { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch;
        public override long GetTimestamp() { lock (_due) return _now; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Alarm(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }
        public void Advance(TimeSpan delta) => QueueCallbacks(delta)();
        public Action QueueCallbacks(TimeSpan delta, bool early = false)
        {
            lock (_due)
            {
                _now += delta.Ticks;
                var ready = _due.Where(p => p.Value <= _now || early).Select(p => p.Key).ToArray();
                foreach (var alarm in ready) _due.Remove(alarm);
                return () => { foreach (var alarm in ready) alarm.Fire(); };
            }
        }
        private sealed class Alarm(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            private bool _disposed;
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (period > TimeSpan.Zero) throw new NotSupportedException("Only one-shot timers are supported.");
                lock (clock._due)
                {
                    if (_disposed) return false;
                    if (dueTime == Timeout.InfiniteTimeSpan) clock._due.Remove(this);
                    else clock._due[this] = clock._now + dueTime.Ticks;
                    if (clock.ScheduleProbe is { } probe && dueTime == probe.Delay) probe.Signal.TrySetResult();
                    return true;
                }
            }
            public void Dispose() { lock (clock._due) { _disposed = true; clock._due.Remove(this); } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
