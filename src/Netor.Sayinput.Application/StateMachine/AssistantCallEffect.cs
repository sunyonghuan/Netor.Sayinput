namespace Netor.Sayinput.Application.StateMachine;

/// <summary>助理会话转移结果要求编排层执行的动作。纯描述副作用，状态机不执行 I/O。</summary>
public abstract record AssistantCallEffect;

/// <summary>激活指定会话为当前活动凭据（工具门控接受该会话的调用）。</summary>
public sealed record ActivateSessionEffect(string SessionId) : AssistantCallEffect;

/// <summary>使指定会话凭据失效（过期会话的迟到调用与结果被拒绝或丢弃）。</summary>
public sealed record DeactivateSessionEffect(string SessionId) : AssistantCallEffect;

/// <summary>清空指定回复的输出队列并停止其播放，拒收该回复的迟到帧。</summary>
public sealed record ClearOutputQueueEffect(string ResponseId) : AssistantCallEffect;

/// <summary>停止当前会话的输入采集旁路与输出播放。</summary>
public sealed record StopInputOutputEffect : AssistantCallEffect;

/// <summary>取消尚未开始的待执行工具调用。</summary>
public sealed record CancelPendingToolsEffect : AssistantCallEffect;

/// <summary>释放会话占用的全部资源（连接、通道、播放器），回到等待唤醒。</summary>
public sealed record ReleaseResourcesEffect : AssistantCallEffect;