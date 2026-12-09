using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Application.Tools;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.Services;

public sealed partial class AssistantSessionOrchestratorTests
{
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