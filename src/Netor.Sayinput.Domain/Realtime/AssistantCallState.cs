namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 助理实时通话的连接状态：描述一次会话从建连到结束的生命周期阶段。
/// </summary>
public enum AssistantCallState
{
    /// <summary>空闲：无活动会话。</summary>
    Idle,

    /// <summary>建连中：已发起 SessionOpen，等待 Provider 就绪。</summary>
    Connecting,

    /// <summary>通话中：会话已就绪，输入与输出正常工作。</summary>
    Active,

    /// <summary>打断中：正在取消当前回复输出，输入继续。</summary>
    Interrupting,

    /// <summary>挂断中：已使会话失效，正在等待收尾与关闭确认。</summary>
    HangingUp,

    /// <summary>失败：会话因错误终止，等待回收或用户处置。</summary>
    Failed,
}