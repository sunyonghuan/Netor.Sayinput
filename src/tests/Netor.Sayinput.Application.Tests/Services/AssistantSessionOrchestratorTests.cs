using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

/// <summary>
/// <see cref="AssistantSessionOrchestrator"/> 单元测试（4c 批2b1，前 5 用例）：
/// 用 <see cref="FakeRealtimeSession"/> 注入下行事件，验证启动门控、迟到凭据丢弃、
/// hang_up 信号收尾与重复挂断幂等；不做真实推理与网络。
/// </summary>
[TestClass]
public sealed class AssistantSessionOrchestratorTests
{
    /// <summary>
    /// 组装被测编排器：状态机 + 空注册表调度器 + 绑定结束信号回调的 HangUpTool + 假会话。
    /// 工具回调经闭包转发到编排器（与 CompositionRoot 的组合方式一致）。
    /// </summary>
    private static (AssistantSessionOrchestrator O, HangUpTool Tool, FakeRealtimeSession Session) Create(
        TimeSpan? hangUpTimeout = null)
    {
        var machine = new AssistantCallStateMachine();
        var dispatcher = new AiToolDispatcher(new AiToolRegistry(Array.Empty<IAiTool>()));
        AssistantSessionOrchestrator? o = null;
        var tool = new HangUpTool(s => o!.HandleHangUpRequested(s));
        var session = new FakeRealtimeSession();
        o = new AssistantSessionOrchestrator(machine, dispatcher, tool, hangUpTimeout: hangUpTimeout);
        return (o, tool, session);
    }

    /// <summary>构造最小合法的会话打开参数（Provider 由假会话承载，字段值不参与断言）。</summary>
    private static RealtimeSessionOptions Options() => new(
        ProviderId: "fake",
        Model: "fake-model",
        VoiceId: "fake-voice",
        Tools: Array.Empty<RealtimeToolDescriptor>(),
        HangUpTimeout: TimeSpan.FromSeconds(6));

    /// <summary>50ms 轮询等待条件成立；超过 timeoutMs 仍未成立则断言失败。</summary>
    private static async Task WaitUntilAsync(Func<bool> cond, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!cond())
        {
            if (Environment.TickCount64 >= deadline)
            {
                Assert.Fail("等待条件超时");
            }

            await Task.Delay(50);
        }
    }

    /// <summary>启动助理会话并断言成功（默认凭据 s1）。</summary>
    private static async Task StartAsync(
        AssistantSessionOrchestrator o, FakeRealtimeSession s, string sid = "s1")
    {
        Assert.IsTrue(await o.StartAssistantAsync(sid, Options(), s, CancellationToken.None));
    }

    /// <summary>用例 1：Idle 启动成功 → Active，会话 StartAsync 恰调用一次。</summary>
    [TestMethod]
    public async Task Start_MovesToActive()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(1, session.StartCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 2：Active 期间重复启动被拒绝（返回 false），不触碰原会话与新会话。</summary>
    [TestMethod]
    public async Task Start_WhenActive_Rejected()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            var second = new FakeRealtimeSession();
            var accepted = await o.StartAssistantAsync("s2", Options(), second, CancellationToken.None);

            Assert.IsFalse(accepted);
            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(1, session.StartCount);
            Assert.AreEqual(0, second.StartCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 3：迟到凭据的 Closed 事件被状态机 Ignored：状态保持 Active，不释放会话。</summary>
    [TestMethod]
    public async Task StaleSessionClosed_Ignored()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 凭据 "old" 与当前活动会话 "s1" 不匹配，读取循环消费后应被丢弃。
            session.Inject(new RealtimeClosedEvent("old", "completed"));
            await Task.Delay(200);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 4：hang_up 工具触发结束信号 → HangUpAsync 恰一次；注入匹配凭据的 Closed
    /// → 回 Idle 并释放会话恰一次（DisposeAsync 幂等门闩不重复释放）。
    /// </summary>
    [TestMethod]
    public async Task HangUpTool_Signal_ClosesOnce()
    {
        var (o, tool, session) = Create();
        try
        {
            await StartAsync(o, session);

            var result = await tool.InvokeAsync(
                new AiToolCallContext("s1", "r1", "c1"), ReadOnlyMemory<byte>.Empty, CancellationToken.None);
            Assert.IsTrue(result.Success);

            // 结束信号由编排器后台消费，等待 HangUpAsync 被调用。
            await WaitUntilAsync(() => session.HangUpCount == 1);

            // Provider 收尾终帧：CallClosed 接受 → Idle + ReleaseResources。
            session.Inject(new RealtimeClosedEvent("s1", "completed"));
            // 状态置 Idle 与释放副作用在同一门闩段内先后执行，条件同时等待两者避免竞态。
            await WaitUntilAsync(() => o.State == AssistantCallState.Idle && session.DisposeCount == 1);

            Assert.AreEqual(1, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 5：HangingUp 期间重复挂断信号被状态机 Ignored，不重复调用 HangUpAsync。
    /// </summary>
    [TestMethod]
    public async Task RepeatedHangUp_NotClosedTwice()
    {
        var (o, tool, session) = Create();
        try
        {
            await StartAsync(o, session);

            var result = await tool.InvokeAsync(
                new AiToolCallContext("s1", "r1", "c1"), ReadOnlyMemory<byte>.Empty, CancellationToken.None);
            Assert.IsTrue(result.Success);
            await WaitUntilAsync(() => session.HangUpCount == 1);

            // 不同 CallId 的第二次结束信号：HangingUp + HangUpRequested → Ignored。
            o.HandleHangUpRequested(new AssistantHangUpRequested("s1", "r1", "c2"));
            await Task.Delay(200);

            Assert.AreEqual(1, session.HangUpCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 6：Closed 收尾已释放会话后再 StopAsync，释放门闩不重复 DisposeAsync（DisposeCount 保持 1）。
    /// </summary>
    [TestMethod]
    public async Task StopAfterClosed_DisposesOnce()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // Provider 收尾终帧：CallClosed 接受 → Idle + ReleaseResources（恰一次释放）。
            session.Inject(new RealtimeClosedEvent("s1", "completed"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Idle && session.DisposeCount == 1);

            // 已 Idle 且已释放：StopAsync 走直接释放路径，但 _released 门闩保证不重复 Dispose。
            await o.StopAsync();

            Assert.AreEqual(1, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>用例 7：StopAsync 幂等（_stopped 门闩）：连续两次只释放一次，状态回 Idle。</summary>
    [TestMethod]
    public async Task StopAsync_Idempotent()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            await o.StopAsync();
            await o.StopAsync();

            Assert.AreEqual(1, session.DisposeCount);
            Assert.AreEqual(AssistantCallState.Idle, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 8：AcceptInput 仅在 Active（会话非 null）时转发 PushInput；未启动时丢弃。
    /// stackalloc 不跨 await：先同步调用再断言。
    /// </summary>
    [TestMethod]
    public async Task AcceptInput_OnlyWhenActive()
    {
        var (o, _, session) = Create();
        try
        {
            // 未启动：编排器无会话，音频直接丢弃。
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(0, session.PushCount);

            await StartAsync(o, session);

            // Active：音频转发到会话 PushInput 恰一次。
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(1, session.PushCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 9：Failed 后允许新凭据重启（矩阵行 18b）：注入匹配凭据的 Failed → Failed 态；
    /// 以 s2 重启成功 → Active，新会话 StartAsync 恰一次。
    /// </summary>
    [TestMethod]
    public async Task FailedThenRestart()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 可恢复失败（Fatal=false）：Active + CallFailed → Failed，保留凭据。
            session.Inject(new RealtimeFailedEvent("s1", "2001", "连接失败", Fatal: false));
            await WaitUntilAsync(() => o.State == AssistantCallState.Failed);

            var s2 = new FakeRealtimeSession();
            Assert.IsTrue(await o.StartAssistantAsync("s2", Options(), s2, CancellationToken.None));

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(1, s2.StartCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 10：HangUpAsync 永不返回时，收尾须在 hangUpTimeout（200ms）后强制释放：
    /// 回 Idle 且会话 DisposeAsync 恰一次，不无限等待 Provider 收尾。
    /// </summary>
    [TestMethod]
    public async Task HangUpTimeout_ForcesRelease()
    {
        var (o, tool, session) = Create(TimeSpan.FromMilliseconds(200));
        try
        {
            // HangUpAsync 挂起直到取消：模拟 Provider 不回 Closed 终帧的极端场景。
            session.HangUpBehavior = ct => Task.Delay(Timeout.Infinite, ct);
            await StartAsync(o, session);

            var result = await tool.InvokeAsync(
                new AiToolCallContext("s1", "r1", "c1"), ReadOnlyMemory<byte>.Empty, CancellationToken.None);
            Assert.IsTrue(result.Success);

            // 超时强制 StopAsync：HangingUp + CallClosed → Idle + 释放（取消使挂起的 HangUpAsync 终止）。
            await WaitUntilAsync(() => o.State == AssistantCallState.Idle && session.DisposeCount == 1, 3000);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 11（5c-T1a）：Active 期间收到匹配凭据的 OutputInterrupted（0x94）→ Interrupting，
    /// Provider 已完成本地停播，主程序不关闭会话（DisposeCount 保持 0）。
    /// </summary>
    [TestMethod]
    public async Task OutputInterrupted_MovesToInterrupting()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 12（5c-T1a）：Interrupting 态收到 ResponseDone（0x95）→ InterruptCompleted 回 Active。
    /// </summary>
    [TestMethod]
    public async Task Interrupting_ResponseDone_ReturnsActive()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            session.Inject(new RealtimeResponseDoneEvent("s1", "r1", "completed"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Active);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 13（5c-T1a）：Active 态收到 ResponseDone 不产生状态转移，观察窗后仍 Active。
    /// </summary>
    [TestMethod]
    public async Task Active_ResponseDone_StaysActive()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeResponseDoneEvent("s1", "r1", "completed"));
            await Task.Delay(150);

            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 14（5c-T1a）：迟到凭据 "old" 的 OutputInterrupted 被状态机 Ignored：
    /// 状态保持 Active，且不计入迟到字幕丢弃计数（DroppedCaptionCount 保持 0）。
    /// </summary>
    [TestMethod]
    public async Task StaleSessionOutputInterrupted_Ignored()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 凭据 "old" 与当前活动会话 "s1" 不匹配，读取循环消费后应被丢弃。
            session.Inject(new RealtimeOutputInterruptedEvent("old", "r9", "t9", "user_speech"));
            await Task.Delay(150);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0L, o.DroppedCaptionCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 15（5c-T1a）：打断作废 r1 后，r1 的迟到字幕被丢弃计数（DroppedCaptionCount==1）；
    /// 未作废 r2 的字幕正常走媒体计数路径不增丢弃数；旧凭据 "old" 的字幕直接丢弃也不增丢弃数。
    /// </summary>
    [TestMethod]
    public async Task LateCaption_OfInvalidatedResponse_Dropped()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 打断作废 r1：InvalidateResponseEffect 把 r1 加入作废集合。
            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            // r1 的迟到字幕：已作废 → 丢弃计数 +1。
            session.Inject(new RealtimeCaptionEvent("s1",
                new AssistantCaption("s1", "r1", "t1", "被打断的旧回复", IsFinal: true, DateTimeOffset.UtcNow)));
            await WaitUntilAsync(() => o.DroppedCaptionCount == 1);

            // 未作废的 r2 字幕：正常走媒体计数路径，不增丢弃数。
            session.Inject(new RealtimeCaptionEvent("s1",
                new AssistantCaption("s1", "r2", "t2", "新回复", IsFinal: true, DateTimeOffset.UtcNow)));
            await Task.Delay(150);
            Assert.AreEqual(1L, o.DroppedCaptionCount);

            // 旧凭据 "old" 的字幕：SessionId 不匹配直接丢弃，不计入迟到字幕丢弃数。
            session.Inject(new RealtimeCaptionEvent("old",
                new AssistantCaption("old", "r1", "t1", "跨会话迟到字幕", IsFinal: true, DateTimeOffset.UtcNow)));
            await Task.Delay(150);
            Assert.AreEqual(1L, o.DroppedCaptionCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 16（5c-T1b B组）：Interrupting 态上行音频仍转发（AcceptInput 门控含 Interrupting）：
    /// 打断期间 PushCount 恰 +1。stackalloc 不跨 await：记数后同步调用再断言。
    /// </summary>
    [TestMethod]
    public async Task AcceptInput_DuringInterrupting_StillPushes()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            var before = session.PushCount;
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(before + 1, session.PushCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 17（5c-T1b B组）：HangingUp 态上行音频被丢弃：HangUpBehavior 挂起使状态停留
    /// HangingUp（默认 6s 收尾超时不会在测试窗口内触发强制停止），AcceptInput 不转发。
    /// </summary>
    [TestMethod]
    public async Task AcceptInput_WhenHangingUp_Dropped()
    {
        var (o, _, session) = Create();
        try
        {
            // HangUpAsync 挂起直到取消：状态停留 HangingUp 等待 Provider 收尾终帧。
            session.HangUpBehavior = ct => Task.Delay(Timeout.Infinite, ct);
            await StartAsync(o, session);

            o.HandleHangUpRequested(new AssistantHangUpRequested("s1", "r1", "c1"));
            await WaitUntilAsync(() => session.HangUpCount == 1);
            Assert.AreEqual(AssistantCallState.HangingUp, o.State);

            var before = session.PushCount;
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(before, session.PushCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 18（5c-T1b B组）：Failed 态上行音频被丢弃：注入非致命 Failed → Failed（矩阵行 8
    /// 无副作用，会话未释放、凭据保留），AcceptInput 走状态门控丢弃分支，不抛不送。
    /// 若实现改为 Failed 即释放会话，则退化为 session==null 分支，断言口径不变。
    /// </summary>
    [TestMethod]
    public async Task AcceptInput_WhenFailed_Dropped()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeFailedEvent("s1", "2001", "连接失败", Fatal: false));
            await WaitUntilAsync(() => o.State == AssistantCallState.Failed);

            var before = session.PushCount;
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(before, session.PushCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 19（5c-T1b B组）：打断收尾后上行恢复：Interrupting 期间推一段（转发），
    /// 注入 ResponseDone 回 Active 后再推一段（仍转发），PushCount 累计恰 2。
    /// </summary>
    [TestMethod]
    public async Task InterruptCompleted_ThenAcceptInput_Continues()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            session.Inject(new RealtimeOutputInterruptedEvent("s1", "r1", "t1", "user_speech"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Interrupting);

            // Interrupting 期间第一段：门控允许转发。
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(1, session.PushCount);

            // 打断收尾完成回 Active。
            session.Inject(new RealtimeResponseDoneEvent("s1", "r1", "completed"));
            await WaitUntilAsync(() => o.State == AssistantCallState.Active);

            // Active 第二段：继续转发，累计恰 2。
            o.AcceptInput(stackalloc float[16], 16000);
            Assert.AreEqual(2, session.PushCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 20（5c-T1b D组）：重启后旧会话迟到事件不影响新会话：s1 非致命 Failed 后以 s2
    /// 重启成功，经 s2 事件通道注入凭据 s1 的 Closed 与 Failed（与 StaleSessionClosed_Ignored
    /// 同一注入路径），均被状态机 Ignored：新会话保持 Active，不释放、不重复启动。
    /// </summary>
    [TestMethod]
    public async Task StaleEvents_AfterRestart_DoNotAffectNewSession()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // s1 可恢复失败：Failed 态保留凭据，允许新凭据重试（矩阵行 18b）。
            session.Inject(new RealtimeFailedEvent("s1", "2001", "连接失败", Fatal: false));
            await WaitUntilAsync(() => o.State == AssistantCallState.Failed);

            var s2 = new FakeRealtimeSession();
            Assert.IsTrue(await o.StartAssistantAsync("s2", Options(), s2, CancellationToken.None));

            // 旧凭据 s1 的收尾/失败迟到事件：当前凭据为 s2，Ordinal 不匹配 → Ignored。
            s2.Inject(new RealtimeClosedEvent("s1", "completed"));
            s2.Inject(new RealtimeFailedEvent("s1", "2001", "旧会话失败", Fatal: false));
            await Task.Delay(200);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, s2.DisposeCount);
            Assert.AreEqual(1, s2.StartCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 21（5c-T1b D组）：迟到凭据 "old" 的 Failed 事件被状态机 Ignored：
    /// 状态保持 Active，不释放会话。
    /// </summary>
    [TestMethod]
    public async Task StaleFailed_Ignored()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 凭据 "old" 与当前活动会话 "s1" 不匹配，读取循环消费后应被丢弃。
            session.Inject(new RealtimeFailedEvent("old", "2001", "迟到失败", Fatal: false));
            await Task.Delay(200);

            Assert.AreEqual(AssistantCallState.Active, o.State);
            Assert.AreEqual(0, session.DisposeCount);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }

    /// <summary>
    /// 用例 22（5c-T1b D组）：迟到凭据 "old" 的 hang_up 结束信号被状态机 Ignored：
    /// 不调用 HangUpAsync（HangUpCount 保持 0），状态保持 Active。
    /// </summary>
    [TestMethod]
    public async Task StaleHangUpSignal_Ignored()
    {
        var (o, _, session) = Create();
        try
        {
            await StartAsync(o, session);

            // 凭据 "old" 与当前活动会话 "s1" 不匹配：HangUpRequested → Ignored，不触发收尾。
            o.HandleHangUpRequested(new AssistantHangUpRequested("old", "r1", "c1"));
            await Task.Delay(200);

            Assert.AreEqual(0, session.HangUpCount);
            Assert.AreEqual(AssistantCallState.Active, o.State);
        }
        finally
        {
            await o.DisposeAsync();
        }
    }
}