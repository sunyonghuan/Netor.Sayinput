namespace Netor.Sayinput.Application.Realtime;

/// <summary>助理启动的结果类别。</summary>
public enum AssistantStartOutcome
{
    /// <summary>会话已建立（或此前已活跃，幂等）。</summary>
    Started,

    /// <summary><c>assistant.enabled</c> 为 false。</summary>
    Disabled,

    /// <summary>助理已开启，但实时槽位没有可用供应商。</summary>
    NoRealtimeProvider,

    /// <summary>实时会话建连失败（含状态机拒绝启动）。</summary>
    ConnectFailed,

    /// <summary>会话已建立，但绑定上行泵 / 打开连续采集失败。</summary>
    UplinkFailed,
}

/// <summary>
/// <see cref="IAssistantWakeHandler.TryStartAsync"/> 的返回值：失败原因可区分，
/// 供调用方记录日志并播报，而不是静默回落听写（助理模式闭环修正方案 §3 A）。
/// </summary>
/// <param name="Outcome">结果类别。</param>
/// <param name="Reason">面向用户的中文原因；成功时为 null。</param>
public sealed record AssistantStartResult(AssistantStartOutcome Outcome, string? Reason)
{
    /// <summary>成功结果。</summary>
    public static AssistantStartResult Started { get; } = new(AssistantStartOutcome.Started, null);

    /// <summary>是否已启动。</summary>
    public bool IsStarted => Outcome == AssistantStartOutcome.Started;
}
