namespace Netor.Sayinput.Application.StateMachine;

/// <summary>助理会话事件基类；全部事件携带会话标识，用于迟到事件判定。</summary>
public abstract record AssistantCallEvent(string SessionId);

/// <summary>请求发起助理通话（唤醒或用户触发）。</summary>
public sealed record CallStartRequested(string SessionId) : AssistantCallEvent(SessionId);

/// <summary>Provider 会话已就绪，建连成功。</summary>
public sealed record CallConnected(string SessionId) : AssistantCallEvent(SessionId);

/// <summary>收到协议打断信号，需作废指定回复的输出。</summary>
public sealed record OutputInterrupted(string SessionId, string ResponseId) : AssistantCallEvent(SessionId);

/// <summary>指定回复的打断收尾已完成，可恢复输出。</summary>
public sealed record InterruptCompleted(string SessionId, string ResponseId) : AssistantCallEvent(SessionId);

/// <summary>请求挂断当前会话（用户指令或 hang_up 工具触发）。</summary>
public sealed record HangUpRequested(string SessionId) : AssistantCallEvent(SessionId);

/// <summary>会话已关闭确认（Provider 主动关闭或挂断收尾完成）。</summary>
public sealed record CallClosed(string SessionId) : AssistantCallEvent(SessionId);

/// <summary>会话因错误失败，携带失败原因。</summary>
public sealed record CallFailed(string SessionId, string Reason) : AssistantCallEvent(SessionId);

/// <summary>请求切换模式（回听写或换 Provider），需先使旧会话失效。</summary>
public sealed record ModeSwitchRequested(string SessionId) : AssistantCallEvent(SessionId);