namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 会话失败事件（realtime 双工协议 §4 Failed）：Provider 报告实时会话错误。
/// <para>
/// 除协议/媒体解析失败外，Failed 之后还会收到 <see cref="RealtimeClosedEvent"/>；
/// <see cref="Fatal"/> 为 true 时不可恢复，会话即将关闭，上层应回到等待唤醒而非重试同一会话。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制。</param>
/// <param name="Code">实时错误码（协议 §4 独立码段）：2001 连接失败 … 2009 工具结果协议错误。</param>
/// <param name="Message">错误描述，不超过 200 字符；不得包含密钥、音频或完整工具参数。</param>
/// <param name="Fatal">true 表示不可恢复（协议 recoverable=false），false 表示可恢复错误。</param>
public sealed record RealtimeFailedEvent(
    string SessionId,
    string Code,
    string Message,
    bool Fatal)
    : RealtimeEvent(SessionId);