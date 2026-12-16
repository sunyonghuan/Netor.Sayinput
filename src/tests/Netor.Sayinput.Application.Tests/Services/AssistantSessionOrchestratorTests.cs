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
public sealed partial class AssistantSessionOrchestratorTests
{
    /// <summary>
    /// 组装被测编排器：状态机 + 空注册表调度器 + 绑定结束信号回调的 HangUpTool + 假会话。
    /// 工具回调经闭包转发到编排器（与 CompositionRoot 的组合方式一致）。
    /// </summary>
    private static (AssistantSessionOrchestrator O, HangUpTool Tool, FakeRealtimeSession Session) Create(
        TimeSpan? hangUpTimeout = null)
    {
        var machine = new AssistantCallStateMachine();
        var dispatcher = new AiToolDispatcher(new AiToolRegistry(Array.Empty<IAiToolProvider>()));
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
}