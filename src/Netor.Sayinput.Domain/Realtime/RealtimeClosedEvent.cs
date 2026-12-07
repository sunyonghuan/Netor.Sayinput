namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 会话关闭事件（realtime 双工协议 §4 Closed / §6）：实时会话的终帧事件。
/// <para>
/// 本事件之后不得再出现该 SessionId 的任何事件；上层据此停止设备、释放会话资源，
/// 并回到等待下一次唤醒。挂断收尾超时未收到本事件时，主程序按协议强制回收进程。
/// </para>
/// </summary>
/// <param name="SessionId">会话代次凭据，32 位小写十六进制；关闭后永不复用。</param>
/// <param name="Reason">关闭原因：completed / aborted / failed / timeout / shutdown。</param>
public sealed record RealtimeClosedEvent(string SessionId, string Reason)
    : RealtimeEvent(SessionId);