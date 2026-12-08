using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tests.StateMachine;

/// <summary>
/// 助理会话状态机测试先行（4a）：按转移矩阵 v1 逐行覆盖，另覆盖迟到事件与非法组合。
/// 被测类型 AssistantCallStateMachine 由 4b 实现，当前预期编译失败属正常 TDD 状态。
/// 矩阵依据：docs/版本开发/0.2.1/会话编排/执行/05-助理模式实时双工实施.md「4a 设计裁定」第 3 条。
/// </summary>
[TestClass]
public sealed class AssistantCallStateMachineTests
{
    private const string Sid = "s1";

    /// <summary>新建状态机；初始应为 Idle 且无会话凭据。</summary>
    private static AssistantCallStateMachine NewMachine() => new();

    /// <summary>沿合法路径推进到指定状态（会话凭据固定 Sid，打断目标回复 r1）。</summary>
    private static AssistantCallStateMachine AdvanceTo(AssistantCallState target)
    {
        var machine = NewMachine();
        if (target == AssistantCallState.Idle)
        {
            return machine;
        }

        machine.Transition(new CallStartRequested(Sid));
        if (target == AssistantCallState.Connecting)
        {
            return machine;
        }

        machine.Transition(new CallConnected(Sid));
        if (target == AssistantCallState.Active)
        {
            return machine;
        }

        switch (target)
        {
            case AssistantCallState.Interrupting:
                machine.Transition(new OutputInterrupted(Sid, "r1"));
                break;
            case AssistantCallState.HangingUp:
                machine.Transition(new HangUpRequested(Sid));
                break;
            case AssistantCallState.Failed:
                machine.Transition(new CallFailed(Sid, "测试注入失败"));
                break;
        }

        Assert.AreEqual(target, machine.Current, "前置推进未到达目标状态");
        return machine;
    }

    /// <summary>断言事件被接受：Previous/Next 正确且 Current 已更新。</summary>
    private static void AssertMoved(
        AssistantTransitionResult result,
        AssistantCallStateMachine machine,
        AssistantCallState previous,
        AssistantCallState next)
    {
        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(previous, result.Previous);
        Assert.AreEqual(next, result.Next);
        Assert.AreEqual(next, machine.Current);
    }

    /// <summary>断言事件被忽略：不接受、无副作用、Current 不变。</summary>
    private static void AssertIgnored(
        AssistantTransitionResult result,
        AssistantCallStateMachine machine,
        AssistantCallState expected)
    {
        Assert.IsFalse(result.Accepted);
        Assert.AreEqual(0, result.Effects.Count);
        Assert.AreEqual(expected, machine.Current);
    }

    /// <summary>断言挂断三件套及顺序：失效会话 → 停输入采集 → 取消未开始工具。</summary>
    private static void AssertHangUpEffects(AssistantTransitionResult result)
    {
        Assert.AreEqual(3, result.Effects.Count);
        var deactivate = result.Effects[0] as DeactivateSessionEffect;
        Assert.IsNotNull(deactivate);
        Assert.AreEqual(Sid, deactivate.SessionId);
        Assert.IsInstanceOfType<StopInputEffect>(result.Effects[1]);
        Assert.IsInstanceOfType<CancelPendingToolsEffect>(result.Effects[2]);
    }

    /// <summary>矩阵行 1：Idle + CallStartRequested → Connecting，记录凭据，副作用恰为激活会话。</summary>
    [TestMethod]
    public void Idle_CallStartRequested_MovesToConnecting_WithActivateEffect()
    {
        var machine = NewMachine();
        var idle = AssistantCallState.Idle;
        Assert.AreEqual(idle, machine.Current);
        Assert.IsNull(machine.ActiveSessionId);

        var result = machine.Transition(new CallStartRequested(Sid));

        AssertMoved(result, machine, AssistantCallState.Idle, AssistantCallState.Connecting);
        Assert.AreEqual(Sid, machine.ActiveSessionId);
        Assert.AreEqual(1, result.Effects.Count);
        var activate = result.Effects[0] as ActivateSessionEffect;
        Assert.IsNotNull(activate);
        Assert.AreEqual(Sid, activate.SessionId);
    }

    /// <summary>矩阵行 2：Connecting + CallConnected → Active，无副作用。</summary>
    [TestMethod]
    public void Connecting_CallConnected_MovesToActive_WithoutEffects()
    {
        var machine = AdvanceTo(AssistantCallState.Connecting);
        var result = machine.Transition(new CallConnected(Sid));
        AssertMoved(result, machine, AssistantCallState.Connecting, AssistantCallState.Active);
        Assert.AreEqual(0, result.Effects.Count);
    }

    /// <summary>矩阵行 3：Connecting + CallFailed → Failed。</summary>
    [TestMethod]
    public void Connecting_CallFailed_MovesToFailed()
    {
        var machine = AdvanceTo(AssistantCallState.Connecting);
        var result = machine.Transition(new CallFailed(Sid, "建连超时"));
        AssertMoved(result, machine, AssistantCallState.Connecting, AssistantCallState.Failed);
    }

    /// <summary>矩阵行 4：Connecting + ModeSwitchRequested → HangingUp，三件套按序执行。</summary>
    [TestMethod]
    public void Connecting_ModeSwitchRequested_MovesToHangingUp_WithOrderedEffects()
    {
        var machine = AdvanceTo(AssistantCallState.Connecting);
        var result = machine.Transition(new ModeSwitchRequested(Sid));
        AssertMoved(result, machine, AssistantCallState.Connecting, AssistantCallState.HangingUp);
        AssertHangUpEffects(result);
    }

    /// <summary>矩阵行 5：Connecting + HangUpRequested → HangingUp，三件套按序执行。</summary>
    [TestMethod]
    public void Connecting_HangUpRequested_MovesToHangingUp_WithOrderedEffects()
    {
        var machine = AdvanceTo(AssistantCallState.Connecting);
        var result = machine.Transition(new HangUpRequested(Sid));
        AssertMoved(result, machine, AssistantCallState.Connecting, AssistantCallState.HangingUp);
        AssertHangUpEffects(result);
    }

    /// <summary>矩阵行 6：Active + OutputInterrupted → Interrupting，副作用恰为作废对应回复状态。</summary>
    [TestMethod]
    public void Active_OutputInterrupted_MovesToInterrupting_WithInvalidateResponseEffect()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new OutputInterrupted(Sid, "r1"));
        AssertMoved(result, machine, AssistantCallState.Active, AssistantCallState.Interrupting);
        Assert.AreEqual(1, result.Effects.Count);
        var invalidate = result.Effects[0] as InvalidateResponseEffect;
        Assert.IsNotNull(invalidate);
        Assert.AreEqual("r1", invalidate.ResponseId);
    }

    /// <summary>矩阵行 7：Active + HangUpRequested → HangingUp，三件套按序执行。</summary>
    [TestMethod]
    public void Active_HangUpRequested_MovesToHangingUp_WithOrderedEffects()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new HangUpRequested(Sid));
        AssertMoved(result, machine, AssistantCallState.Active, AssistantCallState.HangingUp);
        AssertHangUpEffects(result);
    }

    /// <summary>矩阵行 8：Active + CallFailed → Failed。</summary>
    [TestMethod]
    public void Active_CallFailed_MovesToFailed()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new CallFailed(Sid, "连接中断"));
        AssertMoved(result, machine, AssistantCallState.Active, AssistantCallState.Failed);
    }

    /// <summary>矩阵行 9：Active + CallClosed → Idle（Provider 主动关闭），释放资源并清空凭据。</summary>
    [TestMethod]
    public void Active_CallClosed_MovesToIdle_ReleasesResources()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new CallClosed(Sid));
        AssertMoved(result, machine, AssistantCallState.Active, AssistantCallState.Idle);
        Assert.IsNull(machine.ActiveSessionId);
        Assert.IsTrue(result.Effects.Any(e => e is ReleaseResourcesEffect));
    }

    /// <summary>矩阵行 10：Active + ModeSwitchRequested → HangingUp。</summary>
    [TestMethod]
    public void Active_ModeSwitchRequested_MovesToHangingUp()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new ModeSwitchRequested(Sid));
        AssertMoved(result, machine, AssistantCallState.Active, AssistantCallState.HangingUp);
    }

    /// <summary>矩阵行 11：Interrupting + InterruptCompleted → Active。</summary>
    [TestMethod]
    public void Interrupting_InterruptCompleted_MovesToActive()
    {
        var machine = AdvanceTo(AssistantCallState.Interrupting);
        var result = machine.Transition(new InterruptCompleted(Sid, "r1"));
        AssertMoved(result, machine, AssistantCallState.Interrupting, AssistantCallState.Active);
    }

    /// <summary>矩阵行 12：Interrupting + HangUpRequested → HangingUp。</summary>
    [TestMethod]
    public void Interrupting_HangUpRequested_MovesToHangingUp()
    {
        var machine = AdvanceTo(AssistantCallState.Interrupting);
        var result = machine.Transition(new HangUpRequested(Sid));
        AssertMoved(result, machine, AssistantCallState.Interrupting, AssistantCallState.HangingUp);
    }

    /// <summary>矩阵行 13：Interrupting + CallFailed → Failed。</summary>
    [TestMethod]
    public void Interrupting_CallFailed_MovesToFailed()
    {
        var machine = AdvanceTo(AssistantCallState.Interrupting);
        var result = machine.Transition(new CallFailed(Sid, "连接中断"));
        AssertMoved(result, machine, AssistantCallState.Interrupting, AssistantCallState.Failed);
    }

    /// <summary>矩阵行 14：Interrupting + OutputInterrupted（新回复）→ Interrupting，作废回复状态目标更新为新回复。</summary>
    [TestMethod]
    public void Interrupting_OutputInterrupted_NewResponse_StaysInterrupting_WithInvalidateResponseEffect()
    {
        var machine = AdvanceTo(AssistantCallState.Interrupting);
        var result = machine.Transition(new OutputInterrupted(Sid, "r2"));
        AssertMoved(result, machine, AssistantCallState.Interrupting, AssistantCallState.Interrupting);
        Assert.AreEqual(1, result.Effects.Count);
        var invalidate = result.Effects[0] as InvalidateResponseEffect;
        Assert.IsNotNull(invalidate);
        Assert.AreEqual("r2", invalidate.ResponseId);
    }

    /// <summary>矩阵行 15：HangingUp + CallClosed → Idle，释放资源并清空凭据，不自动新建会话。</summary>
    [TestMethod]
    public void HangingUp_CallClosed_MovesToIdle_ReleasesResources()
    {
        var machine = AdvanceTo(AssistantCallState.HangingUp);
        var result = machine.Transition(new CallClosed(Sid));
        AssertMoved(result, machine, AssistantCallState.HangingUp, AssistantCallState.Idle);
        Assert.IsNull(machine.ActiveSessionId);
        Assert.IsTrue(result.Effects.Any(e => e is ReleaseResourcesEffect));
    }

    /// <summary>矩阵行 16：HangingUp + CallFailed → Idle（强制释放），仍须释放资源。</summary>
    [TestMethod]
    public void HangingUp_CallFailed_ForcesIdle_ReleasesResources()
    {
        var machine = AdvanceTo(AssistantCallState.HangingUp);
        var result = machine.Transition(new CallFailed(Sid, "收尾失败"));
        AssertMoved(result, machine, AssistantCallState.HangingUp, AssistantCallState.Idle);
        Assert.IsNull(machine.ActiveSessionId);
        Assert.IsTrue(result.Effects.Any(e => e is ReleaseResourcesEffect));
    }

    /// <summary>矩阵行 17：HangingUp + HangUpRequested → Ignored，重复挂断不重复关闭。</summary>
    [TestMethod]
    public void HangingUp_HangUpRequested_Ignored()
    {
        var machine = AdvanceTo(AssistantCallState.HangingUp);
        var result = machine.Transition(new HangUpRequested(Sid));
        AssertIgnored(result, machine, AssistantCallState.HangingUp);
    }

    /// <summary>矩阵行 18a：Failed + CallClosed → Idle。</summary>
    [TestMethod]
    public void Failed_CallClosed_MovesToIdle()
    {
        var machine = AdvanceTo(AssistantCallState.Failed);
        var result = machine.Transition(new CallClosed(Sid));
        AssertMoved(result, machine, AssistantCallState.Failed, AssistantCallState.Idle);
        Assert.IsNull(machine.ActiveSessionId);
    }

    /// <summary>矩阵行 18b：Failed + CallStartRequested（新凭据）→ Connecting，允许重试新会话。</summary>
    [TestMethod]
    public void Failed_CallStartRequested_NewSession_MovesToConnecting()
    {
        var machine = AdvanceTo(AssistantCallState.Failed);
        var result = machine.Transition(new CallStartRequested("s2"));
        AssertMoved(result, machine, AssistantCallState.Failed, AssistantCallState.Connecting);
        Assert.AreEqual("s2", machine.ActiveSessionId);
        Assert.AreEqual(1, result.Effects.Count);
        var activate = result.Effects[0] as ActivateSessionEffect;
        Assert.IsNotNull(activate);
        Assert.AreEqual("s2", activate.SessionId);
    }

    /// <summary>迟到事件：Active（凭据 s1）收到旧会话 CallClosed → Ignored，Current 仍 Active。</summary>
    [TestMethod]
    public void Active_StaleSessionCallClosed_Ignored()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new CallClosed("old"));
        AssertIgnored(result, machine, AssistantCallState.Active);
    }

    /// <summary>迟到事件：HangingUp 收到旧会话凭据事件 → Ignored，不影响收尾。</summary>
    [TestMethod]
    public void HangingUp_StaleSessionEvent_Ignored()
    {
        var machine = AdvanceTo(AssistantCallState.HangingUp);
        var result = machine.Transition(new CallClosed("old"));
        AssertIgnored(result, machine, AssistantCallState.HangingUp);
    }

    /// <summary>迟到事件：Idle 收到 CallConnected（无活动会话）→ Ignored。</summary>
    [TestMethod]
    public void Idle_CallConnected_Ignored()
    {
        var machine = NewMachine();
        var result = machine.Transition(new CallConnected(Sid));
        AssertIgnored(result, machine, AssistantCallState.Idle);
    }

    /// <summary>非法组合：Idle + HangUpRequested → Ignored。</summary>
    [TestMethod]
    public void Idle_HangUpRequested_Ignored()
    {
        var machine = NewMachine();
        var result = machine.Transition(new HangUpRequested(Sid));
        AssertIgnored(result, machine, AssistantCallState.Idle);
    }

    /// <summary>非法组合：Active + CallConnected → Ignored（重复就绪不重入）。</summary>
    [TestMethod]
    public void Active_CallConnected_Ignored()
    {
        var machine = AdvanceTo(AssistantCallState.Active);
        var result = machine.Transition(new CallConnected(Sid));
        AssertIgnored(result, machine, AssistantCallState.Active);
    }

    /// <summary>非法组合：Connecting + OutputInterrupted → Ignored（未就绪不存在输出）。</summary>
    [TestMethod]
    public void Connecting_OutputInterrupted_Ignored()
    {
        var machine = AdvanceTo(AssistantCallState.Connecting);
        var result = machine.Transition(new OutputInterrupted(Sid, "r1"));
        AssertIgnored(result, machine, AssistantCallState.Connecting);
    }
}