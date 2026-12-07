namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 输出打断事件（realtime 双工协议 §4 OutputInterrupted，0x94 / §5）：上游插话或显式取消使当前回复失效。
/// <para>
/// 帧载荷为 session/response/turn/reason，不含已播时长；播放回执（playedAudioMs）是
/// 主程序→Provider 的 PlaybackAck（0x16）职责，不在本下行事件中携带。
/// 收到后主程序立即使该 ResponseId/TurnId 失效，清空待播队列并停止该输出，输入与上行继续；
/// 迟到的音频与字幕丢弃。停止前只补发已实际播放片段的 PlaybackAck，未播放片段不得确认。
/// 不要求主程序再回送 InterruptOutput，会话不关闭。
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