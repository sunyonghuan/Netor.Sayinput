using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Domain.Realtime;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

public sealed partial class RealtimeProviderProcessHostOpeningTests
{
    private static readonly TimeSpan WarmingBudget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    [TestMethod]
    public async Task StartAsync_PrematureSessionReady_OpensOnceAndNeedsNewMatchingReady()
    {
        await StartWarmingAsync();
        await _stdout.ProcessAsync(ProcessState("warming", "ready"), Ready(output: false));
        AssertWarming();

        await AcceptProcessReadyAsync();
        await _stdout.ProcessAsync(ProcessState("ready"), Ready(OtherId));
        Assert.AreEqual(1L, _host.DroppedMismatchedSessionCount);
        AssertNotActiveYet();
        await ReleaseOpenAsync();
        await _stdout.ProcessAsync(ProcessState("ready"));
        AssertNotActiveYet();

        await _stdout.ProcessAsync(Ready(input: false));
        await _start.WaitAsync(Guard);
        await _stdout.ProcessAsync(ProcessState("ready"), Ready(output: false));
        Assert.IsTrue(_host.IsStarted);
        Assert.AreEqual(AssistantAudioDirection.Output, _host.Direction, "只采纳 Opening 中首个同键 0x91");
        // 用下一条受控上行帧作写端屏障；重复 0x90 不能再排入第二个 Open。
        _host.StopInput();
        await AssertInputStoppedAsync();
        _stdout.Send(Closed("completed"));
        await AssertEndedAsync("completed");
        Assert.IsFalse(_stdin.HasMoreWrites, "进程 ready 只能交写一次 0x10");
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task StartAsync_NoProcessReady_TimesOutAtOriginalThirtySeconds(bool repeatWarming)
    {
        await StartWarmingAsync();
        var first = TimeSpan.FromSeconds(7);
        await AdvanceAsync(first);
        AssertWarming();
        if (repeatWarming) await _stdout.ProcessAsync(ProcessState("warming"));
        await AdvanceAsync(WarmingBudget - first - Tick);
        if (repeatWarming) await _stdout.ProcessAsync(ProcessState("warming"));
        AssertWarming();

        await AdvanceAsync(Tick);
        await AssertStartFailureAsync<TimeoutException>();
        _stdout.Send(ProcessState("ready"), Ready());
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    [DataRow(0), DataRow(1)]
    public async Task StartAsync_ProcessReadyWithWarmingTimerDeferred_DeadlineWins(int offsetTicks)
    {
        await StartWarmingAsync();
        var dispatch = _clock.QueueCallbacks(WarmingBudget + TimeSpan.FromTicks(offsetTicks));
        AssertWarming();
        _stdout.Send(ProcessState("ready"), Ready());
        // 回调还扣在测试端，必须由收到 0x90 的一侧按原截止点判超时。
        await AssertStartFailureAsync<TimeoutException>();
        dispatch();
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    [DataRow(true), DataRow(false)]
    public async Task StartAsync_ProcessReadyOneTickEarly_GetsFiveSecondsFromOpenHandoff(bool sessionReadyInTime)
    {
        await StartWarmingAsync();
        var staleWarming = _clock.QueueCallbacks(WarmingBudget - Tick, early: true);
        AssertWarming();
        await AcceptProcessReadyAsync();

        var blocked = TimeSpan.FromSeconds(4);
        await AdvanceAsync(blocked);
        staleWarming(); // 已越过原 30 s；迟来的预热回调不能撤销或延长 Opening。
        AssertNotActiveYet();
        await ReleaseOpenAsync();
        await _stdout.ProcessAsync(ProcessState("ready"));
        await AdvanceAsync(Budget - blocked - Tick);
        AssertNotActiveYet();
        if (sessionReadyInTime)
        {
            await _stdout.ProcessAsync(Ready());
            await _start.WaitAsync(Guard);
            await AdvanceAsync(Tick);
            Assert.IsTrue(_host.IsStarted);
            Assert.IsFalse(_host.BusinessRevoked.IsCancellationRequested);
            Assert.IsFalse(_stdin.HasMoreWrites);
            return;
        }

        await AdvanceAsync(Tick);
        await AssertStartFailureAsync<TimeoutException>();
        await _stdout.ProcessAsync(Ready());
        Assert.IsFalse(_host.IsStarted);
        // 只有本分支已经刷新 Open，沿用 S6-L 的真实关闭握手。
        await AssertCloseAsync("stopped", "aborted");
    }

    [TestMethod]
    public async Task StartAsync_ProcessUnavailable_FailsWithoutEchoingMessage()
    {
        const string marker = "synthetic-private-status-702";
        await StartWarmingAsync();
        await _stdout.ProcessAsync(ProcessState("warming"));
        _stdout.Send(ProcessState("unavailable", marker));
        var settled = await Task.WhenAny(_start).WaitAsync(Guard);
        Assert.IsTrue(settled.IsFaulted, "unavailable 应直接失败，无需 EOF、会话终帧或推进时钟");
        var error = settled.Exception;
        Assert.IsNotNull(error);
        Assert.IsFalse(error.ToString().Contains(marker, StringComparison.OrdinalIgnoreCase),
            "启动异常及内部异常不得回显 Provider message");
        _stdout.Send(ProcessState("ready"), Ready());
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    public async Task StartAsync_StdoutEofWhileWarming_RejectsTrailingReadiness()
    {
        await StartWarmingAsync();
        await _stdout.ProcessAsync(ProcessState("warming"));
        _stdout.Send();
        _stdout.Send(ProcessState("ready"), Ready());
        await AssertStartFailureAsync<EndOfStreamException>();
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    [DataRow(false), DataRow(true)]
    public async Task StartAsync_RevokedDuringProcessReadyPayload_CannotRevive(bool dispose)
    {
        using var caller = new CancellationTokenSource();
        await StartWarmingAsync(caller.Token);
        var ready = ProcessState("ready");
        // 只给帧头。读泵再请求字节才确认已经进入载荷读取，尚无有效 ready。
        await _stdout.ProcessAsync(ready[..RealtimeFrameType.HeaderLength]);
        AssertWarming();
        var staleWarming = _clock.QueueCallbacks(TimeSpan.Zero, early: true);
        if (dispose) await _host.DisposeAsync().AsTask().WaitAsync(Guard);
        else await caller.CancelAsync().WaitAsync(Guard);

        _stdout.Send(ready[RealtimeFrameType.HeaderLength..], Ready(), Closed("completed"));
        if (dispose) await AssertStartFailureAsync<ObjectDisposedException>();
        else Assert.IsTrue((await Task.WhenAny(_start).WaitAsync(Guard)).IsCanceled, "取消应结算原启动任务");
        await AdvanceAsync(WarmingBudget);
        staleWarming();
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    public async Task StartAsync_UnknownProcessState_CannotAuthorizeOpen()
    {
        await StartWarmingAsync();
        // 不规定未知值是直接拒绝还是忽略至 EOF；两条路径均不能开会话。
        _stdout.Send(ProcessState("not-ready", "ready"), Ready());
        _stdout.Send();
        var settled = await Task.WhenAny(_start).WaitAsync(Guard);
        Assert.IsTrue(settled.IsFaulted);
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    public async Task StartAsync_ProcessFailedWhileWarming_EndsWithoutSessionOrEcho()
    {
        await StartWarmingAsync();
        // Failed(null) 会省略空字段；这里按协议 §6 显式发送 JSON null，不再补 Closed 或 EOF。
        _stdout.Send(RealtimeFrameCodec.Encode(RealtimeFrameType.Failed,
            """{"sessionId":null,"code":2004,"message":"synthetic-private-failure-703","recoverable":false}"""u8));
        await AssertPrivateWarmingFailureAsync("synthetic-private-failure-703");
    }

    [TestMethod]
    public async Task StartAsync_SameKeyClosedBeforeOpen_DoesNotProjectReasonOrDrops()
    {
        await StartWarmingAsync();
        // 未交写 Open，即使键相同也没有会话。若忽略该帧，由随后 EOF 结束预热。
        _stdout.Send(Closed("shutdown"));
        _stdout.Send();
        await AssertPrivateWarmingFailureAsync("shutdown");
    }

    [TestMethod]
    public async Task StartAsync_MalformedProcessState_AbortsWithoutOpenOrEcho()
    {
        await StartWarmingAsync();
        // 帧长度完整，ready 字段也完整，但整个 JSON 非法；不得靠后续 EOF 或定时器结算。
        _stdout.Send(RealtimeFrameCodec.Encode(RealtimeFrameType.ProcessState,
            """{"state":"ready","message":"synthetic-private-state-704",!}"""u8));
        await AssertPrivateWarmingFailureAsync("synthetic-private-state-704");
    }

    private async Task AssertPrivateWarmingFailureAsync(string marker)
    {
        var settled = await Task.WhenAny(_start).WaitAsync(Guard);
        Assert.IsTrue(settled.IsFaulted, "预热失败必须结算原启动任务");
        var error = settled.Exception;
        Assert.IsNotNull(error);
        Assert.IsFalse(error.ToString().Contains(marker, StringComparison.OrdinalIgnoreCase),
            "预热异常及内部异常不得回显下行内容");
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    [DataRow(7, 6)]  // 第 13 秒：首次挂断的 6 s 先到。
    [DataRow(27, 3)] // 第 30 秒：进程预热预算先到。
    public async Task HangUpAsync_WhileWarming_RepeatedRequestsKeepEarlierDeadline(int atSeconds, int remainingSeconds)
    {
        await StartWarmingAsync();
        await AdvanceAsync(TimeSpan.FromSeconds(atSeconds));
        var first = _host.HangUpAsync(CancellationToken.None);
        await AdvanceAsync(TimeSpan.FromSeconds(1));
        var second = _host.HangUpAsync(CancellationToken.None);
        await _stdout.ProcessAsync(ProcessState("warming"));

        await AdvanceAsync(TimeSpan.FromSeconds(remainingSeconds - 1) - Tick);
        AssertWarming();
        Assert.IsFalse(first.IsCompleted, "首次挂断应等待在途启动");
        Assert.IsFalse(second.IsCompleted, "再次挂断应共用原截止点");

        await AdvanceAsync(Tick);
        await AssertStartFailureAsync<TimeoutException>();
        await Task.WhenAll(first, second).WaitAsync(Guard);
        await AssertWarmingEndedAsync();
    }

    [TestMethod]
    public async Task StopInput_WhileWarming_WritesDisableOnceOnlyAfterOpen()
    {
        await StartWarmingAsync();
        _host.StopInput();
        _host.StopInput();
        await _stdout.ProcessAsync(ProcessState("warming"));
        AssertWarming();

        await AcceptProcessReadyAsync();
        Assert.IsFalse(_stdin.HasMoreWrites, "Open 仍在写入时不能抢写 0x12");
        await ReleaseOpenAsync();
        await AssertInputStoppedAsync();
        AssertNotActiveYet();
        await ActivateAsync();

        // 0x15 是同一写泵的顺序屏障；重复停送不能在它之前或之后再写 0x12。
        _host.StopInput();
        var hangUp = _host.HangUpAsync(CancellationToken.None);
        await AssertCloseAsync("hangUp", "completed");
        await hangUp.WaitAsync(Guard);
    }

    private async Task StartWarmingAsync(CancellationToken ct = default)
    {
        // 不走旧用例的 OpenAsync，也不注入任何下行字节。读泵和写泵可并发，
        // 只等首次读再窥队列可能漏掉早写；同时观察预热计时登记和实际首写。
        var armed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _clock.ScheduleProbe = (WarmingBudget, armed);
        using var observing = new CancellationTokenSource();
        var firstWrite = _stdin.WaitForWriteAsync(observing.Token);
        var listening = Task.WhenAll(armed.Task, _stdout.Reading.Task);
        _start = _host.StartAsync(Options, ct);
        await Task.WhenAny(listening, firstWrite, _start).WaitAsync(Guard);
        await observing.CancelAsync();
        if (_stdin.HasMoreWrites)
        {
            var open = await _stdin.JsonAsync(RealtimeFrameType.SessionOpen);
            Assert.Fail($"未收到有效 0x90 ready，stdin 已进入 0x10 SessionOpen 写入（同键，v{open.GetProperty("protocolVersion").GetInt32()}），预热前应零写入");
        }
        AssertWarming();
    }

    private void AssertWarming()
    {
        Assert.IsFalse(_stdin.HasMoreWrites, "有效 0x90 ready 前禁止任何 stdin 帧");
        Assert.IsFalse(_host.OpenFlushed.IsCompleted);
        AssertNotActiveYet();
    }

    private void AssertNotActiveYet()
    {
        Assert.IsFalse(_start.IsCompleted, "必须等到 Opening 内同键 0x91 才能成功");
        Assert.IsFalse(_host.IsStarted);
        Assert.IsFalse(_host.BusinessRevoked.IsCancellationRequested);
        Assert.AreEqual(AssistantAudioDirection.None, _host.Direction);
    }

    private async Task AcceptProcessReadyAsync()
    {
        await _stdout.ProcessAsync(ProcessState("ready"));
        var open = await _stdin.JsonAsync(RealtimeFrameType.SessionOpen);
        Assert.AreEqual(1, open.GetProperty("protocolVersion").GetInt32());
        Assert.IsFalse(_host.OpenFlushed.IsCompleted, "0x10 必须仍在写门处");
        AssertNotActiveYet();
    }

    private async Task AssertWarmingEndedAsync()
    {
        // 在 TestCleanup 前取证：事件流必须正常排空、丢弃数未知、宿主主动回收两条流。
        await AssertEndedAsync(null);
        await _stdout.Disconnected.Task.WaitAsync(Guard);
        Assert.IsFalse(_host.OpenFlushed.IsCompletedSuccessfully);
        Assert.IsFalse(_stdin.HasMoreWrites, "预热失败不得写 Open、Close 或其他帧");
    }

    private static byte[] ProcessState(string state, string? message = null) =>
        Encode(RealtimeFrameType.ProcessState, RealtimeJsonContext.Default.ProcessStatePayload,
            new ProcessStatePayload { State = state, Message = message });
}
