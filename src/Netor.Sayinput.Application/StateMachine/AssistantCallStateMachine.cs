using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.StateMachine;

/// <summary>
/// 助理会话纯状态机（4b）。按「4a 设计裁定」第 3 条转移矩阵 v1 实现：
/// 不做 I/O、不持有音频队列、不执行副作用，Effects 仅为待编排层执行的动作描述；
/// 非法组合与迟到事件（SessionId 与当前凭据 Ordinal 不等）返回 <see cref="AssistantTransitionResult.Ignored"/>，不改变任何状态。
/// </summary>
/// <remarks>
/// 线程模型与既有 <see cref="AppStateMachine"/> 一致：单写者调用（由会话编排器在其循环线程内串行调用），
/// 内部不加锁、不做并发保护；跨线程消费 <see cref="Current"/> 快照由调用方自行保证可见性。
/// 会话凭据规则：进入 HangingUp / Failed 时保留 <see cref="ActiveSessionId"/>（收尾事件仍须匹配凭据），
/// 仅回到 Idle 时置 null；Idle 只接受 CallStartRequested，Failed 额外接受新凭据的 CallStartRequested（重试）。
/// </remarks>
public sealed class AssistantCallStateMachine
{
    /// <summary>当前连接状态；初始为 <see cref="AssistantCallState.Idle"/>。</summary>
    public AssistantCallState Current { get; private set; } = AssistantCallState.Idle;

    /// <summary>当前活动会话凭据；Idle 时为 null，HangingUp / Failed 期间保留供收尾事件匹配。</summary>
    public string? ActiveSessionId { get; private set; }

    /// <summary>
    /// 处理一个助理会话事件：接受则更新 <see cref="Current"/>（及凭据）并返回副作用描述；
    /// 拒绝或迟到则返回共享的 Ignored 结果，无任何状态变化。
    /// </summary>
    /// <param name="evt">携带会话标识的助理会话事件。</param>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 null。</exception>
    public AssistantTransitionResult Transition(AssistantCallEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        // 会话门控（矩阵末行）：Idle 只接受 CallStartRequested（任意 sid）；
        // Failed 允许新凭据 CallStartRequested 重试，两者均绕过凭据匹配。
        if (evt is CallStartRequested start && Current is AssistantCallState.Idle or AssistantCallState.Failed)
        {
            // 矩阵行 1 / 18b：Idle|Failed + CallStartRequested → Connecting，激活新会话凭据。
            var startPrevious = Current;
            Current = AssistantCallState.Connecting;
            ActiveSessionId = start.SessionId;
            return new AssistantTransitionResult(
                true, startPrevious, AssistantCallState.Connecting,
                [new ActivateSessionEffect(start.SessionId)]);
        }

        // 其余状态：凭据不匹配（含 Idle 无活动会话）一律 Ignored，无副作用。
        if (Current == AssistantCallState.Idle ||
            !string.Equals(evt.SessionId, ActiveSessionId, StringComparison.Ordinal))
        {
            return AssistantTransitionResult.Ignored;
        }

        var previous = Current;
        AssistantCallState next;
        AssistantCallEffect[] effects;
        var nextSessionId = ActiveSessionId;

        switch (Current, evt)
        {
            // 矩阵行 2：Connecting + CallConnected → Active，无副作用。
            case (AssistantCallState.Connecting, CallConnected):
                next = AssistantCallState.Active;
                effects = [];
                break;

            // 矩阵行 3 / 8 / 13：Connecting|Active|Interrupting + CallFailed → Failed，
            // 保留凭据（Failed 态收尾事件仍须匹配）。
            case (AssistantCallState.Connecting or AssistantCallState.Active or AssistantCallState.Interrupting,
                CallFailed):
                next = AssistantCallState.Failed;
                effects = [];
                break;

            // 矩阵行 4 / 5 / 7 / 10 / 12：Connecting|Active|Interrupting + HangUpRequested|ModeSwitchRequested
            // → HangingUp，副作用按序：失效会话 → 停输入输出 → 取消未开始工具；凭据保留供收尾匹配。
            case (AssistantCallState.Connecting or AssistantCallState.Active or AssistantCallState.Interrupting,
                HangUpRequested or ModeSwitchRequested):
                next = AssistantCallState.HangingUp;
                effects =
                [
                    new DeactivateSessionEffect(ActiveSessionId!),
                    new StopInputOutputEffect(),
                    new CancelPendingToolsEffect(),
                ];
                break;

            // 矩阵行 6 / 14：Active + OutputInterrupted → Interrupting；
            // Interrupting + OutputInterrupted（新回复）→ Interrupting，清队列目标更新为新 ResponseId。
            case (AssistantCallState.Active or AssistantCallState.Interrupting, OutputInterrupted interrupted):
                next = AssistantCallState.Interrupting;
                effects = [new ClearOutputQueueEffect(interrupted.ResponseId)];
                break;

            // 矩阵行 11：Interrupting + InterruptCompleted → Active，无副作用。
            case (AssistantCallState.Interrupting, InterruptCompleted):
                next = AssistantCallState.Active;
                effects = [];
                break;

            // 矩阵行 9 / 15 / 18a：Active|HangingUp|Failed + CallClosed → Idle；
            // 矩阵行 16：HangingUp + CallFailed → Idle（强制释放）。
            // 释放资源、清空凭据、回到等待唤醒，不自动新建会话。
            case (AssistantCallState.Active or AssistantCallState.HangingUp or AssistantCallState.Failed,
                CallClosed):
            case (AssistantCallState.HangingUp, CallFailed):
                next = AssistantCallState.Idle;
                effects = [new ReleaseResourcesEffect()];
                nextSessionId = null;
                break;

            // 矩阵行 17（HangingUp + HangUpRequested 重复挂断）及其余非法组合 → Ignored。
            default:
                return AssistantTransitionResult.Ignored;
        }

        Current = next;
        ActiveSessionId = nextSessionId;
        return new AssistantTransitionResult(true, previous, next, effects);
    }
}