namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 输出打断事件（realtime 双工协议 §4 OutputInterrupted，0x94 / §5）：Provider 已完成本地停播的通知，主程序只作废字幕/展示状态。
/// <para>
/// 帧载荷为 session/response/turn/reason，不含已播时长；下行 PCM 不经 IPC 进入主程序。
/// 收到后主程序立即使该 ResponseId/TurnId 失效，作废当前回复的字幕与展示状态，输入与上行继续；
/// 迟到的字幕丢弃。不要求主程序再回送 InterruptOutput，会话不关闭。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制。</param>
/// <param name="ResponseId">被打断的回复标识，r + 8 位十进制形式。</param>
/// <param name="TurnId">被打断的输出代次标识，t + 8 位十进制形式；打断后失效。</param>
/// <param name="Reason">打断原因，不透明字符串（协议未枚举取值），与 DTO OutputInterruptedPayload.Reason 对应，原样传递不做解析。</param>
public sealed record RealtimeOutputInterruptedEvent(
    string SessionId,
    string ResponseId,
    string TurnId,
    string Reason)
    : RealtimeEvent(SessionId);