namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 回复完成事件（realtime 双工协议 §4 ResponseDone，0x95）：Provider 宣告一次模型回复结束。
/// <para>
/// 帧载荷为 session/response/status，不含 turnId；一个 response 可有多个 turn，
/// 整段播放完成以「上游宣告发送完毕且本地待播队列清空」为准（协议 §5）。
/// 回复是否被打断由 <see cref="RealtimeOutputInterruptedEvent"/> 表达，本事件不携带打断标记。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制。</param>
/// <param name="ResponseId">已完成的回复标识，r + 8 位十进制形式。</param>
/// <param name="Status">回复结束状态，不透明字符串（协议未枚举取值），与 DTO ResponseDonePayload.Status 对应，原样传递不做解析。</param>
public sealed record RealtimeResponseDoneEvent(
    string SessionId,
    string ResponseId,
    string Status)
    : RealtimeEvent(SessionId);