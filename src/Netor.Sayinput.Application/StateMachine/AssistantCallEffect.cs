namespace Netor.Sayinput.Application.StateMachine;

/// <summary>助理会话转移结果要求编排层执行的动作。纯描述副作用，状态机不执行 I/O。</summary>
public abstract record AssistantCallEffect;

/// <summary>激活指定会话为当前活动凭据（工具门控接受该会话的调用）。</summary>
public sealed record ActivateSessionEffect(string SessionId) : AssistantCallEffect;

/// <summary>使指定会话凭据失效（过期会话的迟到调用与结果被拒绝或丢弃）。</summary>
public sealed record DeactivateSessionEffect(string SessionId) : AssistantCallEffect;

/// <summary>作废该回复的主程序侧状态：字幕缓冲、回复展示与迟到字幕/事件拒收。</summary>
public sealed record InvalidateResponseEffect(string ResponseId) : AssistantCallEffect;

/// <summary>停止输入采集旁路（下行停播由 Provider 负责）。</summary>
public sealed record StopInputEffect : AssistantCallEffect;

/// <summary>取消尚未开始的待执行工具调用。</summary>
public sealed record CancelPendingToolsEffect : AssistantCallEffect;

/// <summary>释放会话占用的连接与通道，回到等待唤醒。</summary>
public sealed record ReleaseResourcesEffect : AssistantCallEffect;